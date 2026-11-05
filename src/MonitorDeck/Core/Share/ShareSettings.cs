using System;
using System.Security.Cryptography;
using System.Text;

namespace MonitorDeck.Core
{
    /// <summary>Sharing this PC's mouse, keyboard, clipboard and dragged files with another PC on the network.</summary>
    public sealed class ShareSettings : Observable
    {
        public static readonly string[] Sides = { "Left", "Right", "Above", "Below" };

        bool _enabled, _shareClipboard = true;
        string _key = "", _side = "Right", _peerHost = "", _dropFolder = "";

        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
        /// <summary>Both PCs need the same key. Only PCs that know it can connect.</summary>
        public string Key { get => _key; set => Set(ref _key, value); }
        /// <summary>Where the other PC sits, seen from this one: the cursor crosses over at that edge.</summary>
        public string Side { get => _side; set => Set(ref _side, value); }
        /// <summary>When <see cref="Side"/> was last chosen (UTC ticks), so the newest choice wins on both PCs.</summary>
        public long SideSetAt { get; set; }
        /// <summary>The other PC's name or IP address, for networks where it can't be found automatically. Optional.</summary>
        public string PeerHost { get => _peerHost; set => Set(ref _peerHost, value); }
        /// <summary>Copied text goes along when the cursor moves to the other PC.</summary>
        public bool ShareClipboard { get => _shareClipboard; set => Set(ref _shareClipboard, value); }
        /// <summary>Where files dropped onto something that isn't a folder are saved. Blank: Downloads.</summary>
        public string DropFolder { get => _dropFolder; set => Set(ref _dropFolder, value); }
        /// <summary>A version offered by the other PC that the person said no to (offered again only once a newer one turns up).</summary>
        public string SkippedUpdate { get; set; } = "";

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Key)) Key = NewKey();
            if (Array.IndexOf(Sides, Side) < 0) Side = "Right";
            PeerHost ??= "";
            DropFolder ??= "";
        }

        public static string Opposite(string side) => side switch
        {
            "Left" => "Right",
            "Right" => "Left",
            "Above" => "Below",
            _ => "Above",
        };

        /// <summary>A random key like "K7QMP-2XRWN-..." (letters that are easy to tell apart when typing).</summary>
        public static string NewKey()
        {
            const string letters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
            var sb = new StringBuilder();
            for (int i = 0; i < 20; i++)
            {
                if (i > 0 && i % 5 == 0) sb.Append('-');
                sb.Append(letters[RandomNumberGenerator.GetInt32(letters.Length)]);
            }
            return sb.ToString();
        }
    }
}
