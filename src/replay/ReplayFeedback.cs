using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GH3Singalong {
    internal struct Note {
        public int Time, Frets;
        public Note(int time, int frets) { Time = time; Frets = frets; }
    }

    internal static class ReplayFeedback {
        const int FrameRate = ReplayCapture.Fps;
        const int ScoreWidth = 146, ScoreHeight = 28;
        const int ScanWidth = 256, FlashHeight = 28;
        const int HitPoints = 45, HitTolerance = 34, DefaultVideoLag = 75, GlowDuration = 200;
        static readonly int[] Slots = { 12, 34, 55, 77, 99, 120 };
        // Normalized pixel occupancy of GH3's score glyphs in the standard
        // single-player HUD. Each bit represents one cell in a 6×7 grid.
        static readonly ulong[][] Digits = {
            new ulong[] {0x3fff186187fUL,0x3fff1c71c7f},
            new ulong[] {0x73c1041041UL,0xfe530c30c3,0xffd71c30c7,0x1ffc31c30c3,0x201c5041061,0x211c5041861,0x211e5071061,0x239e5841061,0x3fe430c30c3,0x3fec30c30c3,0x3fec31c30c3,0x3ffc30c30c3},
            new ulong[] {0x3f741fffc3fUL,0x3f7c1ff5c3f,0x3f7c1ffe83f,0x3f7c1fffc3f,0x3ffc1ffbc3f,0x3ffc1fff83f,0x3ffc1fffc3f,0x3ffc1ffffbf,0x3ffc1ffffff},
            new ulong[] {0x3f7c17c903fUL,0x3ff817cf07f,0x3ffc17cd07f,0x3ffc17cf07f,0x3ffc17cf87f},
            new ulong[] {0x31cd67ffc1UL,0x719fefffc3,0x71cd67ffc1,0x73dbcfffc3},
            new ulong[] {0x3ffa0ffd07fUL,0x3ffb0fe107f,0x3ffb0ff107f,0x3ffb0ff307f,0x3ffb0ffd07f,0x3ffb0fff07f,0x3fff0ff107f,0x3fff0ff307f,0x3fff0fff07f,0x3fff0fff87f,0x3fff0fffc7f,0x3fff8fcf37f},
            new ulong[] {0x3efa0ff587fUL,0x3efa0ffd83f,0x3efa0ffd87f,0x3efb0ff787f,0x3efb0ffdc7f,0x3efb0fff87f},
            new ulong[] {0x3fec318c610UL,0x3ff4318c218,0x3ffc218c610,0x3ffc218c618,0x3ffc218c638,0x3ffc318e218},
            new ulong[] {0x1f7d3fb587fUL,0x1f7d3fb5c7f,0x1f7d3fbcc7f,0x1fff3bffc7f,0x3fff3bfdc7f,0x3fff3ff3c7f,0x3fff3ff5c7f},
            new ulong[] {0x3ffe1ff907fUL,0x3ffe1ffd07f,0x3fff1ffd07f,0x3fff1fff07f}
        };
        static readonly int[] Bits = Enumerable.Range(0, 256).Select(value => {
            int count = 0;
            for (int n = value; n != 0; n &= n - 1) ++count;
            return count;
        }).ToArray();
        internal struct Mark {
            public int Time, Frets;
            public bool Hit, Verified;
        }
        static int Distance(ulong value) {
            return Bits[value & 255] + Bits[(value >> 8) & 255] + Bits[(value >> 16) & 255] +
                   Bits[(value >> 24) & 255] + Bits[(value >> 32) & 255] + Bits[value >> 40];
        }
        static ulong Glyph(byte[] mask, int left, int[] columns) {
            Array.Clear(columns, 0, columns.Length);
            int count = 0, x1 = 21, x2 = 0, y1 = ScoreHeight, y2 = 0;
            for (int y = 3; y < 27; ++y) {
                int filled = 0;
                for (int x = 0; x < 21; ++x) {
                    int pixel = mask[y * ScoreWidth + left + x];
                    columns[x] += pixel; filled += pixel;
                }
                if (filled >= 2) { y1 = Math.Min(y1, y); y2 = y + 1; }
                count += filled;
            }
            if (count < 40) return 0;
            for (int x = 0; x < 21; ++x) {
                if (columns[x] >= 3) { x1 = Math.Min(x1, x); x2 = x + 1; }
            }
            if (x2 <= x1 || y2 <= y1) return 0;
            ulong value = 0;
            for (int row = 0; row < 7; ++row) {
                int top = y1 + (y2 - y1) * row / 7, bottom = y1 + (y2 - y1) * (row + 1) / 7;
                for (int col = 0; col < 6; ++col) {
                    int from = x1 + (x2 - x1) * col / 6;
                    int to = Math.Max(from + 1, x1 + (x2 - x1) * (col + 1) / 6);
                    int filled = 0;
                    for (int y = top; y < bottom; ++y)
                        for (int x = from; x < to; ++x) filled += mask[y * ScoreWidth + left + x];
                    value = (value << 1) | (filled * 3 >= Math.Max(1, (bottom - top) * (to - from)) ? 1UL : 0UL);
                }
            }
            return value;
        }
        static int Digit(ulong glyph) {
            int digit = -1, best = 43, runner = 43;
            for (int n = 0; n < Digits.Length; ++n) {
                int distance = 43;
                foreach (ulong sample in Digits[n]) distance = Math.Min(distance, Distance(glyph ^ sample));
                if (distance < best) { runner = best; best = distance; digit = n; }
                else runner = Math.Min(runner, distance);
            }
            return best > 10 || runner == best ? -1 : digit;
        }
        static int Score(byte[] pixels, byte[] mask, int[] columns, out int suffix) {
            for (int y = 0; y < ScoreHeight; ++y)
                for (int x = 0; x < ScoreWidth; ++x) {
                    int p = (y * ScanWidth + x) * 3;
                    int r = pixels[p], g = pixels[p + 1], b = pixels[p + 2];
                    mask[y * ScoreWidth + x] = (byte)(g >= 94 && r >= 65 && r * 100 <= g * 114 && b * 100 <= g * 72 ? 1 : 0);
                }
            int score = 0, tens = 0;
            bool seen = false, wholeKnown = true, tensKnown = true;
            for (int i = 0; i < Slots.Length; ++i) {
                ulong glyph = Glyph(mask, Slots[i], columns);
                int digit = glyph != 0 ? Digit(glyph) : seen ? -1 : 0;
                seen |= glyph != 0;
                if (digit < 0) wholeKnown = false;
                score = score * 10 + Math.Max(0, digit);
                // The thousands, hundreds and tens still show note-sized
                // score jumps when an earlier digit or the units are unreadable.
                if (i >= 2 && i <= 4) {
                    if (digit < 0) tensKnown = false;
                    tens = tens * 10 + Math.Max(0, digit);
                }
                if (i == 5 && glyph == 0) tensKnown = false;
            }
            suffix = tensKnown ? tens * 10 : -1;
            return seen && wholeKnown ? score : -1;
        }
        static int White(byte[] pixels, int x, int y) {
            int p = ((ScoreHeight + y) * ScanWidth + x) * 3;
            return Math.Min(pixels[p], Math.Min(pixels[p + 1], pixels[p + 2]));
        }
        static byte HitFlashes(byte[] pixels) {
            byte seen = 0;
            for (int lane = 0; lane < 5; ++lane) {
                int center = 26 + lane * 51;
                // GH3's hit flare has a bright point on the raised fret.
                // The note cap is wider, so compare the center with both sides.
                for (int y = 9; y < 19; ++y) {
                    int sides = 0;
                    for (int dx = 6; dx <= 9; ++dx)
                        sides += White(pixels, center - dx, y) + White(pixels, center + dx, y);
                    int threshold = Math.Max(156, (sides + 7) / 8 + 60);
                    int core = 0;
                    for (int dx = -2; dx <= 2; ++dx)
                        if (White(pixels, center + dx, y) >= threshold) ++core;
                    if (core < 3) continue;
                    seen |= (byte)(1 << lane);
                    break;
                }
            }
            return seen;
        }
        static int[] ReadScores(string ffmpeg, string movie, int height, out int[] suffixes, out byte[] flashes) {
            // Crop the gameplay frame before normalization. Existing replays
            // can have a separate strip appended below the game.
            string filter = "[0:v]crop=iw:" + height + ":0:0,scale=1280:720,split[s][f];" +
                "[s]crop=146:28:224:478,pad=256:28:0:0[score];[f]crop=512:56:384:596,scale=256:28[flash];" +
                "[score][flash]vstack";
            var info = new ProcessStartInfo(ffmpeg, "-hide_banner -loglevel error -nostdin -threads 2 -i \"" + movie +
                "\" -an -filter_complex_threads 2 -filter_complex \"" + filter +
                "\" -fps_mode passthrough -pix_fmt rgb24 -threads 1 -f rawvideo pipe:1") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var gen = Process.Start(info)) {
                BackgroundPriority.Lower(gen);
                var error = gen.StandardError.ReadToEndAsync();
                var buffer = new byte[ScanWidth * (ScoreHeight + FlashHeight) * 3];
                var mask = new byte[ScoreWidth * ScoreHeight];
                var columns = new int[21];
                var scores = new List<int>();
                var lowerDigits = new List<int>();
                var hitFlashes = new List<byte>();
                Stream stream = gen.StandardOutput.BaseStream;
                while (true) {
                    int offset = 0;
                    while (offset < buffer.Length) {
                        int available = stream.Read(buffer, offset, buffer.Length - offset);
                        if (available == 0) break;
                        offset += available;
                    }
                    if (offset != buffer.Length) break;
                    int suffix;
                    scores.Add(Score(buffer, mask, columns, out suffix));
                    lowerDigits.Add(suffix);
                    hitFlashes.Add(HitFlashes(buffer));
                }
                gen.WaitForExit();
                if (gen.ExitCode != 0) throw new IOException("Reading GH3 score: " + error.Result.Trim());
                suffixes = lowerDigits.ToArray();
                flashes = hitFlashes.ToArray();
                return scores.ToArray();
            }
        }
        static int FrameMs(int frame) { return frame * 1000 / FrameRate; }
        static List<int> ScoreChanges(int[] scores, bool suffix) {
            var changes = new List<int>();
            for (int i = 1; i + 1 < scores.Length; ++i) {
                int score = scores[i];
                if (score < 0 || score != scores[i + 1] || score == scores[i - 1]) continue;
                for (int j = i - 1; j >= Math.Max(0, i - 5); --j) {
                    if (scores[j] < 0) continue;
                    int step = score - scores[j];
                    if (suffix && step < 0 && scores[j] >= 8000) step += 10000;
                    if (step >= HitPoints && step <= 2600 && (!suffix || step % 50 <= 10 || step % 50 >= 40))
                        changes.Add(FrameMs(i));
                    break;
                }
            }
            return changes;
        }
        internal static List<Mark> Match(int[] scores, Note[] strums, int[] suffixes = null, byte[] flashes = null) {
            var changes = ScoreChanges(scores, false);
            if (suffixes != null) {
                foreach (int time in ScoreChanges(suffixes, true)) {
                    if (!changes.Any(change => Math.Abs(change - time) <= 18)) changes.Add(time);
                }
            }
            var lags = new int[18];
            foreach (var strum in strums.Where(s => s.Frets != 0))
                foreach (int videoHit in changes) {
                    int delay = videoHit - strum.Time;
                    if (delay >= 0 && delay < 180) ++lags[delay / 10];
                }
            int peak = 0, lag = 0;
            for (int i = 0; i + 2 < lags.Length; ++i) {
                int support = lags[i] + lags[i + 1] + lags[i + 2];
                if (support > peak) { peak = support; lag = (i + 1) * 10 + 5; }
            }
            var marks = new List<Mark>();
            if (peak < 4) lag = DefaultVideoLag;
            var candidates = new List<Tuple<int,int,int>>();
            for (int s = 0; s < strums.Length; ++s) {
                if (strums[s].Frets == 0) continue;
                for (int c = 0; c < changes.Count; ++c) {
                    int error = Math.Abs(changes[c] - strums[s].Time - lag);
                    if (error <= HitTolerance) candidates.Add(Tuple.Create(error, s, c));
                }
            }
            var matched = new Dictionary<int,int>();
            var used = new HashSet<int>();
            foreach (var item in candidates.OrderBy(c => c.Item1)) {
                if (matched.ContainsKey(item.Item2) || !used.Add(item.Item3)) continue;
                matched.Add(item.Item2, changes[item.Item3]);
            }
            for (int i = 0; i < strums.Length; ++i) {
                int when;
                bool hit = matched.TryGetValue(i, out when);
                if (!hit) when = strums[i].Time + lag;
                int frame = (int)Math.Round(when * FrameRate / 1000.0);
                bool verified = hit || SteadyScore(scores, frame);
                if (!verified && flashes != null) {
                    int onset = NewFlash(flashes, strums[i].Frets, frame);
                    if (onset >= 0) {
                        hit = verified = true;
                        when = FrameMs(onset);
                    }
                }
                marks.Add(new Mark { Time = when, Frets = strums[i].Frets, Hit = hit, Verified = verified });
            }
            return marks.OrderBy(m => m.Time).ToList();
        }
        static bool SteadyScore(int[] scores, int frame) {
            if (frame < 4 || frame + 4 >= scores.Length) return false;
            int before = scores[frame - 3], after = scores[frame + 3];
            return before >= 0 && after >= before && after - before < HitPoints &&
                scores[frame - 4] == before && scores[frame + 4] == after;
        }
        static int NewFlash(byte[] flashes, int frets, int expected) {
            if (frets == 0) return -1;
            int fret = 16;
            while ((frets & fret) == 0) fret >>= 1;
            for (int frame = Math.Max(2, expected - 1); frame <= Math.Min(expected + 4, flashes.Length - 2); ++frame) {
                if (((flashes[frame] & flashes[frame + 1]) & fret) != 0 &&
                    ((flashes[frame - 1] | flashes[frame - 2]) & fret) == 0) return frame;
            }
            return -1;
        }
        internal static List<Mark> Analyze(string ffmpeg, string movie, int width, int height, Note[] strums) {
            if (strums.Length == 0 || Math.Abs(width / (double)height - 16.0 / 9) > .08)
                return Match(new int[0], strums);
            int[] suffixes;
            byte[] flashes;
            var scores = ReadScores(ffmpeg, movie, height, out suffixes, out flashes);
            return Match(scores, strums, suffixes, flashes);
        }
        static string Time(int time) {
            int cs = Math.Max(0, time) / 10;
            return String.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}.{3:00}",
                cs / 360000, (cs / 6000) % 60, (cs / 100) % 60, cs % 100);
        }
        static string Ring() {
            // A solid outline with its inner contour reversed to leave the
            // note visible through the center of the oval.
            return "m 48 0 b 75 0 96 11 96 25 b 96 39 75 50 48 50 b 21 50 0 39 0 25 b 0 11 21 0 48 0 " +
                   "m 48 5 b 24 5 6 14 6 25 b 6 36 24 45 48 45 b 72 45 90 36 90 25 b 90 14 72 5 48 5";
        }
        internal static void Write(string path, List<Mark> marks, int duration) {
            using (var ass = new StreamWriter(path, false, new UTF8Encoding(false))) {
                ass.WriteLine("[Script Info]\nScriptType: v4.00+\nPlayResX: 1280\nPlayResY: 720\nWrapStyle: 2\n");
                ass.WriteLine("[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
                ass.WriteLine("Style: Ring,Segoe UI,14,&H00FFFFFF,&H00FFFFFF,&H00090B0F,&H00090B0F,-1,0,0,0,100,100,0,0,1,3,0,7,0,0,0,1\n");
                ass.WriteLine("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
                if (marks.Count == 0) return;
                for (int lane = 0; lane < 5; ++lane) {
                    int x = 640 + (lane - 2) * 102 - 48;
                    // ASS alpha is inverted. E6 is the nearest byte to 90% transparent.
                    ass.WriteLine("Dialogue: 0,0:00:00.00,{0},Ring,,0,0,0,,{{\\an7\\pos({1},611)\\bord0\\1a&HE6&\\p1}}{2}",
                        Time(duration), x, Ring());
                    var laneMarks = marks.Where(m => (m.Frets & (1 << lane)) != 0 || (m.Frets == 0 && lane == 2)).ToArray();
                    for (int i = 0; i < laneMarks.Length; ++i) {
                        var m = laneMarks[i];
                        int start = Math.Max(0, Math.Min(m.Time, duration - 17));
                        int end = Math.Min(duration, start + GlowDuration);
                        if (Time(end) == Time(start)) continue;
                        // Later strums take visual priority on the same fret.
                        ass.WriteLine("Dialogue: {0},{1},{2},Ring,,0,0,0,,{{\\an7\\pos({3},611)\\1c&H{4}&\\t(0,55,\\1c&H{5}&)\\fad(0,45)\\p1}}{6}",
                            i + 1, Time(start), Time(end), x, m.Hit ? "9AFF83" : "9893FF",
                            m.Hit ? "67F061" : "5C4DFF", Ring());
                    }
                }
            }
        }
    }
}
