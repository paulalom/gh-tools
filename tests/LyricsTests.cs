using System;
using System.Drawing;
using System.IO;
using System.Linq;

namespace GH3Singalong {
    internal static class LyricsTests {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        [STAThread]
        public static int Main(string[] args) {
            if (args.Length > 0 && args[0] == "--caption-window") {
                using (var caption = new Caption())
                using (var game = new Caption()) {
                    var bounds = new Rectangle(-12000, -12000, 900, 64);
                    caption.Prepare(bounds, IntPtr.Zero);
                    var window = caption.Handle;
                    Check(caption.Visible && !caption.HasText, "The blank caption window is ready before the first line");
                    Check(caption.Bounds == bounds, "The blank caption starts at the game bounds");
                    caption.Render("First line");
                    Check(caption.HasText && caption.Handle == window, "The first line reuses the ready window");
                    caption.Render("");
                    Check(caption.Visible && !caption.HasText && caption.Handle == window, "A lyric gap keeps the caption window ready");
                    game.Prepare(bounds, IntPtr.Zero);
                    Check(!caption.IsAbove(game.Handle), "The simulated fullscreen window took precedence");
                    caption.Prepare(bounds, game.Handle);
                    Check(caption.IsAbove(game.Handle) && caption.Handle == window && !caption.HasText,
                        "The prepared caption recovers its window order before drawing another lyric");
                }
                return 0;
            }
            if (args.Length > 0 && args[0] == "--audio") {
                var c = new Catalog(args[1]);
                if (args.Length == 2) {
                    foreach (var track in c.Tracks) {
                        const int index = 311, n = 38, length = 7300;
                        var query = track.Prints[0].Skip(index).Take(n).ToArray();
                        var found = MusicMatcher.Find(c, query, length, 300000, null);
                        Check(found != null && found.Track == track, "Catalog match: " + track.Id);
                    }
                    Check(MusicMatcher.Find(c, new uint[40], 8000, 120000, null) == null, "Silence recognized");
                    Console.WriteLine("Exact fingerprint lookup passed for " + c.Tracks.Count + " tracks.");
                } else {
                    var pcm = File.ReadAllBytes(args[2]);
                    var found = MusicMatcher.Find(c, MusicMatcher.Print(pcm, pcm.Length), pcm.Length / 2 * 1000 / 11025, 100000, null);
                    if (args[3] == "preview") Check(found == null, "Song preview accepted as gameplay");
                    else {
                        Check(found != null && found.Track.Id == args[3], "Wrong recording");
                        Check(Math.Abs(found.BankMs - int.Parse(args[4])) <= 250, "Wrong playback position: " + found.BankMs);
                    }
                    Console.WriteLine(found == null ? "Preview excluded" : found.Track.Title + " at " + found.BankMs + " ms");
                }
                return 0;
            }
            var scoreFrames = Enumerable.Range(0, 390)
                .Select(frame => new[] { 65, 125, 185, 245 }.Count(hit => hit <= frame) * 50).ToArray();
            var replayInputs = new[] { new Note(1000, 1), new Note(1010, 1), new Note(2000, 3),
                new Note(3000, 4), new Note(4000, 8), new Note(5000, 16), new Note(6000, 2) };
            for (int frame = 355; frame < 377; ++frame) scoreFrames[frame] = -1;
            var replay = ReplayFeedback.Match(scoreFrames, replayInputs);
            Check(replay.Count == replayInputs.Length && replay.Count(m => m.Hit) == 4, "Every strum gets a ring and each score jump matches once");
            Check(replay.Count(m => !m.Hit && m.Verified) == 1 && !replay.Last().Verified,
                "A steady score confirms a miss. An unreadable score still gets a ring.");
            var unreadable = Enumerable.Repeat(-1, 90).ToArray();
            var lowerDigits = Enumerable.Range(0, 90).Select(frame => frame < 65 ? 9950 : 0).ToArray();
            var wrapped = ReplayFeedback.Match(unreadable, new[] { new Note(1000, 1) }, lowerDigits);
            Check(wrapped.Count == 1 && wrapped[0].Hit, "Visible suffix scores a hit even across a carry");
            var flashes = new byte[90];
            flashes[65] = flashes[66] = 2;
            var flashHit = ReplayFeedback.Match(unreadable, new[] { new Note(1000, 3) }, flashes: flashes).Single();
            Check(flashHit.Hit && flashHit.Verified, "New hit flash on the highest fret recovers an unreadable score");
            flashes[62] = flashes[63] = flashes[64] = 2;
            var sustained = ReplayFeedback.Match(unreadable, new[] { new Note(1000, 3) }, flashes: flashes).Single();
            Check(!sustained.Hit && !sustained.Verified, "A flash already on the fret does not score another hit");
            var lrc = new TimedLyrics("[offset:100]\n[00:01.50][00:03.500]First\n[00:05.0]\n[00:06]Last");
            Check(lrc.Count == 4 && lrc.At(1399) == "" && lrc.At(1400) == "First" && lrc.At(5000) == "" &&
                lrc.At(5900) == "Last" && lrc.At(16000) == "", "LRC start/stop, precision, repeat or offset");
            string notePath = Path.Combine(Path.GetTempPath(), "GH3-Notes-" + Guid.NewGuid().ToString("N") + ".csv");
            try {
                var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.FromHours(-5));
                var notes = new NoteLog(notePath);
                notes.Add(now, null, null, null, null);
                notes.Add(now.AddSeconds(1), "slowride", 24001, "Replay, \"test\".mp4", 0);
                notes.Flush();
                Check(notes.Saved == 2 && notes.TakeError() == null, "Both note writes completed in the background");
                var next = new NoteLog(notePath);
                next.Add(now.AddSeconds(2), "slowride", 25001, null, null);
                next.Flush();
                var records = File.ReadAllLines(notePath);
                Check(records.SequenceEqual(new[] { "recorded_at,song_id,song_ms,replay_file,replay_ms",
                    "2026-12-05T10:00:00.0000000-05:00,,,,",
                    "2026-12-05T10:00:01.0000000-05:00,\"slowride\",24001,\"Replay, \"\"test\"\".mp4\",0",
                    "2026-12-05T10:00:02.0000000-05:00,\"slowride\",25001,," }), "Notes append in order with optional playback fields");
            } finally { File.Delete(notePath); }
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
