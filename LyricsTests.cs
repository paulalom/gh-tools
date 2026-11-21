using System;
using System.Drawing;
using System.IO;
using System.Linq;

namespace GH3Singalong {
    internal static class LyricsTests {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        public static int Main(string[] args) {
            var lrc = new TimedLyrics("[offset:100]\n[00:01.50][00:03.500]First\n[00:05.0]\n[00:06]Last");
            Check(lrc.Count == 4 && lrc.At(1399) == "" && lrc.At(1400) == "First" && lrc.At(5000) == "" &&
                lrc.At(5900) == "Last" && lrc.At(16000) == "", "LRC start/stop, precision, repeat or offset");
            using (var bmp = new Bitmap(900, 64))
            using (var graphics = Graphics.FromImage(bmp)) {
                Caption.Draw(graphics, new Rectangle(0, 0, 900, 64), "Sing along");
                int white = 0, black = 0;
                for (int x = 0; x < bmp.Width; x++) for (int y = 0; y < bmp.Height; y++) {
                    var pixel = bmp.GetPixel(x, y);
                    if (pixel.A == 255 && pixel.R == 255) white++;
                    if (pixel.A == 255 && pixel.R == 0) black++;
                }
                Check(white > 50 && black > 50 && bmp.GetPixel(0, 0).A == 0, "Transparent outlined white caption");
            }
            if (args.Length == 0) return 0;
            string dir = args[0];
            var charts = Chart.Load(Path.Combine(dir, "mynameisjonas_song.pak.xen"), "mynameisjonas");
            Check(charts.Count == 4, "Expected all four lead difficulties");
            foreach (var chart in charts) {
                var clock = new SongClock(charts);
                var first = chart.Notes[0].Time;
                var rng = new Random(37);
                int acquired = -1;
                for (int i = 0; i < chart.Notes.Length && chart.Notes[i].Time < 41000; i++) {
                    if (i % 8 == 1) continue;
                    var n = chart.Notes[i]; int now = n.Time + 600000 + rng.Next(-36, 37);
                    clock.Strum(now, n.Frets);
                    if (!clock.Running) continue;
                    if (acquired < 0) acquired = n.Time - first;
                    Check(Math.Abs(clock.AudioTime(now) - (n.Time - first)) < 180, "Wrong section: " + chart.Difficulty);
                }
                Console.WriteLine(chart.Difficulty + " identified " + acquired + " ms into the music");
                Check(acquired >= 0, "Did not recognize " + chart.Difficulty);
                // Missed notes and a long instrumental should preserve the clock.
                int lockedOrigin = clock.Origin;
                for (int i = 0; i < 12; i++) clock.Strum(lockedOrigin + 65000 + 160 * i, 31);
                Check(clock.Running && Math.Abs(clock.Origin - lockedOrigin) < 100, "Misses stopped the lyrics");
                // A game restart may follow a guitar pause, a manual sync, or no observed menu event.
                for (int mode = 0; mode < 3; mode++) {
                    int start = 1200000 + mode * 400000;
                    clock.StartAtFirstNote(start - 70000);
                    if (mode == 0) clock.Pause(start - 8000);
                    if (mode == 2) clock.Reset();
                    foreach (var n in chart.Notes.TakeWhile(v => v.Time < first + 7000)) {
                        int at = start + n.Time - first + rng.Next(-18, 19);
                        clock.Strum(at, n.Frets);
                    }
                    Check(clock.Running && Math.Abs(clock.AudioTime(start + 7000) - 7000) < 150,
                        "Replay did not rewind: " + chart.Difficulty + " mode " + mode);
                }
                clock.Reset(); Check(!clock.Running, "Pause");
                clock.StartAtFirstNote(500000); Check(clock.Manual && clock.AudioTime(502000) == 2000, "Manual sync");
            }
            var others = args.Length > 1 ? Directory.GetFiles(dir, "*_song.pak.xen")
                .Select(p => Path.GetFileName(p).Split('_')[0]).Where(s => s != "mynameisjonas" && !s.StartsWith("tutorial") && !s.StartsWith("synctest"))
                .Distinct().ToArray() : new[] {"slowride", "barracuda", "whenyouwereyoung"};
            int checkedCharts = 0;
            foreach (string other in others) {
                foreach (var chart in Chart.Load(Path.Combine(dir, other + "_song.pak.xen"), other)) {
                    checkedCharts++;
                    var clock = new SongClock(charts);
                    foreach (var n in chart.Notes.TakeWhile(n => n.Time < 40000)) {
                        clock.Strum(600000 + n.Time, n.Frets);
                        Check(!clock.Running, "False song match: " + other + " " + chart.Difficulty);
                    }
                }
            }
            Console.WriteLine("Other difficulty charts checked: " + checkedCharts);
            return 0;
        }
    }
}
