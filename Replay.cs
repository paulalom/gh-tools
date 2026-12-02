using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GH3Singalong {
    internal sealed class ReplayCapture {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate bool ReceiveFrame(IntPtr pixels, int width, int height, int stride, long time);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate bool ReceiveSound(IntPtr samples, int frames, long time, int gap);
        [DllImport("GH3Replay.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int RecordWindow(IntPtr window, IntPtr stop, ReceiveFrame receive);
        [DllImport("GH3Audio.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int ListenToGameStereo(int pid, IntPtr stop, ReceiveSound receive);

        internal const int Fps = 60, SampleRate = 44100;
        internal const long Second = 10000000;
        readonly string output, work, ffmpeg;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly object gate = new object();
        readonly List<KeyValuePair<long,int>> strums = new List<KeyValuePair<long,int>>();
        readonly long started = (long)(Stopwatch.GetTimestamp() * (double)Second / Stopwatch.Frequency);
        bool accepting = true, disposed;
        byte[] previous, current, samples, silence = new byte[16384];
        int width, height, rendered;
        long videoStart, soundStart;
        bool soundAvailable;
        Process encoder;
        Task<string> encoderErrors;
        Exception frameError;
        internal readonly Task<string> Completion;
        internal bool Recording { get { lock (gate) return accepting; } }

        internal ReplayCapture(IntPtr window, int pid, string folder) {
            output = Path.GetFullPath(folder);
            ffmpeg = MusicMatcher.FindFFmpeg();
            if (ffmpeg == null) throw new IOException("FFmpeg is required for replay recording.");
            work = Path.Combine(Path.GetTempPath(), "GH3-Replay-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(work);
            Completion = Task.Run(() => Record(window, pid));
        }

        internal void AddStrum(long time, int packed) {
            lock (gate) {
                if (accepting && time >= started && packed >= 32 && packed < 96)
                    strums.Add(new KeyValuePair<long,int>(time, packed));
            }
        }
        internal void Stop() {
            lock (gate) {
                accepting = false;
                if (!disposed) stop.Set();
            }
        }
        Process Encode(string arguments) {
            return Process.Start(new ProcessStartInfo(ffmpeg, "-hide_banner -nostdin -loglevel error " + arguments) {
                WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true
            });
        }
        static void FinishEncoder(Process process, Task<string> errors) {
            process.StandardInput.Close();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("FFmpeg: " + errors.Result.Trim());
        }
        bool Frame(IntPtr pixels, int w, int h, int stride, long time) {
            try {
                if (!Recording) return false;
                if (previous == null) {
                    width = w; height = h; videoStart = time;
                    previous = new byte[checked(width * height * 4)];
                    current = new byte[previous.Length];
                    encoder = Encode("-f rawvideo -pixel_format bgra -video_size " + w + "x" + h +
                        " -framerate 60 -i pipe:0 -c:v libx264 -preset ultrafast -crf 19 -pix_fmt yuv420p video.mp4");
                    encoderErrors = encoder.StandardError.ReadToEndAsync();
                }
                int frame = (int)Math.Round((time - videoStart) * Fps / (double)Second);
                if (frame < rendered) return true;
                if (frame - rendered > Fps * 3) throw new IOException("The game window stopped delivering frames.");
                var input = encoder.StandardInput.BaseStream;
                while (rendered < frame) {
                    input.Write(previous, 0, previous.Length);
                    ++rendered;
                }
                if (stride == width * 4) Marshal.Copy(pixels, current, 0, current.Length);
                else for (int y = 0; y < height; ++y)
                    Marshal.Copy(IntPtr.Add(pixels, y * stride), current, y * width * 4, width * 4);
                input.Write(current, 0, current.Length);
                var swap = previous; previous = current; current = swap;
                ++rendered;
                return true;
            } catch (Exception e) { frameError = e; return false; }
        }
        void RecordSound(int pid, IntPtr signal) {
            try {
                using (var stream = File.Create(Path.Combine(work, "sound.pcm"))) {
                    long cursor = 0;
                    int result = ListenToGameStereo(pid, signal, (data, frames, time, gap) => {
                        try {
                            if (!Recording) return false;
                            if (cursor == 0) soundStart = time;
                            long arrival = (long)Math.Round((time - soundStart) * SampleRate / (double)Second);
                            // Ignore packet jitter while keeping real gaps and overlaps aligned.
                            if (gap == 0 && Math.Abs(arrival - cursor) < SampleRate / 50) arrival = cursor;
                            if (arrival - cursor > SampleRate * 3) return false;
                            if (arrival > cursor) WriteSilence(stream, (arrival - cursor) * 4);
                            int skip = (int)Math.Min(frames, Math.Max(0, cursor - arrival));
                            int bytes = (frames - skip) * 4;
                            if (bytes == 0) return true;
                            if (data == IntPtr.Zero) WriteSilence(stream, bytes);
                            else {
                                if (samples == null || samples.Length < bytes) samples = new byte[bytes];
                                Marshal.Copy(IntPtr.Add(data, skip * 4), samples, 0, bytes);
                                stream.Write(samples, 0, bytes);
                            }
                            cursor = Math.Max(cursor, arrival + frames);
                            return true;
                        } catch (IOException) { return false; }
                    });
                    soundAvailable = result >= 0 && stream.Length > 0;
                }
            } catch (IOException) { }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        void WriteSilence(Stream stream, long bytes) {
            while (bytes > 0) {
                int count = (int)Math.Min(bytes, silence.Length);
                stream.Write(silence, 0, count);
                bytes -= count;
            }
        }
        string Record(IntPtr window, int pid) {
            string destination = Path.Combine(output, "GH3 Replay " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)
                + "-" + Path.GetFileName(work).Substring("GH3-Replay-".Length, 4) + ".mp4");
            try {
                IntPtr signal = stop.SafeWaitHandle.DangerousGetHandle();
                var audio = Task.Run(() => RecordSound(pid, signal));
                int result;
                try { result = RecordWindow(window, signal, Frame); }
                finally { Stop(); audio.GetAwaiter().GetResult(); }
                if (encoder != null) FinishEncoder(encoder, encoderErrors);
                if (rendered == 0) {
                    if (frameError != null) throw frameError;
                    if (result < 0) Marshal.ThrowExceptionForHR(result);
                    throw new IOException("No frames were captured from the GH3 window.");
                }
                var captureEnd = videoStart + rendered * Second / Fps;
                var events = strums.Where(s => s.Key >= videoStart && s.Key < captureEnd).OrderBy(s => s.Key).ToArray();
                var overlay = new ReplayTimeline(width, height, rendered / (double)Fps);
                overlay.Write(work, videoStart, events);
                File.Copy(Path.Combine(work, "strums.csv"), Path.ChangeExtension(destination, ".csv"));
                var soundInput = soundAvailable ? " -f s16le -ac 2 -ar 44100 -i sound.pcm -map 0:v:0 -map 1:a:0" : "";
                string soundFilter = "";
                if (soundAvailable) {
                    double offset = (soundStart - videoStart) / (double)Second;
                    soundFilter = offset < 0 ? " -af atrim=start=" + (-offset).ToString("F6", CultureInfo.InvariantCulture)
                        + ",asetpts=PTS-STARTPTS,apad -c:a aac -b:a 192k -shortest"
                        : " -af adelay=" + Math.Round(offset * SampleRate).ToString(CultureInfo.InvariantCulture)
                        + "S:all=1,apad -c:a aac -b:a 192k -shortest";
                }
                using (var final = Encode("-i video.mp4" + soundInput + " -vf pad=iw:ih+" + overlay.Band
                    + ":0:0:color=0x10141A,ass=overlay.ass" + soundFilter
                    + " -c:v libx264 -preset veryfast -crf 19 -pix_fmt yuv420p -movflags +faststart annotated.mp4")) {
                    FinishEncoder(final, final.StandardError.ReadToEndAsync());
                }
                File.Move(Path.Combine(work, "annotated.mp4"), destination);
                return destination + (soundAvailable ? "" : "\nGame audio unavailable.");
            } catch (Exception e) {
                // Keep any recording on disk when an encode or export is interrupted.
                if (rendered > 0) throw new IOException(e.Message + "\nRecording files: " + work, e);
                throw;
            } finally {
                if (encoder != null) {
                    if (!encoder.HasExited) {
                        try { encoder.StandardInput.Close(); }
                        catch (IOException) { }
                        encoder.WaitForExit();
                    }
                    encoder.Dispose();
                }
                lock (gate) { stop.Dispose(); disposed = true; }
                if (File.Exists(destination) || rendered == 0) {
                    foreach (string file in new[] { "video.mp4", "sound.pcm", "overlay.ass", "strums.csv", "annotated.mp4" })
                        File.Delete(Path.Combine(work, file));
                    Directory.Delete(work);
                }
            }
        }
    }

    internal sealed class ReplayTimeline {
        static readonly string[] FretColors = { "69D262", "FF625A", "F8D94C", "56B0FF", "FFA753" };
        const double HalfSpan = 0.6;
        readonly int width, height, left, right, now, row;
        readonly double duration;
        internal readonly int Band;

        internal ReplayTimeline(int width, int height, double duration) {
            this.width = width; this.height = height; this.duration = duration;
            Band = Math.Max(108, height / 6) & ~1;
            left = width / 8; right = width - left; now = width / 2;
            row = Math.Max(6, Band / 9);
        }
        static string Time(double time) {
            long cs = (long)Math.Round(time * 100);
            return String.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}.{3:00}",
                cs / 360000, (cs / 6000) % 60, (cs / 100) % 60, cs % 100);
        }
        static string Color(string rgb) { return rgb.Substring(4, 2) + rgb.Substring(2, 2) + rgb.Substring(0, 2); }
        static string Position(int x, int y) { return @"\pos(" + x + "," + y + ")"; }
        static string Move(int x, int y, int end) { return @"\move(" + x + "," + y + "," + end + "," + y + ")"; }
        static void Event(StreamWriter ass, int layer, double start, double end, string text) {
            if (Time(start) != Time(end))
                ass.WriteLine("Dialogue: {0},{1},{2},Main,,0,0,0,,{3}", layer, Time(start), Time(end), text);
        }
        void Line(StreamWriter ass, int x, int y, int w, int h, string rgb) {
            Event(ass, 0, 0, duration, "{\\an7" + Position(x, y) + "\\bord0\\1c&H" + Color(rgb)
                + "&\\p1}m 0 0 l " + w + " 0 " + w + " " + h + " 0 " + h);
        }
        int X(double secondsFromStrum) { return now - (int)Math.Round((right - left) / (2 * HalfSpan) * secondsFromStrum); }
        internal void Write(string folder, long zero, KeyValuePair<long,int>[] events) {
            using (var ass = new StreamWriter(Path.Combine(folder, "overlay.ass"), false, new UTF8Encoding(false)))
            using (var csv = new StreamWriter(Path.Combine(folder, "strums.csv"), false, new UTF8Encoding(false))) {
                ass.WriteLine("[Script Info]\nScriptType: v4.00+\nPlayResX: " + width + "\nPlayResY: " + (height + Band) + "\nWrapStyle: 2\n");
                ass.WriteLine("[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
                ass.WriteLine("Style: Main,Segoe UI," + Math.Max(14, row + 2) + ",&H00FFFFFF,&H00FFFFFF,&H0010141A,&H0010141A,-1,0,0,0,100,100,0,0,1,0,0,5,0,0,0,1\n");
                ass.WriteLine("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
                Event(ass, 2, 0, duration, "{" + Position(now, height + row) + "}STRUM NOW");
                Event(ass, 1, 0, duration, "{" + Position(left, height + row) + "}-0.6 s");
                Event(ass, 1, 0, duration, "{" + Position(right, height + row) + "}+0.6 s");
                for (int f = 0; f < 5; ++f) {
                    int y = height + (f + 2) * row + row / 2;
                    Line(ass, left, y, right - left, 1, "39404C");
                    Event(ass, 1, 0, duration, "{" + Position(left - row, y) + "\\1c&H" + Color(FretColors[f]) + "&}" + "GRYBO"[f]);
                }
                Line(ass, now, height + 2 * row, 2, Band - 3 * row, "B8C3D3");
                csv.WriteLine("video_ms,direction,frets");
                foreach (var strum in events) {
                    double at = (strum.Key - zero) / (double)ReplayCapture.Second;
                    int mask = strum.Value & 31;
                    bool up = (strum.Value & 32) != 0;
                    string frets = new string("GRYBO".Where((c, i) => (mask & (1 << i)) != 0).ToArray());
                    csv.WriteLine("{0},{1},{2}", (int)Math.Round(at * 1000), up ? "up" : "down", frets.Length == 0 ? "open" : frets);
                    double start = Math.Max(0, at - HalfSpan), end = Math.Min(duration, at + HalfSpan);
                    int x1 = X(start - at), x2 = X(end - at);
                    for (int f = 0; f < 5; ++f) {
                        if ((mask & (1 << f)) == 0) continue;
                        int y = height + (f + 2) * row + row / 2;
                        Event(ass, 2, start, end, "{" + Move(x1, y, x2) + "\\1c&H" + Color(FretColors[f]) + "&}●");
                    }
                    Event(ass, 2, start, end, "{" + Move(x1, height + 8 * row, x2) + "}" + (up ? "↑" : "↓"));
                }
            }
        }
    }
}
