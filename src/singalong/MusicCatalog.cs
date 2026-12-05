using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace GH3Singalong {
    internal sealed class MusicTrack {
        public string Id, Title, Artist;
        public int Duration, LeadIn;
        public uint[][] Prints;
    }
    internal sealed class Catalog {
        public readonly List<MusicTrack> Tracks = new List<MusicTrack>();
        public Catalog(string path) {
            var json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            foreach (var item in json.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(path))) {
                var track = new MusicTrack { Id = (string)item["id"], Title = (string)item["title"],
                    Artist = (string)item["artist"], Duration = (int)item["durationMs"], LeadIn = (int)item["leadInMs"] };
                if (!Regex.IsMatch(track.Id, "^[a-z0-9_]+$")) throw new InvalidDataException("Invalid track identifier.");
                track.Prints = new[]{"full", "backing", "preview"}.Select(k => {
                    var bytes = Convert.FromBase64String((string)item[k]);
                    var words = new uint[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, words, 0, bytes.Length);
                    return words;
                }).ToArray();
                Tracks.Add(track);
            }
        }
    }
    internal static class LyricStore {
        static string Normal(string s) {
            return new string((s ?? "").Normalize(NormalizationForm.FormD).ToLowerInvariant()
                .Where(char.IsLetterOrDigit).ToArray());
        }
        internal static string LocalFile(string game, MusicTrack t) {
            return Path.Combine(Path.GetDirectoryName(game), "Lyrics", t.Id + ".lrc");
        }
        static string Put(string file, string text) {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                try { File.Move(tmp, file); } catch (IOException) { if (!File.Exists(file)) throw; }
            } finally { if (File.Exists(tmp)) File.Delete(tmp); }
            return File.ReadAllText(file);
        }
        internal static string Load(string game, MusicTrack track) {
            string file = LocalFile(game, track);
            if (File.Exists(file)) return File.ReadAllText(file);
            if (track.Id == "mynameisjonas") {
                string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GH3Singalong", "mynameisjonas.lrc");
                if (File.Exists(old)) return Put(file, File.ReadAllText(old));
            }
            if (new[]{"cliffsofdover","impulse","bossslash","bosstom"}.Contains(track.Id)) return null;
            string artist = track.Artist, title = track.Title;
            if (track.Id == "bossdevil") { title = "The Devil Went Down to Georgia"; artist = "Steve Ouimette"; }
            var url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) +
                "&artist_name=" + Uri.EscapeDataString(artist);
            string result = Search(url, track, artist, title);
            if (result == null)
                result = Search("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(artist + " " + title), track, artist, title);
            return result == null ? null : Put(file, result);
        }
        static string Search(string url, MusicTrack track, string artist, string title) {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "GH3 Singalong/1.1"; req.Timeout = 15000; req.ReadWriteTimeout = 15000;
            using (var response = req.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream())) {
                var items = new JavaScriptSerializer().Deserialize<List<Dictionary<string,object>>>(reader.ReadToEnd());
                double duration = (track.Duration - track.LeadIn) / 1000.0;
                var best = items.Where(x => Normal(x["artistName"] as string) == Normal(artist)
                    && Normal(x["trackName"] as string) == Normal(title) && x["syncedLyrics"] is string)
                    .OrderBy(x => Math.Abs(Convert.ToDouble(x["duration"], CultureInfo.InvariantCulture) - duration))
                    .FirstOrDefault();
                if (best == null || Math.Abs(Convert.ToDouble(best["duration"]) - duration) > Math.Max(18, duration * .10)) return null;
                string text = (string)best["syncedLyrics"];
                return new TimedLyrics(text).Count > 0 ? text : null;
            }
        }
    }
}
