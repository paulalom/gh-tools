using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GH3Singalong {
    internal sealed class NoteLog {
        const string Header = "recorded_at,song_id,song_ms,replay_file,replay_ms";
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        readonly string path;
        Task pending = Task.FromResult(0);
        int saved;
        string lastError;

        internal NoteLog(string path) { this.path = path; }
        internal int Saved { get { return Volatile.Read(ref saved); } }
        internal string TakeError() { return Interlocked.Exchange(ref lastError, null); }

        static string Quote(string value) {
            return value == null ? "" : "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        internal void Add(DateTimeOffset recordedAt, string song, int? songMs, string replay, int? replayMs) {
            var format = CultureInfo.InvariantCulture;
            string row = String.Join(",", recordedAt.ToString("O", format), Quote(song),
                Convert.ToString(songMs, format), Quote(replay), Convert.ToString(replayMs, format));
            pending = pending.ContinueWith(_ => {
                try {
                    using (var writer = new StreamWriter(path, true, Utf8)) {
                        if (writer.BaseStream.Length == 0) writer.WriteLine(Header);
                        writer.WriteLine(row);
                    }
                    Interlocked.Increment(ref saved);
                } catch (IOException e) { Interlocked.Exchange(ref lastError, e.Message); }
                catch (UnauthorizedAccessException e) { Interlocked.Exchange(ref lastError, e.Message); }
            }, TaskScheduler.Default);
        }
        internal void Flush() { pending.GetAwaiter().GetResult(); }
    }
}
