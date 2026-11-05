using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorDeck.Core
{
    /// <summary>The pairing key didn't match, so the other side's messages can't be read.</summary>
    public sealed class ShareKeyMismatchException : Exception
    {
        public ShareKeyMismatchException() : base("The pairing keys don't match.") { }
    }

    /// <summary>
    /// One encrypted connection to the other PC. Both sides prove they know the pairing key: each sends a random
    /// number, both derive this session's keys from the pairing key and the two numbers, and every message after
    /// that is sealed with AES-GCM (a wrong key or a changed byte makes it unreadable). Mouse and keyboard
    /// messages jump ahead of file data, so the pointer stays smooth while files copy.
    /// </summary>
    public sealed class ShareLink : IDisposable
    {
        const int MaxFrame = 8 * 1024 * 1024;
        const byte ProtocolVersion = 1;
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("MDSH");

        readonly TcpClient _tcp;
        readonly NetworkStream _stream;
        readonly AesGcm _tx, _rx;
        ulong _txCount, _rxCount;
        readonly ConcurrentQueue<byte[]> _urgent = new ConcurrentQueue<byte[]>(), _bulk = new ConcurrentQueue<byte[]>();
        readonly SemaphoreSlim _wake = new SemaphoreSlim(0), _bulkRoom = new SemaphoreSlim(16);
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        int _closed;

        public IPAddress Address { get; }
        public bool Initiator { get; }
        /// <summary>The other side's first message (its hello), read while checking the key.</summary>
        public byte[] FirstMessage { get; private set; }
        public DateTime LastHeard { get; private set; } = DateTime.UtcNow;
        public bool IsClosed => _closed != 0;
        public CancellationToken Token => _cts.Token;

        /// <summary>A message arrived (on the link's reading thread).</summary>
        public event Action<ShareLink, byte[]> Received;
        /// <summary>The link closed, with a reason. Raised once.</summary>
        public event Action<ShareLink, string> Closed;

        ShareLink(TcpClient tcp, byte[] txKey, byte[] rxKey, bool initiator)
        {
            _tcp = tcp;
            _stream = tcp.GetStream();
            _tx = new AesGcm(txKey, 16);
            _rx = new AesGcm(rxKey, 16);
            Initiator = initiator;
            Address = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address;
        }

        /// <summary>Turns a pairing key into the secret both PCs share. Slow on purpose (guessing keys is slow too).</summary>
        public static byte[] DeriveSecret(string pairingKey) =>
            Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(NormalizeKey(pairingKey)), Encoding.ASCII.GetBytes("MonitorDeck share pairing v1"),
                200_000, HashAlgorithmName.SHA256, 32);

        /// <summary>Upper case letters and digits only, so dashes, spaces and case don't matter when typing a key.</summary>
        public static string NormalizeKey(string key) => new string((key ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

        /// <summary>A short tag that tells PCs with the same key apart on the network without giving the key away.</summary>
        public static string KeyTag(byte[] secret)
        {
            using var h = new HMACSHA256(secret);
            return Convert.ToHexString(h.ComputeHash(Encoding.ASCII.GetBytes("discover"))).Substring(0, 16);
        }

        /// <summary>
        /// Runs the handshake on a fresh connection and sends <paramref name="hello"/>. Throws
        /// <see cref="ShareKeyMismatchException"/> if the other side's hello can't be read with our key.
        /// Call <see cref="Start"/> afterwards.
        /// </summary>
        public static ShareLink Open(TcpClient tcp, byte[] secret, bool initiator, byte[] hello)
        {
            tcp.NoDelay = true;
            tcp.ReceiveTimeout = 6000;
            tcp.SendTimeout = 6000;
            var s = tcp.GetStream();
            var mine = RandomNumberGenerator.GetBytes(16);
            var opening = new byte[21];
            Magic.CopyTo(opening, 0);
            opening[4] = ProtocolVersion;
            mine.CopyTo(opening, 5);
            s.Write(opening);
            var theirs = new byte[21];
            s.ReadExactly(theirs);
            if (!theirs.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("That isn't MonitorDeck.");
            if (theirs[4] != ProtocolVersion) throw new InvalidDataException("The other PC runs a different MonitorDeck version. Update both.");
            var theirNonce = theirs.AsSpan(5, 16).ToArray();
            var salt = initiator ? mine.Concat(theirNonce).ToArray() : theirNonce.Concat(mine).ToArray();
            var keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 64, salt, Encoding.ASCII.GetBytes("MonitorDeck share v1"));
            var toResponder = keys.AsSpan(0, 32).ToArray();
            var toInitiator = keys.AsSpan(32, 32).ToArray();
            var link = new ShareLink(tcp, initiator ? toResponder : toInitiator, initiator ? toInitiator : toResponder, initiator);
            try
            {
                link.WriteFrame(hello);
                try { link.FirstMessage = link.ReadFrame(); }
                catch (CryptographicException) { throw new ShareKeyMismatchException(); }
                tcp.ReceiveTimeout = 0; // from here on, pings tell us if the other side went away
                tcp.SendTimeout = 10000;
                return link;
            }
            catch
            {
                link.Dispose();
                throw;
            }
        }

        /// <summary>Starts reading and writing in the background.</summary>
        public void Start()
        {
            new Thread(ReadLoop) { IsBackground = true, Name = "MonitorDeck share read" }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "MonitorDeck share write" }.Start();
        }

        /// <summary>Queues a small, time-sensitive message (input, control). Never blocks.</summary>
        public void Send(byte[] message)
        {
            if (_closed != 0) return;
            _urgent.Enqueue(message);
            _wake.Release();
        }

        /// <summary>Queues file data; waits while plenty is already queued, so files don't pile up in memory.</summary>
        public async Task SendBulkAsync(byte[] message)
        {
            await _bulkRoom.WaitAsync(_cts.Token).ConfigureAwait(false);
            if (_closed != 0) throw new IOException("The connection closed.");
            _bulk.Enqueue(message);
            _wake.Release();
        }

        void WriteFrame(byte[] plain)
        {
            var nonce = new byte[12];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), _txCount++);
            var frame = new byte[4 + plain.Length + 16];
            BinaryPrimitives.WriteInt32LittleEndian(frame, plain.Length + 16);
            _tx.Encrypt(nonce, plain, frame.AsSpan(4, plain.Length), frame.AsSpan(4 + plain.Length, 16));
            _stream.Write(frame);
        }

        byte[] ReadFrame()
        {
            Span<byte> head = stackalloc byte[4];
            _stream.ReadExactly(head);
            int n = BinaryPrimitives.ReadInt32LittleEndian(head);
            if (n < 16 || n > MaxFrame) throw new InvalidDataException("Bad message size.");
            var body = new byte[n];
            _stream.ReadExactly(body);
            var nonce = new byte[12];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), _rxCount++);
            var plain = new byte[n - 16];
            _rx.Decrypt(nonce, body.AsSpan(0, n - 16), body.AsSpan(n - 16), plain);
            return plain;
        }

        void ReadLoop()
        {
            string reason = "The other PC disconnected.";
            try
            {
                while (_closed == 0)
                {
                    var m = ReadFrame();
                    LastHeard = DateTime.UtcNow;
                    try { Received?.Invoke(this, m); }
                    catch (Exception ex) { Log.Error(ex, "Share message"); }
                }
            }
            catch (CryptographicException) { reason = "A message from the other PC didn't check out, so the connection was closed."; }
            catch (Exception) { }
            Close(reason);
        }

        void WriteLoop()
        {
            try
            {
                while (_closed == 0)
                {
                    _wake.Wait(_cts.Token);
                    while (_closed == 0)
                    {
                        if (_urgent.TryDequeue(out var m)) { WriteFrame(m); continue; }
                        if (_bulk.TryDequeue(out m)) { WriteFrame(m); _bulkRoom.Release(); continue; }
                        break;
                    }
                }
            }
            catch (Exception) { }
            Close("The connection to the other PC broke.");
        }

        public void Close(string reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { _cts.Cancel(); } catch { }
            try { _tcp.Close(); } catch { }
            try { Closed?.Invoke(this, reason); } catch (Exception ex) { Log.Error(ex, "Share link closed"); }
        }

        public void Dispose()
        {
            Close("Closed.");
            _tx.Dispose();
            _rx.Dispose();
        }
    }

    /// <summary>Message kinds sent between the PCs, and helpers to write them.</summary>
    public static class ShareMsg
    {
        public const byte Hello = 1, Ping = 2, Enter = 3, Move = 4, Button = 5, Wheel = 6, Key = 7, Return = 8, Release = 9,
            Clipboard = 10, SideSync = 11, Leave = 12,
            Offer = 20, Request = 21, FileBegin = 22, FileData = 23, FileEnd = 24, OfferDone = 25,
            UpdateRequest = 30, UpdateRefused = 31, UpdateBegin = 32, UpdateData = 33, UpdateEnd = 34;

        public static byte[] Build(byte type, Action<BinaryWriter> body = null)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(type);
                body?.Invoke(w);
            }
            return ms.ToArray();
        }

        public static byte[] MoveBy(int dx, int dy)
        {
            var b = new byte[9];
            b[0] = ShareMsg.Move;
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(1), dx);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(5), dy);
            return b;
        }
    }
}
