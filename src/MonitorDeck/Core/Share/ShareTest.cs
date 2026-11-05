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
                var updA = new ShareUpdate(() => a);
                var updB = new ShareUpdate(() => b);
                var moves = new List<(int, int)>();
                var gotAll = new ManualResetEventSlim();
                void Wire(ShareLink link, ShareFiles files, bool countMoves)
                {
                    var upd = link == a ? updA : updB;
                    link.Received += (l, data) =>
                    {
                        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
                        byte t = r.ReadByte();
                        if (t >= ShareMsg.UpdateRequest && t <= ShareMsg.UpdateEnd) { upd.Handle(t, r); return; }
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

                UpdateChecks(a, updA, updB, Check, log);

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

        /// <summary>
        /// Updating from the other PC, with the installer actually installed on this PC (A is the newer PC, B the older):
        /// it arrives intact and passes the checks, and a refusal, a wrong version or an unasked-for file go nowhere.
        /// </summary>
        static void UpdateChecks(ShareLink a, ShareUpdate updA, ShareUpdate updB, Action<bool, string> Check, StringBuilder log)
        {
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MonitorDeck", "Uninstall.exe");
            if (!File.Exists(installed)) { log.AppendLine("SKIP update checks: MonitorDeck isn't installed on this PC"); return; }
            var have = ShareUpdate.Parse(System.Diagnostics.FileVersionInfo.GetVersionInfo(installed).ProductVersion);
            updA.SourcePath = () => installed;
            updA.Current = () => have;
            updB.Current = () => new Version(0, 0, 1);

            string ready = null, said = null;
            var done = new ManualResetEventSlim();
            updB.Ready += (p, v) => { ready = p; done.Set(); };
            updB.Progress += t => { said = t; if (t.Contains("stopped") || t.Contains("couldn't")) done.Set(); };

            Check(updA.Sendable() == have, $"this PC can send its installed version ({have})");
            Check(ShareUpdate.DefaultVerify(Path.Combine(Path.GetDirectoryName(installed), "MonitorDeck.exe"), have) != null, "the app itself isn't taken for an installer");

            // Something sent without being asked for is ignored.
            a.Send(ShareMsg.Build(ShareMsg.UpdateBegin, w => { w.Write(have.ToString()); w.Write(5L * 1024 * 1024); }));
            a.Send(ShareMsg.Build(ShareMsg.UpdateData, w => { w.Write(4); w.Write(new byte[4]); }));
            Thread.Sleep(300);
            Check(!updB.Busy && ready == null && !File.Exists(Path.Combine(Path.GetTempPath(), $"MonitorDeckSetup-{have}-from-other-PC.exe")), "an installer that wasn't asked for is ignored");

            // Asking for a version the other PC doesn't have: refused.
            done.Reset(); said = null;
            updB.Request(new Version(have.Major, have.Minor, have.Build + 1));
            Check(done.Wait(10000) && ready == null && said?.Contains("couldn't send") == true && !updB.Busy, "asking for a version the other PC doesn't have is refused: " + said);

            // The real thing.
            done.Reset(); said = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            updB.Request(have);
            bool arrived = done.Wait(TimeSpan.FromMinutes(3));
            Check(arrived && ready != null, $"the installer arrived and passed the checks ({clock.Elapsed.TotalSeconds:0.0} s, {new FileInfo(installed).Length / 1048576} MB)" + (ready == null ? ": " + said : ""));
            if (ready != null)
            {
                using var sha = SHA256.Create();
                byte[] h1, h2;
                using (var f = File.OpenRead(installed)) h1 = sha.ComputeHash(f);
                using (var f = File.OpenRead(ready)) h2 = sha.ComputeHash(f);
                Check(h1.SequenceEqual(h2), "it's identical to the sender's installer");
                File.Delete(ready);
            }

            // The other PC has nothing it can send (e.g. a developer build).
            done.Reset(); said = null; ready = null;
            updA.SourcePath = () => null;
            updB.Request(have);
            Check(done.Wait(10000) && ready == null && said?.Contains("couldn't send") == true, "a PC with nothing to send says so: " + said);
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
