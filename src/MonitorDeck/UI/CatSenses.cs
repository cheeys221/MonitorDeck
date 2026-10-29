using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using MonitorDeck.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.FaceAnalysis;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The cat's voice. Uses real recordings if any are in the "CatSounds" folder (meow*.wav, mrrp*.wav, purr*.wav),
    /// otherwise sounds it makes itself: a voice with a rising-then-falling pitch shaped by moving "mouth" resonances
    /// (the m-e-o-w), a short rolled chirp, and a purr made of soft pulses with a breathing rhythm.
    /// Must be used on the pet's thread (it has a dispatcher, which the players need).
    /// </summary>
    public sealed class CatSounds : IDisposable
    {
        public static string Folder => Path.Combine(AppPaths.DataDir, "CatSounds");
        readonly Random _r = new Random();
        readonly List<MediaPlayer> _playing = new List<MediaPlayer>();
        readonly Dictionary<string, MediaPlayer> _purrs = new Dictionary<string, MediaPlayer>();
        public double Volume = 0.4;
        public bool On = true;

        /// <summary>
        /// A pet's sound, in its own voice: "meow" / "mrrp" / "purr" / "purr-stop" from the pet, turned into a cat's
        /// meow, chirp and purr, a hamster's squeaks, or a chinchilla's barking chirps ("None" stays quiet).
        /// </summary>
        public void Play(string what, string voice = "Cat", string pet = "")
        {
            if (what == "purr-stop") { StopPurr(pet); return; }
            if (!On || voice == "None") return;
            bool purr = what == "purr";
            what = voice switch
            {
                "Hamster" => purr ? null : "squeak",
                "Chinchilla" => purr ? null : "chin",
                "Dog" => purr ? null : "bark",
                "Fox" => purr ? null : "yip",
                "Bunny" => purr ? null : "snuffle",
                "Guinea pig" => purr ? "purr" : "wheek", // guinea pigs really do purr
                "Hedgehog" => purr ? null : "huff",
                _ => what,
            };
            if (what == null) return;
            try
            {
                if (what == "purr") { StartPurr(pet); return; }
                var file = Pick(what);
                if (file == null) return;
                var p = new MediaPlayer { Volume = Volume };
                p.MediaEnded += (s, e) => { p.Close(); _playing.Remove(p); };
                p.MediaFailed += (s, e) => { p.Close(); _playing.Remove(p); };
                p.Open(new Uri(file));
                p.Play();
                _playing.Add(p);
            }
            catch (Exception ex) { Log.Error(ex, "Pet sound"); }
        }

        void StartPurr(string pet)
        {
            if (_purrs.ContainsKey(pet)) return;
            var file = Pick("purr");
            if (file == null) return;
            var p = new MediaPlayer { Volume = Volume * 0.8 };
            p.MediaEnded += (s, e) => { if (_purrs.ContainsKey(pet)) { p.Position = TimeSpan.Zero; p.Play(); } };
            p.Open(new Uri(file));
            p.Play();
            _purrs[pet] = p;
        }

        public void StopPurr(string pet)
        {
            if (!_purrs.TryGetValue(pet, out var p)) return;
            _purrs.Remove(pet);
            p.Stop();
            p.Close();
        }

        /// <summary>A real recording if there is one (picked at random), else the made-up sound.</summary>
        string Pick(string what)
        {
            Directory.CreateDirectory(Folder);
            var real = Directory.GetFiles(Folder, what + "*.wav").Where(f => !Path.GetFileName(f).StartsWith("synth-")).ToArray();
            if (real.Length == 0 && what == "mrrp") real = Directory.GetFiles(Folder, "meow*.wav").Where(f => !Path.GetFileName(f).StartsWith("synth-")).ToArray();
            if (real.Length > 0) return real[_r.Next(real.Length)];
            int variant = what == "purr" ? 0 : _r.Next(3);
            var path = Path.Combine(Folder, $"synth-{what}-{variant}.wav");
            if (!File.Exists(path)) File.WriteAllBytes(path, Wav(what switch { "mrrp" => Mrrp(variant), "purr" => Purr(), "squeak" => Squeak(variant), "chin" => ChinChirp(variant),
                "bark" => Bark(variant), "yip" => Yip(variant), "snuffle" => Snuffle(variant), "wheek" => Wheek(variant), "huff" => Huff(variant), _ => Meow(variant) }));
            return path;
        }

        public void Dispose()
        {
            foreach (var pet in _purrs.Keys.ToList()) StopPurr(pet);
            foreach (var p in _playing) p.Close();
            _playing.Clear();
        }

        // ---------------- making the sounds ----------------

        const int Rate = 22050;

        /// <summary>A two-pole resonator (one "mouth" resonance), retuned as the sound goes on.</summary>
        sealed class Resonator
        {
            double _b0, _b2, _a1, _a2, _x1, _x2, _y1, _y2;
            public void Tune(double f, double q)
            {
                double w = 2 * Math.PI * f / Rate, alpha = Math.Sin(w) / (2 * q), a0 = 1 + alpha;
                _b0 = alpha / a0; _b2 = -alpha / a0; _a1 = -2 * Math.Cos(w) / a0; _a2 = (1 - alpha) / a0;
            }
            public double Run(double x)
            {
                double y = _b0 * x + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
                _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
                return y;
            }
        }

        static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

        /// <summary>Meow: pitch rises then falls (variant 0 classic, 1 short high "mew", 2 long pleading one), mouth opening then closing.</summary>
        static float[] Meow(int variant)
        {
            double dur = variant switch { 1 => 0.38, 2 => 0.95, _ => 0.62 };
            double f0a = variant == 1 ? 620 : 470, f0p = variant == 1 ? 900 : variant == 2 ? 780 : 720, f0b = variant == 2 ? 430 : 520;
            int n = (int)(dur * Rate);
            var output = new float[n];
            var r1 = new Resonator(); var r2 = new Resonator(); var r3 = new Resonator();
            var rnd = new Random(11 + variant);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, u = t / dur;
                double f0 = u < 0.35 ? f0a + (f0p - f0a) * Smooth(u / 0.35) : f0p + (f0b - f0p) * Smooth((u - 0.35) / 0.65);
                f0 *= 1 + 0.013 * Math.Sin(2 * Math.PI * 5.5 * t);
                phase += 2 * Math.PI * f0 / Rate;
                double src = 0;
                for (int k = 1; k <= 14; k++) src += Math.Sin(k * phase) / Math.Pow(k, 1.15);
                src += (rnd.NextDouble() - 0.5) * 0.35; // breath
                if (i % 32 == 0)
                {
                    double open = Math.Sin(Math.PI * Math.Min(1, u * 1.1)); // m … ee … ow
                    r1.Tune(420 + 560 * open, 5);
                    r2.Tune(1900 - 750 * u, 7);
                    r3.Tune(2900, 9);
                }
                double y = r1.Run(src) + 0.7 * r2.Run(src) + 0.3 * r3.Run(src);
                double env = Math.Min(1, t / 0.05) * (u > 0.75 ? Math.Cos((u - 0.75) / 0.25 * Math.PI / 2) : 1);
                output[i] = (float)(y * env);
            }
            return Normalize(output, 0.8);
        }

        /// <summary>A short rolled chirp ("mrrp?") with a rising pitch.</summary>
        static float[] Mrrp(int variant)
        {
            double dur = 0.32 + variant * 0.05;
            int n = (int)(dur * Rate);
            var output = new float[n];
            var r1 = new Resonator(); var r2 = new Resonator();
            r1.Tune(620, 5); r2.Tune(1500, 6);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, u = t / dur;
                double f0 = 380 + 260 * Smooth(u) + variant * 40;
                phase += 2 * Math.PI * f0 / Rate;
                double src = 0;
                for (int k = 1; k <= 10; k++) src += Math.Sin(k * phase) / k;
                double roll = 1 - 0.65 * (0.5 + 0.5 * Math.Sin(2 * Math.PI * 28 * t)); // the rolled "rr"
                double env = Math.Min(1, t / 0.03) * Math.Min(1, (dur - t) / 0.08);
                output[i] = (float)((r1.Run(src) + 0.6 * r2.Run(src)) * roll * env);
            }
            return Normalize(output, 0.7);
        }

        /// <summary>A purr: soft pulses about 26 times a second, louder breathing in and out, made to loop seamlessly.</summary>
        static float[] Purr()
        {
            const double breath = 1.9, dur = breath * 2;
            int n = (int)(dur * Rate), period = Rate / 26;
            var output = new float[n];
            var rnd = new Random(5);
            double lp = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate;
                int inPulse = i % period;
                double pulse = Math.Exp(-inPulse / (Rate * 0.006)) * (rnd.NextDouble() * 2 - 1);
                lp += (pulse - lp) * 0.08; // muffled
                double br = 0.5 + 0.5 * Math.Abs(Math.Sin(Math.PI * t / breath));
                output[i] = (float)(lp * br);
            }
            return Normalize(output, 0.6);
        }

        /// <summary>A hamster squeak: two or three tiny high chirps that wobble up and down.</summary>
        static float[] Squeak(int variant)
        {
            int syllables = 2 + variant % 2;
            double syl = 0.065, gap = 0.04, dur = syllables * (syl + gap);
            int n = (int)(dur * Rate);
            var output = new float[n];
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = syl + gap;
                int which = (int)(t / cycle);
                double v = (t - which * cycle) / syl;
                if (v > 1) continue;
                double f = 2700 + 900 * Math.Sin(Math.PI * v) + variant * 180 + which * 120 + 120 * Math.Sin(2 * Math.PI * 55 * t);
                phase += 2 * Math.PI * f / Rate;
                double env = Math.Sin(Math.PI * v);
                output[i] = (float)((Math.Sin(phase) + 0.3 * Math.Sin(2 * phase)) * env * env);
            }
            return Normalize(output, 0.55);
        }

        /// <summary>A chinchilla's call: a run of short, slightly noisy barking chirps.</summary>
        static float[] ChinChirp(int variant)
        {
            int pulses = 3 + variant;
            double pulse = 0.035, gap = 0.055, dur = pulses * (pulse + gap);
            int n = (int)(dur * Rate);
            var output = new float[n];
            var res = new Resonator(); res.Tune(1700 + variant * 150, 4);
            var rnd = new Random(23 + variant);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = pulse + gap;
                double v = (t - (int)(t / cycle) * cycle) / pulse;
                double env = v <= 1 ? Math.Sin(Math.PI * v) : 0;
                phase += 2 * Math.PI * (1300 - 300 * v) / Rate;
                double src = Math.Sin(phase) * 0.6 + (rnd.NextDouble() - 0.5) * 0.8;
                output[i] = (float)(res.Run(src) * env);
            }
            return Normalize(output, 0.6);
        }

        /// <summary>A dog's "woof": a voiced burst whose pitch drops, through an open-then-closing mouth (1–2 woofs; variant 2 a higher puppy yap).</summary>
        static float[] Bark(int variant)
        {
            int woofs = variant == 1 ? 2 : 1;
            double one = variant == 2 ? 0.13 : 0.2, gap = 0.12, dur = woofs * (one + gap);
            double hi = variant == 2 ? 620 : 340, lo = variant == 2 ? 380 : 170;
            int n = (int)(dur * Rate);
            var output = new float[n];
            var r1 = new Resonator(); var r2 = new Resonator();
            var rnd = new Random(31 + variant);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = one + gap;
                double v = (t - (int)(t / cycle) * cycle) / one;
                if (v > 1) continue;
                double f0 = hi + (lo - hi) * Smooth(v);
                phase += 2 * Math.PI * f0 / Rate;
                double src = 0;
                for (int k = 1; k <= 18; k++) src += Math.Sin(k * phase) / k;
                src += (rnd.NextDouble() - 0.5) * (v < 0.15 ? 2.0 : 0.6); // the rough start
                if (i % 32 == 0) { double open = Math.Sin(Math.PI * Math.Min(1, v * 1.3)); r1.Tune(500 + 600 * open, 5); r2.Tune(1300 + 900 * open, 6); }
                double env = Math.Min(1, v * 25) * Math.Pow(1 - v, 1.4);
                output[i] = (float)((r1.Run(src) + 0.6 * r2.Run(src)) * env);
            }
            return Normalize(output, 0.65);
        }

        /// <summary>A fox's yip: short, high and a bit hoarse, the pitch jumping up and falling away (2–3 in a row).</summary>
        static float[] Yip(int variant)
        {
            int yips = 2 + variant % 2;
            double one = 0.11, gap = 0.09, dur = yips * (one + gap);
            int n = (int)(dur * Rate);
            var output = new float[n];
            var res = new Resonator(); res.Tune(1800 + variant * 200, 3);
            var rnd = new Random(41 + variant);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = one + gap;
                double v = (t - (int)(t / cycle) * cycle) / one;
                if (v > 1) continue;
                double f0 = (v < 0.3 ? 800 + 700 * Smooth(v / 0.3) : 1500 - 800 * Smooth((v - 0.3) / 0.7)) + variant * 60;
                phase += 2 * Math.PI * f0 / Rate;
                double src = Math.Sin(phase) + 0.5 * Math.Sin(2 * phase) + 0.25 * Math.Sin(3 * phase) + (rnd.NextDouble() - 0.5) * 0.7;
                double env = Math.Sin(Math.PI * v);
                output[i] = (float)((0.6 * src + res.Run(src)) * env);
            }
            return Normalize(output, 0.55);
        }

        /// <summary>A bunny's quiet snuffles: a few soft, quick sniffs of breathy noise.</summary>
        static float[] Snuffle(int variant)
        {
            int sniffs = 3 + variant;
            double one = 0.05, gap = 0.06, dur = sniffs * (one + gap);
            int n = (int)(dur * Rate);
            var output = new float[n];
            var res = new Resonator(); res.Tune(3200 + variant * 300, 1.5);
            var rnd = new Random(51 + variant);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = one + gap;
                double v = (t - (int)(t / cycle) * cycle) / one;
                double env = v <= 1 ? Math.Sin(Math.PI * v) : 0;
                output[i] = (float)(res.Run(rnd.NextDouble() - 0.5) * env);
            }
            return Normalize(output, 0.3);
        }

        /// <summary>A guinea pig's "wheek": a loud whistle sliding up and back, repeated.</summary>
        static float[] Wheek(int variant)
        {
            int calls = 2 + variant % 2;
            double one = 0.32, gap = 0.08, dur = calls * (one + gap);
            int n = (int)(dur * Rate);
            var output = new float[n];
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = one + gap;
                double v = (t - (int)(t / cycle) * cycle) / one;
                if (v > 1) continue;
                double f = (v < 0.75 ? 1300 + 1500 * Smooth(v / 0.75) : 2800 - 600 * Smooth((v - 0.75) / 0.25)) + variant * 90;
                f *= 1 + 0.02 * Math.Sin(2 * Math.PI * 28 * t);
                phase += 2 * Math.PI * f / Rate;
                double env = Math.Min(1, v * 12) * Math.Min(1, (1 - v) * 8);
                output[i] = (float)((Math.Sin(phase) + 0.25 * Math.Sin(2 * phase)) * env);
            }
            return Normalize(output, 0.5);
        }

        /// <summary>A hedgehog's huffs and snuffles: low, puffy bursts of breath.</summary>
        static float[] Huff(int variant)
        {
            int puffs = 4 + variant;
            double one = 0.07, gap = 0.05, dur = puffs * (one + gap);
            int n = (int)(dur * Rate);
            var output = new float[n];
            var res = new Resonator(); res.Tune(700 + variant * 120, 2);
            var rnd = new Random(61 + variant);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, cycle = one + gap;
                double v = (t - (int)(t / cycle) * cycle) / one;
                double env = v <= 1 ? Math.Pow(Math.Sin(Math.PI * v), 0.7) * (1 - v * 0.4) : 0;
                output[i] = (float)(res.Run(rnd.NextDouble() - 0.5) * env);
            }
            return Normalize(output, 0.45);
        }

        static float[] Normalize(float[] s, double peak)
        {
            double m = s.Max(v => Math.Abs(v));
            if (m > 0) for (int i = 0; i < s.Length; i++) s[i] = (float)(s[i] / m * peak);
            return s;
        }

        static byte[] Wav(float[] samples)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            int bytes = samples.Length * 2;
            w.Write("RIFF".ToCharArray()); w.Write(36 + bytes); w.Write("WAVE".ToCharArray());
            w.Write("fmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data".ToCharArray()); w.Write(bytes);
            foreach (var v in samples) w.Write((short)Math.Clamp(v * 32767, -32768, 32767));
            w.Flush();
            return ms.ToArray();
        }

#if DEBUG
        /// <summary>Test builds: writes the made-up sounds to a folder.</summary>
        public static void WriteSynth(string dir)
        {
            Directory.CreateDirectory(dir);
            for (int v = 0; v < 3; v++) { File.WriteAllBytes(Path.Combine(dir, $"meow-{v}.wav"), Wav(Meow(v))); File.WriteAllBytes(Path.Combine(dir, $"mrrp-{v}.wav"), Wav(Mrrp(v))); }
            File.WriteAllBytes(Path.Combine(dir, "purr.wav"), Wav(Purr()));
            for (int v = 0; v < 3; v++) foreach (var (name, make) in new (string, Func<int, float[]>)[] { ("bark", Bark), ("yip", Yip), ("snuffle", Snuffle), ("wheek", Wheek), ("huff", Huff), ("squeak", Squeak), ("chin", ChinChirp) }) File.WriteAllBytes(Path.Combine(dir, $"{name}-{v}.wav"), Wav(make(v)));
        }
#endif
    }

    /// <summary>
    /// The cat's eyes on you: reads the camera a few times a second and asks Windows' built-in face detector whether
    /// someone is in front of the screen, and where. It only finds faces; it can't tell who someone is. Pictures stay
    /// in memory just long enough to check them — nothing is saved or sent anywhere. The camera light is on while it runs.
    /// </summary>
    public sealed class CatCamera : IDisposable
    {
        MediaCapture _cap;
        MediaFrameReader _reader;
        FaceDetector _faces;
        volatile bool _busy, _stopped;
        DateTime _last;

        /// <summary>(someone there, where across: -1 their left … 1 their right, how big the face is: 0..1).</summary>
        public event Action<bool, double, double> Seen;
        public string Problem { get; private set; }

        public async Task StartAsync()
        {
            try
            {
                var groups = await MediaFrameSourceGroup.FindAllAsync();
                var pick = groups.Select(g => (Group: g, Info: g.SourceInfos.FirstOrDefault(i => i.SourceKind == MediaFrameSourceKind.Color && i.MediaStreamType == MediaStreamType.VideoRecord)))
                                 .FirstOrDefault(x => x.Info != null);
                if (pick.Group == null) { Problem = "No camera found."; return; }
                _cap = new MediaCapture();
                await _cap.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    SourceGroup = pick.Group,
                    SharingMode = MediaCaptureSharingMode.SharedReadOnly, // don't take the camera away from video calls
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                });
                _faces = await FaceDetector.CreateAsync();
                _reader = await _cap.CreateFrameReaderAsync(_cap.FrameSources[pick.Info.Id]);
                _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                _reader.FrameArrived += OnFrame;
                await _reader.StartAsync();
                if (_stopped) Dispose();
            }
            catch (UnauthorizedAccessException) { Problem = "Windows isn't letting apps use the camera (Settings › Privacy & security › Camera › Let desktop apps access your camera)."; Dispose(); }
            catch (Exception ex) { Problem = "Couldn't start the camera: " + ex.Message; Log.Error(ex, "Cat camera"); Dispose(); }
        }

        async void OnFrame(MediaFrameReader r, MediaFrameArrivedEventArgs e)
        {
            if (_busy || _stopped || (DateTime.UtcNow - _last).TotalMilliseconds < 330) return;
            _busy = true;
            _last = DateTime.UtcNow;
            try
            {
                using var frame = r.TryAcquireLatestFrame();
                var bmp = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (bmp == null) return;
                using var gray = FaceDetector.IsBitmapPixelFormatSupported(bmp.BitmapPixelFormat) ? SoftwareBitmap.Copy(bmp) : SoftwareBitmap.Convert(bmp, BitmapPixelFormat.Gray8);
                var found = await _faces.DetectFacesAsync(gray);
                if (found.Count == 0) { Seen?.Invoke(false, 0, 0); return; }
                var f = found.OrderByDescending(x => x.FaceBox.Width).First().FaceBox;
                double cx = (f.X + f.Width / 2.0) / gray.PixelWidth;
                // The camera faces you, so your left is on the right of its picture.
                Seen?.Invoke(true, -(cx * 2 - 1), (double)f.Width / gray.PixelWidth);
            }
            catch (Exception ex) { Log.Error(ex, "Cat camera frame"); }
            finally { _busy = false; }
        }

        public void Dispose()
        {
            _stopped = true;
            try { if (_reader != null) { _reader.FrameArrived -= OnFrame; _ = _reader.StopAsync(); _reader.Dispose(); } } catch { }
            try { _cap?.Dispose(); } catch { }
            _reader = null; _cap = null;
        }
    }
}
