using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GH3Singalong {
    internal sealed class Caption : Form {
        static readonly Color KeyColor = Color.FromArgb(1, 0, 1);
        static readonly IntPtr TopmostWindow = new IntPtr(-1);
        const uint WindowAbove = 3;
        const uint KeepPositionAndFocus = 0x0001 | 0x0002 | 0x0010 | 0x0200;
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint relation);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        string line = "";
        public bool HasText { get { return Visible && line.Length != 0; } }
        public Caption() {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; DoubleBuffered = true;
            BackColor = TransparencyKey = KeyColor;
            Text = "GH3 lyrics";
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams {
            get {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x00080000 | 0x20 | 0x80; // No activation, layered, click-through, tool window
                return p;
            }
        }
        internal static void Draw(Graphics g, Rectangle rect, string text) {
            if (text.Length == 0 || rect.Width < 30 || rect.Height < 8) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var font = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            using (var format = new StringFormat(StringFormat.GenericTypographic)) {
                float size = Math.Max(16, Math.Min(56, rect.Height * .65f));
                path.AddString(text, font, (int)FontStyle.Bold, size, PointF.Empty, format);
                RectangleF ink = path.GetBounds();
                if (ink.Width <= 0 || ink.Height <= 0) return;
                float scale = Math.Min(1f, (rect.Width - 18) / ink.Width);
                using (var transform = new Matrix(scale, 0, 0, scale,
                    (rect.Width - ink.Width * scale) / 2 - ink.X * scale,
                    (rect.Height - ink.Height * scale) / 2 - ink.Y * scale))
                    path.Transform(transform);
                using (var outline = new Pen(Color.Black, Math.Max(3f, size * scale * .13f))) {
                    outline.LineJoin = LineJoin.Round;
                    g.DrawPath(outline, path);
                    g.FillPath(Brushes.White, path);
                }
            }
        }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics, ClientRectangle, line); }
        internal static void WarmUp() {
            var bounds = new Rectangle(0, 0, 320, 48);
            using (var bitmap = new Bitmap(bounds.Width, bounds.Height))
            using (var graphics = Graphics.FromImage(bitmap)) Draw(graphics, bounds, "Sing along");
        }
        internal bool IsAbove(IntPtr game) {
            for (IntPtr window = GetWindow(game, WindowAbove); window != IntPtr.Zero; window = GetWindow(window, WindowAbove))
                if (window == Handle) return true;
            return false;
        }
        public void Prepare(Rectangle bounds, IntPtr game) {
            if (Bounds != bounds) Bounds = bounds;
            // Keep the layered window in place between lines and songs.
            if (!Visible) { Show(); Update(); }
            // GH3 can put its fullscreen window above other topmost windows on song start.
            if (game != IntPtr.Zero && !IsAbove(game)) SetWindowPos(Handle, TopmostWindow, 0, 0, 0, 0, KeepPositionAndFocus);
        }
        public void Render(string text) {
            if (line == text) return;
            line = text;
            Invalidate();
        }
    }

    internal sealed class Singalong : ApplicationContext {
        static readonly int[] Keys = { 0x75, 0x76, 0x77, 0x1b, 0x78, 0x79, 0x70 }; // F6, F7, F8, Escape, F9, F10, F1
        sealed class Receiver : NativeWindow {
            readonly Singalong owner;
            public Receiver(Singalong value) {
                owner = value;
                CreateHandle(new CreateParams { Caption = "GH3 Singalong input", ExStyle = 0x80 });
            }
            protected override void WndProc(ref Message m) {
                if (m.Msg == 0x8000 + 74) {
                    int mask = (int)m.WParam.ToInt64();
                    if (mask == 32) owner.Pause();
                    else if (mask > 0 && mask <= 31 && owner.GameWindow() != IntPtr.Zero) {
                        owner.strums++;
                        if (owner.audio.Status < 0) owner.clock.Strum(unchecked((int)m.LParam.ToInt64()), mask);
                    }
                }
                if (m.Msg == 0x8000 + 75 && owner.replay != null && owner.GameWindow() == owner.recordedWindow)
                    owner.replay.AddStrum(m.LParam.ToInt64(), (int)m.WParam.ToInt64());
                base.WndProc(ref m);
            }
        }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr hwnd, string key, IntPtr value);
        readonly string game;
        int lastPid = -1;
        bool correctGame;
        readonly Caption caption = new Caption();
        readonly SongClock clock;
        readonly Receiver receiver;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Catalog catalog;
        readonly GameListener audio;
        readonly MusicTrack jonas;
        readonly NoteLog notes;
        MusicTrack selected;
        Task<TimedLyrics> words;
        readonly Dictionary<string,int> trims = new Dictionary<string,int>();
        int displayMs, audioStarts;
        AudioMatch previousAudio;
        int trim, strums, lastReport;
        int previousKeys;
        bool hadFocus;
        IntPtr captionTarget;
        int nextLayout;
        ReplayCapture replay;
        IntPtr recordedWindow;
        readonly ToolStripMenuItem replayStatus = new ToolStripMenuItem("F10 to record a replay in GH3") { Enabled = false };
        void SelectTrack(MusicTrack track) {
            if (selected == track) return;
            if (selected != null) trims[selected.Id] = trim;
            selected = track;
            menu.Items[0].Text = track == null ? "Listening for GH3 music" : track.Title + " · " + track.Artist;
            caption.Render(""); trim = 0; words = null;
            if (track == null) return;
            trims.TryGetValue(track.Id, out trim);
            words = Task.Run(() => {
                try { string text = LyricStore.Load(game, track); return text == null ? null : new TimedLyrics(text); }
                catch (IOException) { return null; }
                catch (System.Net.WebException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            });
        }
        internal Singalong(string exe, List<Chart> charts) {
            game = Path.GetFullPath(exe); clock = new SongClock(charts);
            catalog = new Catalog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GH3Songs.index"));
            jonas = catalog.Tracks.First(t => t.Id == "mynameisjonas");
            notes = new NoteLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GH3 Notes.csv"));
            audio = new GameListener(catalog);
            receiver = new Receiver(this);
            menu.Items.Add("Listening for GH3 music").Enabled = false;
            menu.Items.Add("F8 at the first note for manual Jonas sync").Enabled = false;
            menu.Items.Add("F6 earlier / F7 later by 0.25 seconds").Enabled = false;
            menu.Items.Add(replayStatus);
            menu.Items.Add("Exit lyrics", null, (s, e) => ExitThread());
            tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Guitar Hero III sing-along lyrics", ContextMenuStrip = menu, Visible = true };
            timer.Interval = 40; timer.Tick += Tick; timer.Start();
        }
        IntPtr GameWindow() {
            IntPtr hwnd = GetForegroundWindow();
            int pid; GetWindowThreadProcessId(hwnd, out pid);
            if (pid != lastPid) {
                lastPid = pid; correctGame = false;
                try { using (var proc = Process.GetProcessById(pid)) correctGame = string.Equals(proc.MainModule.FileName, game, StringComparison.OrdinalIgnoreCase); }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
            }
            return correctGame ? hwnd : IntPtr.Zero;
        }
        void Reset() { audio.Reset(); previousAudio = null; clock.Reset(); caption.Render(""); }
        void Pause() { audio.Reset(); previousAudio = null; clock.Pause(Environment.TickCount); caption.Render(""); }
        void PrepareCaption(IntPtr hwnd, int now) {
            if (captionTarget == hwnd && unchecked(now - nextLayout) < 0) return;
            captionTarget = hwnd;
            nextLayout = unchecked(now + 200);
            RECT rect;
            var origin = new Point();
            if (!GetClientRect(hwnd, out rect) || !ClientToScreen(hwnd, ref origin) || rect.Bottom < 100) {
                caption.Hide();
                return;
            }
            int width = rect.Right * 84 / 100, height = Math.Max(30, rect.Bottom * 7 / 100);
            caption.Prepare(new Rectangle(origin.X + (rect.Right - width) / 2,
                origin.Y + rect.Bottom - height - Math.Max(3, rect.Bottom / 120), width, height), hwnd);
        }
        void RecordNote(int now, AudioMatch match) {
            string song = null;
            int? songMs = null;
            if (match != null) { song = match.Track.Id; songMs = match.Position(now) - match.Track.LeadIn; }
            else if (clock.Running) { song = jonas.Id; songMs = clock.AudioTime(now); }
            var capture = replay != null && replay.Recording ? replay : null;
            notes.Add(DateTimeOffset.Now, song, songMs, capture == null ? null : capture.Filename,
                capture == null ? null : capture.PositionAt(ReplayCapture.Now()));
        }
        void ToggleReplay(IntPtr window) {
            if (replay != null) {
                replay.Stop();
                return;
            }
            try {
                recordedWindow = window;
                replay = new ReplayCapture(window, lastPid, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Replays"));
                replayStatus.Text = "Recording replay · F10 to save";
                tray.ShowBalloonTip(2000, "GH3 replay", "Recording GH3 and guitar strums. Press F10 to stop.", ToolTipIcon.Info);
            } catch (Exception e) { tray.ShowBalloonTip(6000, "GH3 replay failed", e.Message, ToolTipIcon.Error); }
        }
        void UpdateReplay(IntPtr window) {
            if (replay == null) return;
            if (window != recordedWindow) replay.Stop();
            if (replay.Completion.IsCompleted) {
                try { tray.ShowBalloonTip(5000, "GH3 replay saved", replay.Completion.GetAwaiter().GetResult(), ToolTipIcon.Info); }
                catch (Exception e) { tray.ShowBalloonTip(6500, "GH3 replay failed", e.Message, ToolTipIcon.Error); }
                replay = null;
                recordedWindow = IntPtr.Zero;
                replayStatus.Text = "F10 to record a replay in GH3";
            } else if (!replay.Recording) replayStatus.Text = "Saving replay…";
        }
        void Tick(object sender, EventArgs e) {
            var hwnd = GameWindow();
            int now = Environment.TickCount;
            UpdateReplay(hwnd);
            audio.Tick(hwnd == IntPtr.Zero ? 0 : lastPid, now);
            if (unchecked(now - lastReport) >= 500 || lastReport == 0) {
                lastReport = now;
                SetProp(receiver.Handle, "GH3.Strums", new IntPtr(strums));
                SetProp(receiver.Handle, "GH3.LyricStarts", new IntPtr(clock.Starts + audioStarts));
                SetProp(receiver.Handle, "GH3.LyricMs", new IntPtr(displayMs));
                SetProp(receiver.Handle, "GH3.AudioTrack", new IntPtr(previousAudio == null ? 0 : catalog.Tracks.IndexOf(previousAudio.Track) + 1));
                SetProp(receiver.Handle, "GH3.AudioStatus", new IntPtr(audio.Status));
                SetProp(receiver.Handle, "GH3.AudioWindows", new IntPtr(audio.WindowsRead));
                SetProp(receiver.Handle, "GH3.LineVisible", new IntPtr(caption.HasText ? 1 : 0));
                SetProp(receiver.Handle, "GH3.ReplayState", new IntPtr(replay == null ? 0 : replay.Recording ? 1 : 2));
                SetProp(receiver.Handle, "GH3.NotesSaved", new IntPtr(notes.Saved));
                string error = notes.TakeError();
                if (error != null) tray.ShowBalloonTip(4000, "Could not save GH3 note", error, ToolTipIcon.Error);
            }
            if (hwnd == IntPtr.Zero) {
                if (hadFocus) { Pause(); caption.Hide(); }
                captionTarget = IntPtr.Zero;
                hadFocus = false; displayMs = 0;
                return;
            }
            PrepareCaption(hwnd, now);
            int keys = 0;
            for (int i = 0; i < Keys.Length; i++) if (GetAsyncKeyState(Keys[i]) < 0) keys |= 1 << i;
            int down = hadFocus ? keys & ~previousKeys : 0;
            previousKeys = keys; hadFocus = true;
            if ((down & 32) != 0) ToggleReplay(hwnd);
            if ((down & 8) != 0) Pause();
            if ((down & 16) != 0) Reset();
            if ((down & 4) != 0) clock.StartAtFirstNote(now);
            if ((down & 1) != 0) trim += 250;
            if ((down & 2) != 0) trim -= 250;
            AudioMatch match = audio.Current;
            if ((down & 64) != 0) RecordNote(now, match);
            int t;
            if (match != null) {
                if (previousAudio == null || previousAudio.Track != match.Track ||
                    Math.Abs(previousAudio.Position(now) - match.Position(now)) > 1300) audioStarts++;
                previousAudio = match;
                if (clock.Running) clock.Reset();
                SelectTrack(match.Track);
                t = match.Position(now) - match.Track.LeadIn;
            } else {
                previousAudio = null;
                if (!clock.Running || clock.AudioTime(now) > 209000) {
                    if (clock.Running) clock.Reset();
                    displayMs = 0; caption.Render(""); return;
                }
                SelectTrack(jonas); t = clock.AudioTime(now);
            }
            displayMs = t + 1;
            TimedLyrics available = words != null && words.Status == TaskStatus.RanToCompletion ? words.Result : null;
            string text = available == null ? "" : available.At(t + trim);
            caption.Render(text);
        }
        protected override void ExitThreadCore() {
            timer.Stop();
            notes.Flush();
            if (replay != null) {
                replay.Stop();
                try { replay.Completion.GetAwaiter().GetResult(); }
                catch (IOException) { }
                catch (ExternalException) { }
            }
            audio.Dispose(); timer.Dispose(); receiver.DestroyHandle(); tray.Dispose(); menu.Dispose(); caption.Dispose();
            base.ExitThreadCore();
        }
    }

    internal static class LyricsProgram {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [STAThread] static int Main(string[] args) {
            try {
                string exe;
                if (args.Length == 1) exe = args[0];
                else {
                    using (var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32))
                    using (var install = machine.OpenSubKey(@"SOFTWARE\Aspyr\Guitar Hero III")) {
                        string path = install == null ? null : install.GetValue("Path") as string;
                        if (string.IsNullOrEmpty(path)) throw new FileNotFoundException("Start the Riffmaster mapper to locate your GH3 installation.");
                        exe = Path.Combine(path, "GH3.exe");
                    }
                }
                string file = Path.Combine(Path.GetDirectoryName(exe), "DATA", "SONGS", "mynameisjonas_song.pak.xen");
                var charts = Chart.Load(file, "mynameisjonas");
                bool created;
                using (var single = new Mutex(true, @"Local\GH3.Riffmaster.Singalong", out created)) {
                    if (!created) return 0;
                    using (var self = Process.GetCurrentProcess()) BackgroundPriority.Lower(self);
                    SetProcessDPIAware();
                    Application.EnableVisualStyles();
                    Caption.WarmUp();
                    using (var app = new Singalong(exe, charts)) Application.Run(app);
                }
                return 0;
            } catch (Exception e) {
                MessageBox.Show(e.Message, "GH3 lyrics");
                return 1;
            }
        }
    }
}
