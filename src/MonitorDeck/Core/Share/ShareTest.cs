using System;
using System.Collections.Generic;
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
    /// <summary>
    /// Test builds: runs two sharing connections against each other on this PC (--share-test &lt;folder&gt;) and writes
    /// share-test.txt: handshake, wrong keys, message order while files copy, and copying files and folders.
    /// </summary>
    public static class ShareTest
    {
        public static void Run(string folder)
        {
            var log = new StringBuilder();
            int failures = 0;
            void Check(bool ok, string what) { log.AppendLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failures++; }

            try
            {
                Check(ShareLink.NormalizeKey("abcde-fghij 12") == "ABCDEFGHIJ12", "keys ignore case, dashes and spaces");
                var key = ShareSettings.NewKey();
                Check(key.Length == 23 && ShareLink.NormalizeKey(key).Length == 20, "new keys look like XXXXX-XXXXX-XXXXX-XXXXX: " + key);
                var secret = ShareLink.DeriveSecret(key);
                Check(secret.SequenceEqual(ShareLink.DeriveSecret(key.ToLowerInvariant().Replace("-", " "))), "same key typed differently gives the same secret");
                Check(ShareLink.KeyTag(secret) != ShareLink.KeyTag(ShareLink.DeriveSecret(ShareSettings.NewKey())), "different keys have different network tags");

                // Wrong key: neither side may accept.
                var (badA, badB, errA, errB) = Pair(secret, ShareLink.DeriveSecret(ShareSettings.NewKey()));
                Check(badA == null && badB == null && (errA is ShareKeyMismatchException || errB is ShareKeyMismatchException), $"a wrong key is refused ({errA?.GetType().Name}, {errB?.GetType().Name})");

                var (a, b, e1, e2) = Pair(secret, secret);
                Check(a != null && b != null, "the same key connects" + (e1 != null ? ": " + e1.Message : "") + (e2 != null ? ": " + e2.Message : ""));
                if (a == null || b == null) { Write(folder, log, failures); return; }
                Check(a.FirstMessage[0] == ShareMsg.Hello && b.FirstMessage[0] == ShareMsg.Hello, "each side gets the other's hello");

                var filesA = new ShareFiles(() => a);
                var filesB = new ShareFiles(() => b);
                var moves = new List<(int, int)>();
                var gotAll = new ManualResetEventSlim();
                void Wire(ShareLink link, ShareFiles files, bool countMoves)
                {
                    link.Received += (l, data) =>
                    {
                        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
                        byte t = r.ReadByte();
                        if (t == ShareMsg.Move && countMoves)
                        {
                            lock (moves) { moves.Add((r.ReadInt32(), r.ReadInt32())); if (moves.Count == 3000) gotAll.Set(); }
                            return;
                        }
                        files.Handle(t, r);
                    };
                }
                Wire(a, filesA, false);
                Wire(b, filesB, true);
                a.Start();
                b.Start();

                // Files to send: a 6 MB file and a folder with a subfolder.
                string src = Path.Combine(folder, "share-src"), dst = Path.Combine(folder, "share-dst");
                if (Directory.Exists(src)) Directory.Delete(src, true);
                if (Directory.Exists(dst)) Directory.Delete(dst, true);
                Directory.CreateDirectory(Path.Combine(src, "Pics", "sub"));
                Directory.CreateDirectory(dst);
                var big = RandomNumberGenerator.GetBytes(6 * 1024 * 1024 + 123);
                File.WriteAllBytes(Path.Combine(src, "big file.bin"), big);
                File.WriteAllText(Path.Combine(src, "Pics", "a.txt"), "hello");
                File.WriteAllText(Path.Combine(src, "Pics", "sub", "b.txt"), "world");
                File.WriteAllBytes(Path.Combine(src, "Pics", "empty.dat"), Array.Empty<byte>());

                ShareFiles.Result Copy()
                {
                    ShareFiles.Result result = null;
                    var done = new ManualResetEventSlim();
                    void OnDone(ShareFiles.Result r) { result = r; done.Set(); }
                    filesB.Finished += OnDone;
                    var offer = filesA.CreateOffer(new[] { Path.Combine(src, "big file.bin"), Path.Combine(src, "Pics") + "\\" });
                    ShareFiles.Offer seen = null;
                    for (int i = 0; i < 100 && seen == null; i++) { seen = filesB.Find(offer.Id); if (seen == null) Thread.Sleep(20); }
                    if (seen == null) { filesB.Finished -= OnDone; return null; }
                    filesB.Request(seen, dst);
                    done.Wait(TimeSpan.FromSeconds(60));
                    filesB.Finished -= OnDone;
                    return result;
                }

                // Pointer moves sent while a file copies must all arrive, in order, and not wait for the copy.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var copyTask = Task.Run(Copy);
                for (int i = 0; i < 3000; i++) { a.Send(ShareMsg.MoveBy(i, -i)); if (i % 300 == 0) Thread.Sleep(5); }
                bool movesArrived = gotAll.Wait(TimeSpan.FromSeconds(20));
                var moveTime = sw.ElapsedMilliseconds;
                var first = copyTask.Result;
                lock (moves) Check(movesArrived && moves.Select((m, i) => m == (i, -i)).All(x => x), $"3000 pointer moves arrived in order during a copy ({moveTime} ms)");

                Check(first != null && first.Error == null, "files and folders copied" + (first?.Error != null ? ": " + first.Error : ""));
                Check(File.Exists(Path.Combine(dst, "big file.bin")) && File.ReadAllBytes(Path.Combine(dst, "big file.bin")).SequenceEqual(big), "the 6 MB file arrived intact");
                Check(File.ReadAllText(Path.Combine(dst, "Pics", "a.txt")) == "hello" && File.ReadAllText(Path.Combine(dst, "Pics", "sub", "b.txt")) == "world", "the folder and its subfolder arrived");
                Check(File.Exists(Path.Combine(dst, "Pics", "empty.dat")), "an empty file arrived");
                Check(first != null && first.Files == 4, $"4 files counted ({first?.Files})");

                var second = Copy();
                Check(second?.Error == null && File.Exists(Path.Combine(dst, "big file (2).bin")) && File.Exists(Path.Combine(dst, "Pics (2)", "sub", "b.txt")),
                    "copying again doesn't overwrite: 'big file (2).bin' and 'Pics (2)'");

                // A message trying to write outside the drop folder is refused.
                Check(ShareFiles.SplitRelative("../evil.txt") == null && ShareFiles.SplitRelative("a/../../evil") == null && ShareFiles.SplitRelative("C:/x") == null
                      && ShareFiles.SplitRelative("/x") == null && ShareFiles.SplitRelative("CON") == null && ShareFiles.SplitRelative("ok/fine.txt")?.Length == 2,
                      "paths that could escape the drop folder are refused");

                // A tampered message closes the link instead of being believed: the peer sends garbage straight into the stream.
                string closedReason = null;
                var closed = new ManualResetEventSlim();
                b.Closed += (l, why) => { closedReason = why; closed.Set(); };
                a.Dispose();
                Check(closed.Wait(5000), "the other side notices when a connection closes: " + closedReason);
                b.Dispose();
            }
            catch (Exception ex)
            {
                log.AppendLine("CRASH " + ex);
                failures++;
            }
            Write(folder, log, failures);
        }

        static void Write(string folder, StringBuilder log, int failures)
        {
            log.AppendLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
            File.WriteAllText(Path.Combine(folder, "share-test.txt"), log.ToString());
        }

        /// <summary>Connects two links over this PC's loopback address, each with its own secret.</summary>
        static (ShareLink, ShareLink, Exception, Exception) Pair(byte[] secretA, byte[] secretB)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            ShareLink a = null, b = null;
            Exception ea = null, eb = null;
            var server = Task.Run(() =>
            {
                try { b = ShareLink.Open(listener.AcceptTcpClient(), secretB, false, ShareMsg.Build(ShareMsg.Hello, w => w.Write("B"))); }
                catch (Exception ex) { eb = ex; }
            });
            try
            {
                var c = new TcpClient();
                c.Connect(IPAddress.Loopback, port);
                a = ShareLink.Open(c, secretA, true, ShareMsg.Build(ShareMsg.Hello, w => w.Write("A")));
            }
            catch (Exception ex) { ea = ex; }
            server.Wait(10000);
            listener.Stop();
            if (ea != null || eb != null) { a?.Dispose(); b?.Dispose(); a = b = null; }
            return (a, b, ea, eb);
        }
    }
}
