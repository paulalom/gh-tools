using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GH3Singalong {
    internal sealed class TimedLyrics {
        static readonly Regex Tag = new Regex(@"\[(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?\]");
        readonly SortedList<int, string> lines = new SortedList<int, string>();
        public int Count { get { return lines.Count; } }
        public TimedLyrics(string lrc) {
            var offsetTag = Regex.Match(lrc, @"\[offset:\s*([+-]?\d+)\]", RegexOptions.IgnoreCase);
            int offset = 0;
            if (offsetTag.Success) int.TryParse(offsetTag.Groups[1].Value, out offset);
            foreach (string row in lrc.Replace("\r", "").Split('\n')) {
                var tags = Tag.Matches(row);
                if (tags.Count == 0) continue;
                string text = Tag.Replace(row, "").Trim();
                foreach (Match tag in tags) {
                    int minutes = int.Parse(tag.Groups[1].Value, CultureInfo.InvariantCulture);
                    int seconds = int.Parse(tag.Groups[2].Value, CultureInfo.InvariantCulture);
                    int ms = int.Parse(tag.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
                    lines[(minutes * 60 + seconds) * 1000 + ms - offset] = text;
                }
            }
        }
        public string At(int time) {
            int lo = 0, hi = lines.Count;
            while (lo < hi) {
                int mid = (lo + hi) / 2;
                if (lines.Keys[mid] <= time) lo = mid + 1; else hi = mid;
            }
            if (lo == 0 || time - lines.Keys[lo - 1] > 8500) return "";
            return lines.Values[lo - 1];
        }
    }
}
