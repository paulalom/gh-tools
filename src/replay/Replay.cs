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
        readonly string destination, work, ffmpeg;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly object gate = new object();
        readonly List<KeyValuePair<long,int>> strums = new List<KeyValuePair<long,int>>();
        readonly long started = Now();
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
        internal string Filename { get { return Path.GetFileName(destination); } }
        internal static long Now() { return (long)(Stopwatch.GetTimestamp() * (double)Second / Stopwatch.Frequency); }

        internal ReplayCapture(IntPtr window, int pid, string folder) {
            string output = Path.GetFullPath(folder);
            ffmpeg = MusicMatcher.FindFFmpeg();
            if (ffmpeg == null) throw new IOException("FFmpeg is required for replay recording.");
            work = Path.Combine(Path.GetTempPath(), "GH3-Replay-" + Guid.NewGuid().ToString("N"));
            destination = Path.Combine(output, "GH3 Replay " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)
                + "-" + Path.GetFileName(work).Substring("GH3-Replay-".Length, 4) + ".mp4");
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(work);
            Completion = Task.Run(() => Record(window, pid));
        }

        internal int? PositionAt(long time) {
            long start = Interlocked.Read(ref videoStart);
            if (start == 0 || time < start) return null;
            return (int)Math.Round((time - start) / 10000.0);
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
            var process = Process.Start(new ProcessStartInfo(ffmpeg, "-hide_banner -nostdin -loglevel error -filter_threads 2 " + arguments) {
                WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true
            });
            BackgroundPriority.Lower(process);
            return process;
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
                    width = w; height = h; Interlocked.Exchange(ref videoStart, time);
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
                var inputs = new Note[events.Length];
                using (var csv = new StreamWriter(Path.ChangeExtension(destination, ".csv"), false, new UTF8Encoding(false))) {
                    csv.WriteLine("video_ms,direction,frets");
                    for (int i = 0; i < events.Length; ++i) {
                        int at = (int)Math.Round((events[i].Key - videoStart) / 10000.0);
                        int mask = events[i].Value & 31;
                        var frets = new string("GRYBO".Where((c, lane) => (mask & (1 << lane)) != 0).ToArray());
                        csv.WriteLine("{0},{1},{2}", at, (events[i].Value & 32) != 0 ? "up" : "down",
                                      frets.Length == 0 ? "open" : frets);
                        inputs[i] = new Note(at, mask);
                    }
                }
                var marks = ReplayFeedback.Analyze(ffmpeg, Path.Combine(work, "video.mp4"), width, height, inputs);
                ReplayFeedback.Write(Path.Combine(work, "overlay.ass"), marks, rendered * 1000 / Fps);
                var soundInput = soundAvailable ? " -f s16le -ac 2 -ar 44100 -i sound.pcm -map 0:v:0 -map 1:a:0" : "";
                string soundFilter = "";
                if (soundAvailable) {
                    double offset = (soundStart - videoStart) / (double)Second;
                    soundFilter = offset < 0 ? " -af atrim=start=" + (-offset).ToString("F6", CultureInfo.InvariantCulture)
                        + ",asetpts=PTS-STARTPTS,apad -c:a aac -b:a 192k -shortest"
                        : " -af adelay=" + Math.Round(offset * SampleRate).ToString(CultureInfo.InvariantCulture)
                        + "S:all=1,apad -c:a aac -b:a 192k -shortest";
                }
                using (var final = Encode("-i video.mp4" + soundInput + " -vf ass=overlay.ass" + soundFilter
                    + " -c:v libx264 -threads 2 -preset veryfast -crf 19 -pix_fmt yuv420p -movflags +faststart annotated.mp4")) {
                    FinishEncoder(final, final.StandardError.ReadToEndAsync());
                }
                File.Move(Path.Combine(work, "annotated.mp4"), destination);
                int unverified = marks.Count(m => !m.Verified);
                return destination + (soundAvailable ? "" : "\nGame audio unavailable.") +
                    (unverified == 0 ? "" : "\nRed rings include " + unverified + " strum(s) with an unclear result.");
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
                    foreach (string file in new[] { "video.mp4", "sound.pcm", "overlay.ass", "annotated.mp4" })
                        File.Delete(Path.Combine(work, file));
                    Directory.Delete(work);
                }
            }
        }
    }
}
