using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GH3Singalong {
    internal struct Note {
        public int Time, Frets;
        public Note(int time, int frets) { Time = time; Frets = frets; }
    }

    internal sealed class Chart {
        public Note[] Notes;
        public string Difficulty;
        public static List<Chart> Load(string file, string song) {
            byte[] data = File.ReadAllBytes(file);
            int qb = Word(data, 4), end = checked(qb + Word(data, 8));
            if (qb < 0 || end > data.Length) throw new InvalidDataException("Invalid song chart.");
            var charts = new List<Chart>();
            foreach (string diff in new[] {"easy", "medium", "hard", "expert"}) {
                int key = Checksum(song + "_song_" + diff);
                for (int i = qb + 28; i + 20 <= end; i += 4) {
                    if (Word(data, i) != 0x00200c00 || Word(data, i + 4) != key) continue;
                    int a = checked(qb + Word(data, i + 12));
                    if (a < qb || a > end - 12 || Word(data, a) != 0x00010100) break;
                    int n = Word(data, a + 4), p = checked(qb + Word(data, a + 8));
                    if (n < 3 || n % 3 != 0 || p < qb || p > end || n > (end - p) / 4) break;
                    var notes = new List<Note>();
                    for (int k = 0; k < n; k += 3) {
                        int t = Word(data, p + k * 4), mask = Word(data, p + k * 4 + 8) & 31;
                        if (mask != 0) notes.Add(new Note(t, mask));
                    }
                    if (notes.Count != 0) charts.Add(new Chart { Notes = notes.ToArray(), Difficulty = diff });
                    break;
                }
            }
            return charts;
        }
        private static int Word(byte[] b, int i) {
            return (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
        }
        private static int Checksum(string name) {
            uint crc = 0xffffffff;
            foreach (byte b in Encoding.ASCII.GetBytes(name)) {
                crc ^= b;
                for (int j = 0; j < 8; j++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            return unchecked((int)crc);
        }
        public bool Match(int time, int held, out int error) {
            int lo = 0, hi = Notes.Length;
            while (lo < hi) {
                int mid = (lo + hi) / 2;
                if (Notes[mid].Time < time - 85) lo = mid + 1; else hi = mid;
            }
            error = 86;
            for (int i = lo; i < Notes.Length && Notes[i].Time <= time + 85; i++) {
                if (!Fingering(Notes[i].Frets, held)) continue;
                int e = time - Notes[i].Time;
                if (Math.Abs(e) < Math.Abs(error)) error = e;
            }
            return error != 86;
        }
        public static bool Fingering(int note, int held) {
            // On a single note the player may hold lower frets too.
            return note == held || ((note & (note - 1)) == 0 && (held & note) != 0 && held < note * 2);
        }
    }

    internal sealed class SongClock {
        readonly List<Chart> charts;
        readonly List<Note> recent = new List<Note>();
        readonly int firstNote;
        public bool Running { get; private set; }
        public bool Manual { get; private set; }
        public int Origin { get; private set; }
        public int Starts { get; private set; }
        public string Difficulty { get { return matched == null ? "manual" : matched.Difficulty; } }
        Chart matched;
        int lastSearch, candidateSince, candidateOrigin, burstStart, pausedPosition;
        bool confirming, canResume;
        public SongClock(List<Chart> source) {
            charts = source;
            if (charts.Count == 0) throw new InvalidDataException("No lead guitar charts.");
            firstNote = charts.Min(c => c.Notes[0].Time);
        }
        public int AudioTime(int now) { return unchecked(now - Origin - firstNote); }
        public void Reset() { recent.Clear(); Running = Manual = confirming = canResume = false; matched = null; lastSearch = 0; }
        public void Pause(int now) {
            if (Running) { pausedPosition = unchecked(now - Origin); canResume = true; }
            Running = confirming = false; recent.Clear(); lastSearch = 0;
        }
        void Lock(int origin, Chart chart) {
            Origin = origin; matched = chart; Manual = chart == null;
            Running = true; canResume = confirming = false; Starts++;
        }
        public void StartAtFirstNote(int now) { Reset(); Lock(unchecked(now - firstNote), null); }
        bool MatchBurst(Chart chart, int origin) {
            int total = 0, hits = 0, e;
            foreach (var n in recent) {
                if (chart.Match(unchecked(n.Time - origin), n.Frets, out e)) { hits++; total += Math.Abs(e); }
            }
            return hits >= recent.Count - 1 && total <= hits * 38;
        }
        bool RecognizeOpening(int now) {
            if (recent.Count < 7 || recent[0].Time != burstStart || unchecked(now - burstStart) > 6200 ||
                unchecked(now - burstStart) < 1100 || recent.Select(x => x.Frets).Distinct().Count() < 3) return false;
            foreach (var chart in charts) {
                if (Running && MatchBurst(chart, Origin)) return false;
            }
            foreach (var chart in charts) {
                for (int k = 0; k < 3; k++) {
                    if (!Chart.Fingering(chart.Notes[k].Frets, recent[0].Frets)) continue;
                    int origin = unchecked(burstStart - chart.Notes[k].Time);
                    if (!MatchBurst(chart, origin)) continue;
                    Lock(origin, chart); return true;
                }
            }
            return false;
        }
        public void Strum(int now, int held) {
            if (held == 0) return;
            if (recent.Count == 0 || unchecked(now - recent[recent.Count - 1].Time) > 2000) {
                recent.Clear(); burstStart = now; confirming = false;
            }
            recent.RemoveAll(x => unchecked(now - x.Time) > 12000);
            if (recent.Count == 0 || unchecked(now - recent[recent.Count - 1].Time) > 35)
                recent.Add(new Note(now, held));
            if (recent.Count > 22) recent.RemoveAt(0);
            if (RecognizeOpening(now)) return;
            int e;
            if (Running) {
                if (matched != null && matched.Match(unchecked(now - Origin), held, out e))
                    Origin = unchecked(Origin + e / 12);
                return;
            }
            // A few matching strums near the pause position also recognize Resume.
            if (canResume && recent.Count >= 5 && recent.Count <= 12 && matched != null) {
                foreach (var anchor in matched.Notes) {
                    if (anchor.Time < pausedPosition - 300 || anchor.Time > pausedPosition + 4000) continue;
                    int origin = unchecked(recent[0].Time - anchor.Time);
                    if (MatchBurst(matched, origin)) { Lock(origin, matched); return; }
                }
            }
            if (recent.Count < 14 || unchecked(now - recent[0].Time) < 3500 ||
                unchecked(now - lastSearch) < 200 && lastSearch != 0) return;
            lastSearch = now;
            if (recent.Select(x => x.Frets).Distinct().Count() < 3) return;
            int bestScore = -1, otherScore = -1, bestOrigin = 0;
            Chart best = null;
            foreach (Chart chart in charts) {
                foreach (Note anchor in chart.Notes) {
                    if (!Chart.Fingering(anchor.Frets, held)) continue;
                    int origin = unchecked(now - anchor.Time), hits = 0, totalError = 0, correction = 0;
                    foreach (Note played in recent) {
                        if (!chart.Match(unchecked(played.Time - origin), played.Frets, out e)) continue;
                        hits++; totalError += Math.Abs(e); correction += e;
                    }
                    if (hits < 14 || hits * 100 < recent.Count * 90 || totalError > hits * 38) continue;
                    int score = hits * 100 - totalError / hits;
                    origin = unchecked(origin + correction / hits);
                    if (score > bestScore) {
                        if (best != null && Math.Abs(unchecked(origin - bestOrigin)) > 600)
                            otherScore = Math.Max(otherScore, bestScore);
                        bestScore = score; bestOrigin = origin; best = chart;
                    } else if (Math.Abs(unchecked(origin - bestOrigin)) > 600)
                        otherScore = Math.Max(otherScore, score);
                }
            }
            if (best == null || bestScore - otherScore < 65) return;
            if (!confirming || unchecked(now - candidateSince) > 12000 ||
                Math.Abs(unchecked(bestOrigin - candidateOrigin)) > 150) {
                confirming = true; candidateSince = now; candidateOrigin = bestOrigin; return;
            }
            if (unchecked(now - candidateSince) < 2200) return;
            Lock(bestOrigin, best);
        }
    }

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
