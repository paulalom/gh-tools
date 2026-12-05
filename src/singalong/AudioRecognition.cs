using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace GH3Singalong {
    internal static class BackgroundPriority {
        internal static void Lower(Process process) {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
        }
    }
    internal sealed class AudioMatch {
        public MusicTrack Track; public int BankMs, AtTick;
        public int Position(int now) { return BankMs + unchecked(now - AtTick); }
    }
    internal static class MusicMatcher {
        const double ItemMs = 1365.0 * 1000 / 11025;
        static readonly byte[] Bits = Enumerable.Range(0, 256).Select(x => {
            int n = 0; for (int i = x; i != 0; i &= i - 1) n++; return (byte)n;
        }).ToArray();
        static int Distance(uint a, uint b) {
            uint x = a ^ b;
            return Bits[x & 255] + Bits[(x >> 8) & 255] + Bits[(x >> 16) & 255] + Bits[x >> 24];
        }
        internal static string FindFFmpeg() {
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Select(p => p.Trim().Trim('"')).Where(p => p.Length > 0 && Path.IsPathRooted(p))
                .Select(p => Path.Combine(p, "ffmpeg.exe")).FirstOrDefault(File.Exists);
        }
        internal static uint[] Print(byte[] pcm, int bytes) {
            var exe = FindFFmpeg();
            if (exe == null) throw new IOException("FFmpeg was not found on PATH.");
            var info = new ProcessStartInfo(exe,
                "-nostdin -hide_banner -loglevel error -filter_threads 1 -threads 1" +
                " -f s16le -ar 11025 -ac 1 -i pipe:0 -f chromaprint -fp_format raw pipe:1") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(info))
            using (var dest = new MemoryStream()) {
                BackgroundPriority.Lower(p);
                var output = p.StandardOutput.BaseStream.CopyToAsync(dest);
                var error = p.StandardError.ReadToEndAsync();
                p.StandardInput.BaseStream.Write(pcm, 0, bytes); p.StandardInput.Close();
                if (!p.WaitForExit(6000)) { p.Kill(); throw new IOException("Audio fingerprint timed out."); }
                output.Wait();
                if (p.ExitCode != 0) throw new IOException(error.Result);
                var raw = dest.ToArray(); var words = new uint[raw.Length / 4];
                Buffer.BlockCopy(raw, 0, words, 0, words.Length * 4);
                return words;
            }
        }
        internal static AudioMatch Find(Catalog catalog, uint[] q, int lengthMs, int end, AudioMatch prior) {
            if (q.Length < 18 || q.Distinct().Take(8).Count() < 8) return null;
            double best = 7.2, runner = 32, preview = 32;
            MusicTrack chosen = null; int position = 0;
            foreach (var t in catalog.Tracks) {
                double localBest = 7.3; int localPosition = 0;
                for (int k = 0; k < t.Prints.Length; k++) {
                    uint[] r = t.Prints[k];
                    int mid = q.Length / 2, last = q.Length - 1;
                    for (int i = 0; i <= r.Length - q.Length; i++) {
                        int coarse = Distance(r[i], q[0]) + Distance(r[i + mid], q[mid]) + Distance(r[i + last], q[last]);
                        if (coarse > 30) continue;
                        int sum = 0, cap = (int)(q.Length * 8.3);
                        for (int j = 0; j < q.Length && sum <= cap; j++) sum += Distance(r[i + j], q[j]);
                        if (sum > cap) continue;
                        double score = (double)sum / q.Length;
                        if (k == 2) { preview = Math.Min(preview, score); continue; }
                        int pos = (int)Math.Round(i * ItemMs) + lengthMs;
                        if (prior != null && prior.Track == t && Math.Abs(prior.Position(end) - pos) < 800) score -= .8;
                        if (score < localBest) { localBest = score; localPosition = pos; }
                    }
                }
                if (localBest < best) { runner = best; best = localBest; chosen = t; position = localPosition; }
                else if (chosen != null) runner = Math.Min(runner, localBest);
            }
            bool continuing = prior != null && prior.Track == chosen && Math.Abs(prior.Position(end) - position) < 1000;
            if (chosen == null || runner - best < .6 || (!continuing && preview < best + 1.15)) return null;
            return new AudioMatch { Track = chosen, BankMs = position, AtTick = end };
        }
    }

    internal sealed class GameListener : IDisposable {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void Receive(IntPtr pcm, int count, int tick, int discontinuity);
        [DllImport("GH3Audio.dll", CallingConvention = CallingConvention.StdCall)]
        static extern int ListenToGame(int pid, IntPtr stop, Receive receive);
        readonly object gate = new object();
        readonly short[] ring = new short[11025 * 8];
        readonly byte[] pcm = new byte[11025 * 8 * sizeof(short)];
        readonly Catalog catalog;
        int write, available, endTick, silent, generation, desiredPid, lastAttempt;
        ManualResetEvent cancel;
        Task capture, search;
        int lastSearch;
        AudioMatch current, tentative;
        public int Status { get; private set; }
        public int WindowsRead { get; private set; }
        public GameListener(Catalog value) { catalog = value; }
        public AudioMatch Current { get { lock (gate) { return current; } } }
        void Clear() { available = write = silent = 0; generation++; current = tentative = null; }
        public void Reset() { lock (gate) Clear(); }
        void OnSamples(IntPtr ptr, int count, int tick, int discontinuity) {
            lock (gate) {
                if (desiredPid == 0) return;
                if (discontinuity != 0 || (available > 0 && Math.Abs(unchecked(tick - endTick)) > 350)) Clear();
                int first = Math.Min(count, ring.Length - write);
                Marshal.Copy(ptr, ring, write, first);
                if (count > first) Marshal.Copy(IntPtr.Add(ptr, first * 2), ring, 0, count - first);
                long energy = 0;
                for (int i = 0; i < count; i++) { int n = ring[(write + i) % ring.Length]; energy += n * n; }
                write = (write + count) % ring.Length;
                available = Math.Min(available + count, ring.Length);
                endTick = tick;
                silent = energy < (long)count * 14 * 14 ? silent + count : 0;
                if (silent > 11025 / 2) { Clear(); }
            }
        }
        public void Tick(int pid, int now) {
            lock (gate) {
                if (desiredPid != pid) {
                    desiredPid = pid; if (cancel != null) cancel.Set(); Clear(); lastAttempt = 0;
                }
                if (pid == 0) return;
                if ((capture == null || capture.IsCompleted) && (lastAttempt == 0 || unchecked(now - lastAttempt) > 3000)) {
                    lastAttempt = now;
                    if (cancel != null) cancel.Dispose();
                    var stop = cancel = new ManualResetEvent(false);
                    capture = Task.Run(() => {
                        try { Status = ListenToGame(pid, stop.SafeWaitHandle.DangerousGetHandle(), OnSamples); }
                        catch (DllNotFoundException) { Status = -1; }
                        catch (BadImageFormatException) { Status = -2; }
                    });
                }
                if (current != null && unchecked(now - current.AtTick) > 2800) current = null;
                if (available < 11025 * 6 || unchecked(now - endTick) > 400 ||
                    (search != null && !search.IsCompleted) || (lastSearch != 0 && unchecked(now - lastSearch) < 950)) return;
                lastSearch = now;
                int size = available, start = (write - size + ring.Length) % ring.Length;
                // Only one search is active, so reuse the PCM buffer across windows.
                int partBytes = Math.Min(size, ring.Length - start) * sizeof(short);
                int bytes = size * sizeof(short);
                Buffer.BlockCopy(ring, start * sizeof(short), pcm, 0, partBytes);
                Buffer.BlockCopy(ring, 0, pcm, partBytes, bytes - partBytes);
                int end = endTick, epoch = generation; AudioMatch previous = current ?? tentative;
                search = Task.Run(() => {
                    AudioMatch match = null;
                    try { match = MusicMatcher.Find(catalog, MusicMatcher.Print(pcm, bytes), size * 1000 / 11025, end, previous); }
                    catch (IOException) { Status = -3; }
                    catch (System.ComponentModel.Win32Exception) { Status = -4; }
                    lock (gate) {
                        if (epoch != generation) return;
                        WindowsRead++;
                        if (match == null) { tentative = null; return; }
                        if (previous != null && previous.Track == match.Track && Math.Abs(previous.Position(end) - match.BankMs) < 900)
                            current = match;
                        else current = null;
                        tentative = match;
                    }
                });
            }
        }
        public void Dispose() {
            lock (gate) { desiredPid = 0; Clear(); if (cancel != null) cancel.Set(); }
            if (capture != null && capture.Wait(1500) && cancel != null) cancel.Dispose();
        }
    }
}
