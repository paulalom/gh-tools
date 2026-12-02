using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GH3Singalong {
    internal static class ReplayFeedback {
        const int FrameRate = ReplayCapture.Fps;
        const int ScoreWidth = 146, ScoreHeight = 28;
        const int HitPoints = 45, HitTolerance = 34;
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
            public bool Hit;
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
        static int Score(byte[] pixels, byte[] mask, int[] columns) {
            for (int i = 0, p = 0; i < mask.Length; ++i, p += 3) {
                int r = pixels[p], g = pixels[p + 1], b = pixels[p + 2];
                mask[i] = (byte)(g >= 94 && r >= 65 && r * 100 <= g * 114 && b * 100 <= g * 72 ? 1 : 0);
            }
            int score = -1;
            foreach (int slot in Slots) {
                ulong glyph = Glyph(mask, slot, columns);
                if (glyph == 0) {
                    if (score >= 0) return -1;
                    continue;
                }
                int digit = -1, best = 43, runner = 43;
                for (int n = 0; n < Digits.Length; ++n) {
                    int distance = 43;
                    foreach (ulong sample in Digits[n]) distance = Math.Min(distance, Distance(glyph ^ sample));
                    if (distance < best) { runner = best; best = distance; digit = n; }
                    else runner = Math.Min(runner, distance);
                }
                if (best > 10 || runner == best) return -1;
                score = Math.Max(0, score) * 10 + digit;
            }
            return score;
        }
        static int[] ReadScores(string ffmpeg, string movie, int height) {
            // Crop the gameplay frame before normalization. Existing replays
            // can have a separate strip appended below the game.
            string filter = "crop=iw:" + height + ":0:0,scale=1280:720,crop=146:28:224:478";
            var info = new ProcessStartInfo(ffmpeg, "-hide_banner -loglevel error -nostdin -i \"" + movie +
                "\" -an -vf " + filter + " -fps_mode passthrough -pix_fmt rgb24 -threads 1 -f rawvideo pipe:1") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var gen = Process.Start(info)) {
                var error = gen.StandardError.ReadToEndAsync();
                var buffer = new byte[ScoreWidth * ScoreHeight * 3];
                var mask = new byte[ScoreWidth * ScoreHeight];
                var columns = new int[21];
                var scores = new List<int>();
                Stream stream = gen.StandardOutput.BaseStream;
                while (true) {
                    int offset = 0;
                    while (offset < buffer.Length) {
                        int available = stream.Read(buffer, offset, buffer.Length - offset);
                        if (available == 0) break;
                        offset += available;
                    }
                    if (offset != buffer.Length) break;
                    scores.Add(Score(buffer, mask, columns));
                }
                gen.WaitForExit();
                if (gen.ExitCode != 0) throw new IOException("Reading GH3 score: " + error.Result.Trim());
                return scores.ToArray();
            }
        }
        static int FrameMs(int frame) { return frame * 1000 / FrameRate; }
        internal static List<Mark> Match(int[] scores, Note[] strums) {
            var changes = new List<int>();
            for (int i = 1; i + 1 < scores.Length; ++i) {
                int score = scores[i];
                if (score < 0 || score != scores[i + 1] || score == scores[i - 1]) continue;
                for (int j = i - 1; j >= Math.Max(0, i - 5); --j) {
                    if (scores[j] < 0) continue;
                    int step = score - scores[j];
                    if (step >= HitPoints && step <= 2600) changes.Add(FrameMs(i));
                    break;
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
            if (peak < 4) return marks;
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
                if (!hit) {
                    when = strums[i].Time + lag;
                    int frame = (int)Math.Round(when * FrameRate / 1000.0);
                    // A red ring needs visible, steady score on both sides.
                    // If part of the HUD is unreadable, leave the strum unmarked.
                    if (frame < 4 || frame + 4 >= scores.Length) continue;
                    int before = scores[frame - 3], after = scores[frame + 3];
                    if (before < 0 || after < before || after - before >= HitPoints ||
                        scores[frame - 4] != before || scores[frame + 4] != after) continue;
                }
                marks.Add(new Mark { Time = when, Frets = strums[i].Frets, Hit = hit });
            }
            return marks.OrderBy(m => m.Time).ToList();
        }
        internal static List<Mark> Analyze(string ffmpeg, string movie, int width, int height, Note[] strums) {
            if (strums.Length == 0 || Math.Abs(width / (double)height - 16.0 / 9) > .08)
                return new List<Mark>();
            return Match(ReadScores(ffmpeg, movie, height), strums);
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
                        int end = Math.Min(duration, m.Time + 200);
                        if (i + 1 < laneMarks.Length) end = Math.Min(end, laneMarks[i + 1].Time);
                        if (Time(end) == Time(m.Time)) continue;
                        ass.WriteLine("Dialogue: 1,{0},{1},Ring,,0,0,0,,{{\\an7\\pos({2},611)\\1c&H{3}&\\p1}}{4}",
                            Time(m.Time), Time(end), x, m.Hit ? "67F061" : "5C4DFF", Ring());
                    }
                }
            }
        }
    }
}
