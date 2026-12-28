using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

[assembly: AssemblyTitle("Lumiglide")]
[assembly: AssemblyProduct("Lumiglide")]
[assembly: AssemblyDescription("Free video player with real-time motion smoothing")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace Lumiglide
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            var app = new Application();
            app.DispatcherUnhandledException += (s, e) => { MessageBox.Show(e.Exception.Message, "Lumiglide"); e.Handled = true; };
            app.Run(new Player(args));
        }
    }

    class Player : Window
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        readonly Settings opt = new Settings();
        readonly Mpv mpv = new Mpv();
        readonly VideoHost host = new VideoHost();
        readonly Grid ui;
        readonly Source src = new Source();
        readonly DispatcherTimer tick = new DispatcherTimer(DispatcherPriority.Background), apply = new DispatcherTimer(), mouse = new DispatcherTimer();
        Level level; int rung; bool loaded, ready, seeking, paused, full, compare, detecting; double pos, dur, lastDrops, speed = 1; int bad, grace; double lastPos; DateTime lastPoll, lastSeek; double seekGoal, seekHold; string path = "", learnedKey;
        IList tracks = new object[0];
        Window overlay; POINT lastMouse; DateTime moved; WindowState before; Process gpuProbe; Export export;

        T N<T>(string n) where T : class { return ui.FindName(n) as T; }
        Button Btn(string n, Action a) { var b = N<Button>(n); b.Click += delegate { a(); }; return b; }

        public Player(string[] args)
        {
            Title = "Lumiglide"; Width = 1240; Height = 760; MinWidth = 760; MinHeight = 480; AllowDrop = true; Background = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x16));
            WindowStartupLocation = WindowStartupLocation.CenterScreen; UseLayoutRounding = true;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml")) ui = (Grid)XamlReader.Load(s);
            Content = ui;
            host.Visibility = Visibility.Hidden; N<Grid>("Stage").Children.Add(host);
            Bind();
            SourceInitialized += delegate { int on = 1; DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, 4); };
            Loaded += delegate { StartEngine(); foreach (var a in args) { Open(a); break; } };
            Closing += delegate { opt.Save(); mouse.Stop(); tick.Stop(); if (export != null) export.Cancel(); mpv.Dispose(); };
            Drop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) Open(f[0]); else { var t = e.Data.GetData(DataFormats.UnicodeText) as string; if (t != null) Open(t.Trim()); } };
            PreviewKeyDown += Keys;
            host.Mouse += c =>
            {
                if (c == "focus") { Activate(); Keyboard.ClearFocus(); Focus(); } else if (loaded) Act(c);
            };
            Focusable = true; FocusVisualStyle = null;
        }

        // ---------- settings panel ----------
        void Bind()
        {
            Btn("OpenBtn", Browse); Btn("OpenBtn2", Browse); Btn("LinkBtn", AskLink); Btn("LinkBtn2", AskLink); Btn("PanelBtn", TogglePanel); Btn("ExportBtn", DoExport);
            Btn("PlayBtn", () => Act("pause")); Btn("PrevBtn", () => Act("prev")); Btn("NextBtn", () => Act("next")); Btn("MuteBtn", () => Act("mute"));
            Btn("FullBtn", () => Act("fullscreen")); Btn("ShotBtn", () => Act("shot")); Btn("AudBtn", () => TrackMenu("audio")); Btn("SubBtn", () => TrackMenu("sub")); Btn("SpeedBtn", SpeedMenu);
            Check("Motion", "motion", true, Reapply); Check("Adapt", "adapt", true, null); Check("Anime", "anime", false, Reapply); Check("BlendCut", "blendcut", false, Reapply);
            Check("Glow", "glow", false, Glow); Check("Crop", "crop", false, StartCrop);
            var cmp = N<CheckBox>("Compare"); RoutedEventHandler ch = delegate { compare = cmp.IsChecked == true; Reapply(); }; cmp.Checked += ch; cmp.Unchecked += ch;
            Radio("T", "target", "120", new[] { "60", "120", "display", "x2" }); Radio("Q", "quality", "auto", new[] { "auto", "light", "flow", "high", "ai" });
            Slide("Mask", "mask", 40); Slide("Scene", "scene", 50);
            Combo("MaxH", "maxh", "1080"); Combo("Model", "model", "rife-v4.6_ensembleFalse");
            var g = N<ComboBox>("Gpu"); g.SelectionChanged += delegate { var it = g.SelectedItem as ComboBoxItem; if (it != null && ready) { opt.Put("gpu", it.Tag); Reapply(); } };
            N<Border>("Panel").Visibility = opt.On("panel", true) ? Visibility.Visible : Visibility.Collapsed;
            Microsoft.Win32.SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) Dispatcher.BeginInvoke((Action)delegate { string k = learnedKey; if (loaded && src.Fps > 0) { PickLevel(); if (k != learnedKey) Reapply(); } }); };
            var vol = N<Slider>("Vol"); vol.Value = opt.Int("volume", 100); vol.ValueChanged += delegate { opt.Put("volume", (int)vol.Value); mpv.Set("volume", vol.Value); };
            var seek = N<Slider>("Seek");
            // One press jumps straight to that time; holding the button and moving scrubs through the video.
            // The slider's own click handling marks the event as handled, so the position is worked out here.
            Action<MouseEventArgs> aim = e => { double w = seek.ActualWidth - 13; if (w > 0) seek.Value = Math.Max(0, Math.Min(1, (e.GetPosition(seek).X - 6.5) / w)) * seek.Maximum; };
            seek.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; if (!loaded || dur <= 0) return; seeking = true; lastSeek = DateTime.UtcNow; seek.CaptureMouse(); aim(e); SeekTo(seek.Value, true); };
            seek.PreviewMouseMove += (s, e) => { if (!seeking) return; aim(e); if ((DateTime.UtcNow - lastSeek).TotalMilliseconds > 150) SeekTo(seek.Value, false); };
            seek.PreviewMouseLeftButtonUp += (s, e) => { if (!seeking) return; e.Handled = true; aim(e); if (Math.Abs(seek.Value - seekGoal) > 0.05) SeekTo(seek.Value, true); seeking = false; seek.ReleaseMouseCapture(); };
            seek.LostMouseCapture += delegate { seeking = false; };
            seek.ValueChanged += delegate { if (seeking) N<TextBlock>("PosText").Text = U.Time(seek.Value); };
            apply.Interval = TimeSpan.FromMilliseconds(220); apply.Tick += delegate { apply.Stop(); ApplyChain(); };
            tick.Interval = TimeSpan.FromSeconds(1); tick.Tick += delegate { Poll(); };
            mouse.Interval = TimeSpan.FromMilliseconds(120); mouse.Tick += delegate { MouseWatch(); };
            QualityNote();
        }
        void Check(string n, string key, bool def, Action a) { var c = N<CheckBox>(n); c.IsChecked = opt.On(key, def); RoutedEventHandler h = delegate { opt.Put(key, c.IsChecked == true); if (a != null) a(); }; c.Checked += h; c.Unchecked += h; }
        void Radio(string pre, string key, string def, string[] vals)
        {
            foreach (var v0 in vals) { var v = v0; var r = N<RadioButton>(pre + v); r.IsChecked = opt[key, def] == v;
                r.Checked += delegate { opt.Put(key, v); if (key == "quality") { opt.Forget("learned_" + v + "_"); QualityNote(); if (v == "ai") ProbeGpus(); } PickLevel(); Reapply(); }; }
        }
        void Slide(string n, string key, int def)
        {
            var s = N<Slider>(n); var t = N<TextBlock>(n + "Val"); s.Value = opt.Int(key, def); t.Text = s.Value + "%";
            s.ValueChanged += delegate { t.Text = (int)s.Value + "%"; opt.Put(key, (int)s.Value); Reapply(); };
        }
        void Combo(string n, string key, string def)
        {
            var c = N<ComboBox>(n); foreach (ComboBoxItem i in c.Items) if ((string)i.Tag == opt[key, def]) c.SelectedItem = i;
            c.SelectionChanged += delegate { opt.Put(key, ((ComboBoxItem)c.SelectedItem).Tag); PickLevel(); Reapply(); };
        }
        void QualityNote()
        {
            string q = opt["quality", "auto"];
            N<TextBlock>("QNote").Text = q == "auto" ? "Picks the best quality this PC can keep up with." : q == "light" ? "Lowest load. Fine for slow PCs and laptops on battery." :
                q == "flow" ? "Smooth and balanced. Uses the processor." : q == "high" ? "Finer motion search. Needs a fast processor." : "Neural network on the graphics card. Best detail, very heavy: plug the laptop in.";
            N<StackPanel>("AiBox").Visibility = q == "ai" ? Visibility.Visible : Visibility.Collapsed;
        }
        void ProbeGpus()
        {
            if (gpuProbe != null) return;
            string code = "import vapoursynth as v;c=v.core;c.rife.RIFE(c.std.BlankClip(format=v.RGBS,width=64,height=64),list_gpu=True)";
            var si = Mpv.Info(Path.Combine(Mpv.EngineDir, @"python\python.exe"), new[] { "-c", code });
            si.RedirectStandardError = si.RedirectStandardOutput = true;
            gpuProbe = Process.Start(si); var p = gpuProbe; p.OutputDataReceived += delegate { }; p.BeginOutputReadLine();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string txt = p.StandardError.ReadToEnd();
                var found = new SortedDictionary<int, string>();
                foreach (Match m in Regex.Matches(txt, @"^\[(\d+) (.+?)\]", RegexOptions.Multiline)) found[int.Parse(m.Groups[1].Value)] = m.Groups[2].Value;
                Dispatcher.BeginInvoke((Action)delegate
                {
                    var g = N<ComboBox>("Gpu"); ready = false; g.Items.Clear(); int best = opt.Int("gpu", -1);
                    if (!found.ContainsKey(best)) { best = -1; foreach (var f in found) if (best < 0 || Regex.IsMatch(f.Value, "NVIDIA|GeForce|Radeon RX|Arc", RegexOptions.IgnoreCase)) best = f.Key; }
                    foreach (var f in found) { var it = new ComboBoxItem { Tag = f.Key, Content = f.Value }; g.Items.Add(it); if (f.Key == best) g.SelectedItem = it; }
                    ready = true;
                    if (found.Count == 0) { Toast("AI needs a graphics card with Vulkan support"); N<RadioButton>("Qauto").IsChecked = true; }
                    else { opt.Put("gpu", best); Reapply(); }
                });
            });
        }

        void SeekTo(double t, bool exact)
        {
            // Until the engine lands on the new spot, ignore old positions so the handle does not jump back.
            seekGoal = t; seekHold = 2; lastSeek = DateTime.UtcNow; grace = 3;
            mpv.Cmd("seek", t, exact ? "absolute+exact" : "absolute+keyframes");
        }

        // ---------- engine ----------
        void StartEngine()
        {
            string shots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Lumiglide");
            string later = Path.Combine(opt.Dir, "resume");
            mpv.Message += m => Dispatcher.BeginInvoke((Action)(() => OnMessage(m)));
            mpv.Exited += () => Dispatcher.BeginInvoke((Action)(() => { MessageBox.Show(this, "The video engine stopped. Please start Lumiglide again.", "Lumiglide"); Close(); }));
            var extra = Environment.GetEnvironmentVariable("LUMIGLIDE_LOG");
            var a = new List<string> { "--wid=" + host.Handle.ToInt64(), "--idle=yes", "--force-window=yes", "--keep-open=yes", "--osc=no", "--no-input-default-bindings",
                "--input-conf=" + Path.Combine(Mpv.EngineDir, "input.conf"), "--hwdec=auto-copy-safe", "--vo=gpu-next,gpu", "--video-sync=display-resample", "--priority=abovenormal",
                "--volume-max=130", "--volume=" + opt.Int("volume", 100), "--osd-font=Segoe UI", "--osd-font-size=30", "--osd-bar=no", "--sub-auto=fuzzy", "--autocreate-playlist=same",
                "--watch-later-dir=" + later, "--watch-later-options=start", "--screenshot-dir=" + shots, "--screenshot-format=png", "--ytdl-format=bv*[height<=?1080]+ba/b",
                "--script-opts=ytdl_hook-ytdl_path=" + Path.Combine(Mpv.EngineDir, "yt-dlp.exe") };
            if (!string.IsNullOrEmpty(extra)) a.Add("--log-file=" + extra);
            var hz = Environment.GetEnvironmentVariable("LUMIGLIDE_TEST_HZ"); if (!string.IsNullOrEmpty(hz)) a.Add("--display-fps-override=" + hz);
            mpv.Start(a);
            int id = 1; foreach (var p in new[] { "time-pos", "duration", "pause", "track-list", "mute", "media-title", "speed", "display-fps", "volume" }) mpv.Cmd("observe_property", id++, p);
            ready = true; Glow(); tick.Start(); if (opt["quality", "auto"] == "ai") ProbeGpus();
        }

        void OnMessage(Dictionary<string, object> m)
        {
            string ev = m.ContainsKey("event") ? m["event"] as string : "";
            object d; m.TryGetValue("data", out d);
            if (ev == "property-change")
            {
                switch ((string)m["name"])
                {
                    case "time-pos": pos = U.Num(d); if (!seeking && (DateTime.UtcNow - lastSeek).TotalSeconds > seekHold) { N<Slider>("Seek").Value = pos; N<TextBlock>("PosText").Text = U.Time(pos); } break;
                    case "duration": dur = U.Num(d); N<Slider>("Seek").Maximum = Math.Max(dur, 0.1); N<TextBlock>("DurText").Text = U.Time(dur); break;
                    case "pause": paused = d is bool && (bool)d; N<Button>("PlayBtn").Content = paused || !loaded ? "\uE768" : "\uE769"; grace = 3; break;
                    case "mute": N<Button>("MuteBtn").Content = d is bool && (bool)d ? "\uE74F" : "\uE767"; break;
                    case "volume": if (d != null) N<Slider>("Vol").Value = U.Num(d); break;
                    case "speed": speed = U.Num(d); N<Button>("SpeedBtn").Content = U.F(speed, "0.##") + "x"; grace = 3; break;
                    case "track-list": tracks = d as IList ?? new object[0]; break;
                    case "media-title": if (d is string) { N<TextBlock>("NameText").Text = (string)d; Title = (string)d + " - Lumiglide"; } break;
                    case "display-fps": double f = U.Num(d); if (f > 20 && Math.Abs(f - src.Display) > 0.5) { string was = Live(); src.Display = f; N<RadioButton>("Tdisplay").Content = "Screen " + Math.Round(f); if (loaded && src.Fps > 0 && (Live() != was || was == "display")) { PickLevel(); Reapply(); } } break;
                }
            }
            else if (ev == "playback-restart") seekHold = 0;
            else if (ev == "start-file") { loaded = false; src.CropWH = null; mpv.Set("vf", new object[0]); }
            else if (ev == "file-loaded") OnLoaded();
            else if (ev == "end-file") { object r, e; m.TryGetValue("reason", out r); m.TryGetValue("file_error", out e); if ((r as string) == "error") { loaded = false; host.Visibility = Visibility.Hidden; N<TextBlock>("EmptyNote").Text = "This could not be played: " + (e ?? "unknown error") + ". Copy-protected streams such as Netflix are not supported."; N<StackPanel>("Empty").Visibility = Visibility.Visible; N<TextBlock>("RateText").Text = "No video"; } }
            else if (ev == "client-message") { var a = m["args"] as IList; if (a != null && a.Count > 1 && (string)a[0] == "lg") Act((string)a[1]); }
        }

        void OnLoaded()
        {
            mpv.Get("path", x => path = x as string ?? "");
            mpv.Get("container-fps", f => mpv.Get("video-params", v => Dispatcher.BeginInvoke((Action)delegate { GotVideo(U.Num(f), v as Dictionary<string, object>, 0); })));
        }
        void GotVideo(double fps, Dictionary<string, object> v, int tries)
        {
            if (v == null && tries < 40 && HasVideo()) // decoder still starting
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                t.Tick += delegate { t.Stop(); mpv.Get("container-fps", f => mpv.Get("video-params", p => Dispatcher.BeginInvoke((Action)delegate { GotVideo(U.Num(f), p as Dictionary<string, object>, tries + 1); }))); };
                t.Start(); return;
            }
            N<StackPanel>("Empty").Visibility = Visibility.Collapsed; host.Visibility = Visibility.Visible; loaded = true; N<Button>("PlayBtn").Content = paused ? "\uE768" : "\uE769"; N<Button>("ExportBtn").IsEnabled = export == null && v != null;
            if (v == null || !HasVideo()) { src.Fps = 0; N<Button>("ExportBtn").IsEnabled = false; N<TextBlock>("BarInfo").Text = ""; N<TextBlock>("RateText").Text = "Audio only"; N<TextBlock>("StatText").Text = ""; return; }
            // Some containers carry a missing or absurd rate; 30 is the usual rate for those.
            src.Fps = fps >= 5 && fps <= 300 ? fps : 30;
            src.W = (int)U.Num(v["w"]); src.H = (int)U.Num(v["h"]); object cm; src.Matrix = v.TryGetValue("colormatrix", out cm) ? cm as string ?? "" : "";
            PickLevel(); ApplyChain(); if (opt.On("crop", false)) StartCrop();
        }

        bool HasVideo()
        {
            foreach (var o in tracks) { var t = o as Dictionary<string, object>; object art; if (t != null && (string)t["type"] == "video" && !(t.TryGetValue("albumart", out art) && art is bool && (bool)art)) return true; }
            return false;
        }

        /// <summary>The chosen rate, held to what the screen can show. Extra frames would only be thrown away.</summary>
        string Live() { string t = opt["target", "120"]; return t != "display" && Motion.TargetFps(t, src) > src.Display * 1.02 ? "display" : t; }

        // Automatic quality remembers what worked for this kind of video.
        void PickLevel()
        {
            string q = opt["quality", "auto"], t = Live();
            var ladder = Level.For(q, opt.Int("maxh", 1080));
            int cls = src.H * src.W >= 1700 * 900 ? 1080 : src.H * src.W >= 1100 * 600 ? 720 : 480;
            // Laptops run far slower on battery, so that is learned separately.
            learnedKey = "learned_" + q + (SystemParameters.PowerLineStatus == PowerLineStatus.Offline ? "_battery_" : "_") + cls + "_" + Math.Round(Motion.TargetFps(t, src));
            rung = opt.On("adapt", true) ? opt.Int(learnedKey, q == "auto" && cls == 1080 ? 1 : 0) : 0;
            rung = Math.Max(0, Math.Min(ladder.Length - 1, rung)); level = ladder[rung];
        }
        void Reapply() { if (!ready || !loaded || src.Fps <= 0) return; apply.Stop(); apply.Start(); }
        void ApplyChain()
        {
            if (!loaded || src.Fps <= 0 || detecting) return;
            if (level == null) PickLevel();
            mpv.Set("vf", Motion.Chain(opt, src, level, Live(), opt.On("motion", true), compare).ToArray());
            grace = 4; bad = 0; ShowRate(-1);
        }

        void Poll()
        {
            if (!loaded || src.Fps <= 0) return;
            mpv.Get("frame-drop-count", d => mpv.Get("estimated-vf-fps", f => mpv.Get("avsync", s => mpv.Get("vf", c => Dispatcher.BeginInvoke((Action)delegate { Judge(U.Num(d), U.Num(f), U.Num(s), c as IList); })))));
        }
        void Judge(double drops, double vfps, double avs, IList chain)
        {
            double lost = Math.Max(0, drops - lastDrops); lastDrops = drops;
            bool wanted = opt.On("motion", true) && Motion.TargetFps(Live(), src) > src.Fps * 1.02;
            if (wanted && grace <= 0 && chain != null && !chain.Cast<object>().Any(x => { var z = x as Dictionary<string, object>; return z != null && (string)z["name"] == "vapoursynth"; }) && !detecting && !apply.IsEnabled)
            { N<TextBlock>("RateText").Text = U.F(src.Fps, "0.##") + " fps"; N<TextBlock>("StatText").Text = "Smoothing failed for this video. Try another quality."; N<TextBlock>("BarInfo").Text = ""; return; }
            // Dropped-frame counts miss the worst case, where the whole video runs slow, so also check it against the clock.
            double dt = (DateTime.UtcNow - lastPoll).TotalSeconds, pace = dt > 0.3 && dt < 4 ? (pos - lastPos) / dt / Math.Max(speed, 0.1) : 1; lastPoll = DateTime.UtcNow; lastPos = pos;
            bool ending = dur > 0 && pos > dur - 2; if (ending || pace < 0) pace = 1;
            ShowRate(paused || grace > 0 ? -1 : lost, vfps); if (!paused && grace <= 0 && pace < 0.85) N<TextBlock>("StatText").Text = level.Name + " quality, too heavy: running at " + Math.Round(pace * 100) + "% speed";
            if (paused || seeking || !wanted) { return; }
            if (grace > 0) { grace--; return; }
            double want = Motion.TargetFps(Live(), src);
            bad = lost > want * 0.06 || Math.Abs(avs) > 0.35 || pace < 0.85 ? bad + (pace < 0.6 ? 2 : 1) : Math.Max(0, bad - 1);
            if (bad >= 3 && opt.On("adapt", true)) StepDown();
        }
        void StepDown()
        {
            string q = opt["quality", "auto"]; var ladder = Level.For(q, opt.Int("maxh", 1080));
            if (rung + 1 >= ladder.Length) { bad = 0; return; }
            level = ladder[++rung]; opt.Put(learnedKey, rung);
            ApplyChain(); mpv.Cmd("seek", 0, "relative+exact"); Toast("Quality lowered to keep up: " + level.Name);
        }
        void ShowRate(double lost, double vfps = 0)
        {
            double want = Motion.TargetFps(Live(), src); bool on = opt.On("motion", true) && want > src.Fps * 1.02;
            string a = U.F(src.Fps, "0.##"), limit = Live() != opt["target", "120"] ? ", limited by the " + Math.Round(src.Display) + " Hz screen" : "";
            N<TextBlock>("RateText").Text = on ? a + " \u2192 " + U.F(vfps > src.Fps * 1.02 ? vfps : want, "0.##") + " fps" : a + " fps";
            N<TextBlock>("BarInfo").Text = on ? N<TextBlock>("RateText").Text : "";
            N<TextBlock>("StatText").Text = (on ? level.Name + " quality" : opt.On("motion", true) ? "Already at the chosen rate" : "Smoothing is off") + ", " + src.W + "\u00D7" + src.H + (lost < 0 ? "" : lost == 0 ? ", no dropped frames" : ", " + lost + " dropped last second") + limit;
        }

        // ---------- black bars and glow ----------
        void Glow() { bool g = opt.On("glow", false); mpv.Set("border-background", g ? "blur" : "color"); mpv.Set("background-blur-radius", 60); }
        void StartCrop()
        {
            if (!loaded || src.Fps <= 0 || detecting) return;
            if (!opt.On("crop", false)) { src.CropWH = null; ApplyChain(); return; }
            detecting = true; src.CropWH = null;
            mpv.Cmd("vf", "pre", "@bars:lavfi=[cropdetect=limit=24/255:round=4:reset=0]");
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            t.Tick += delegate
            {
                t.Stop();
                mpv.Get("vf-metadata/bars", x => Dispatcher.BeginInvoke((Action)delegate
                {
                    detecting = false; var d = x as Dictionary<string, object>; object w, h, l, o;
                    if (d != null && d.TryGetValue("lavfi.cropdetect.w", out w) && d.TryGetValue("lavfi.cropdetect.h", out h) && d.TryGetValue("lavfi.cropdetect.x", out l) && d.TryGetValue("lavfi.cropdetect.y", out o))
                    {
                        int cw = int.Parse((string)w), ch = int.Parse((string)h);
                        // A dark opening scene can fool the detector, so ignore extreme results.
                        if (cw >= src.W * 0.5 && ch >= src.H * 0.5 && (cw < src.W - 8 || ch < src.H - 8)) src.CropWH = w + ":" + h + ":" + l + ":" + o;
                    }
                    Toast(src.CropWH == null ? "No black bars found" : "Black bars removed"); ApplyChain();
                }));
            };
            t.Start();
        }

        // ---------- actions ----------
        void Toast(string s) { mpv.Cmd("show-text", s, 2200); }
        public void Act(string c)
        {
            switch (c)
            {
                case "pause": if (loaded) mpv.Cmd("cycle", "pause"); else Browse(); break;
                case "fullscreen": SetFull(!full); break;
                case "escape": if (full) SetFull(false); break;
                case "back": mpv.Cmd("seek", -5, "relative"); grace = 3; break;
                case "forward": mpv.Cmd("seek", 5, "relative"); grace = 3; break;
                case "volup": mpv.Cmd("add", "volume", 5); mpv.Cmd("expand-properties", "show-text", "Volume ${volume}%", 900); break;
                case "voldown": mpv.Cmd("add", "volume", -5); mpv.Cmd("expand-properties", "show-text", "Volume ${volume}%", 900); break;
                case "mute": mpv.Cmd("cycle", "mute"); break;
                case "motion": var m = N<CheckBox>("Motion"); m.IsChecked = m.IsChecked != true; Toast("Smooth motion " + (m.IsChecked == true ? "on" : "off")); break;
                case "compare": N<CheckBox>("Compare").IsChecked = !compare; break;
                case "shot": mpv.Cmd("screenshot"); Toast("Screenshot saved in Pictures\\Lumiglide"); break;
                case "panel": TogglePanel(); break;
                case "slower": mpv.Cmd("add", "speed", -0.25); break;
                case "faster": mpv.Cmd("add", "speed", 0.25); break;
                case "prev": mpv.Cmd("playlist-prev"); break;
                case "next": mpv.Cmd("playlist-next"); break;
                case "open": Browse(); break;
                case "link": AskLink(); break;
            }
        }
        void Keys(object s, KeyEventArgs e)
        {
            string c = null; bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl) c = e.Key == Key.O ? "open" : e.Key == Key.V ? "link" : null;
            else switch (e.Key)
            {
                case Key.Space: if (Keyboard.FocusedElement is ButtonBase) return; c = "pause"; break;
                case Key.F: case Key.F11: c = "fullscreen"; break; case Key.Escape: c = "escape"; break;
                case Key.Left: case Key.Right: case Key.Up: case Key.Down:
                    if (Keyboard.FocusedElement is Slider || Keyboard.FocusedElement is RadioButton || Keyboard.FocusedElement is ComboBox || Keyboard.FocusedElement is ComboBoxItem) return;
                    c = e.Key == Key.Left ? "back" : e.Key == Key.Right ? "forward" : e.Key == Key.Up ? "volup" : "voldown"; break;
                case Key.M: c = "mute"; break; case Key.I: c = "motion"; break; case Key.C: c = "compare"; break; case Key.S: c = "shot"; break; case Key.P: c = "panel"; break;
                case Key.OemOpenBrackets: c = "slower"; break; case Key.OemCloseBrackets: c = "faster"; break; case Key.PageUp: c = "prev"; break; case Key.PageDown: c = "next"; break;
            }
            if (c != null) { e.Handled = true; Act(c); }
        }
        void Browse()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Video and audio|*.mp4;*.mkv;*.webm;*.avi;*.mov;*.m4v;*.ts;*.m2ts;*.mts;*.wmv;*.flv;*.mpg;*.mpeg;*.vob;*.ogv;*.3gp;*.gif;*.mp3;*.flac;*.m4a;*.opus|All files|*.*" };
            if (d.ShowDialog(this) == true) Open(d.FileName);
        }
        void Open(string f)
        {
            if (string.IsNullOrWhiteSpace(f)) return;
            N<TextBlock>("EmptyNote").Text = f.Contains("://") ? "Opening the link. This can take a few seconds." : "Opening.";
            mpv.Cmd("loadfile", f); mpv.Set("pause", false);
        }
        void AskLink()
        {
            string clip = ""; try { clip = Clipboard.GetText().Trim(); } catch (Exception) { }
            if (!Regex.IsMatch(clip, @"^https?://\S+$")) clip = "";
            var w = new Window { Title = "Open link", Owner = this, Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Brushes.White, Resources = ui.Resources, ShowInTaskbar = false };
            var box = new TextBox { Text = clip, Padding = new Thickness(8), Margin = new Thickness(0, 8, 0, 14), Background = (Brush)ui.Resources["Raise"], Foreground = Brushes.White, CaretBrush = Brushes.White, BorderBrush = (Brush)ui.Resources["Line"] };
            var go = new Button { Content = "Play", IsDefault = true, Padding = new Thickness(18, 8, 18, 8), Background = (Brush)ui.Resources["Accent"], Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Right };
            go.Click += delegate { w.DialogResult = true; };
            var p = new StackPanel { Margin = new Thickness(18) }; p.Children.Add(new TextBlock { Text = "Web page or direct video address" }); p.Children.Add(box); p.Children.Add(go); w.Content = p;
            w.Loaded += delegate { box.Focus(); box.SelectAll(); };
            w.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) w.Close(); };
            if (w.ShowDialog() == true) Open(box.Text.Trim());
        }
        ContextMenu Menu(string button)
        {
            var b = N<Button>(button); return new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Top };
        }
        void Item(ContextMenu m, string text, bool on, Action a) { var i = new MenuItem { Header = text.Replace("_", "__"), IsChecked = on }; i.Click += delegate { a(); }; m.Items.Add(i); }
        void TrackMenu(string type)
        {
            var m = Menu(type == "audio" ? "AudBtn" : "SubBtn"); string prop = type == "audio" ? "aid" : "sid"; bool any = false;
            foreach (var o in tracks)
            {
                var t = o as Dictionary<string, object>; if (t == null || (string)t["type"] != type) continue;
                object ti, la, se; t.TryGetValue("title", out ti); t.TryGetValue("lang", out la); t.TryGetValue("selected", out se); int id = Convert.ToInt32(t["id"]); bool on = se is bool && (bool)se; any |= on;
                string name = string.Join(", ", new[] { la as string, ti as string }.Where(x => !string.IsNullOrEmpty(x)).ToArray());
                Item(m, name == "" ? "Track " + id : name, on, () => mpv.Set(prop, id));
            }
            Item(m, "Off", !any, () => mpv.Set(prop, "no")); m.Items.Add(new Separator());
            Item(m, type == "audio" ? "Load audio file..." : "Load subtitle file...", false, delegate { var d = new Microsoft.Win32.OpenFileDialog(); if (d.ShowDialog(this) == true) mpv.Cmd(type == "audio" ? "audio-add" : "sub-add", d.FileName); });
            m.IsOpen = true;
        }
        void SpeedMenu() { var m = Menu("SpeedBtn"); foreach (var v0 in new[] { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2 }) { var v = v0; Item(m, U.F(v, "0.##") + "x", Math.Abs(speed - v) < 0.01, () => mpv.Set("speed", v)); } m.IsOpen = true; }
        void TogglePanel() { var p = N<Border>("Panel"); if (full) return; bool on = p.Visibility != Visibility.Visible; p.Visibility = on ? Visibility.Visible : Visibility.Collapsed; opt.Put("panel", on); }

        // ---------- full screen ----------
        void SetFull(bool on)
        {
            if (on == full || (on && !loaded)) return; full = on;
            var bar = N<Border>("Bar"); var slot = N<Border>("BarSlot");
            if (on)
            {
                before = WindowState; slot.Child = null; N<DockPanel>("Top").Visibility = N<Border>("Panel").Visibility = Visibility.Collapsed;
                WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowState = WindowState.Maximized;
                overlay = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Owner = this, ResizeMode = ResizeMode.NoResize, Resources = ui.Resources,
                    Foreground = ui.FindResource("Mute") as Brush, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 13, SizeToContent = SizeToContent.Height, Width = Math.Min(ActualWidth - 60, 1100), Opacity = 0 };
                overlay.Content = new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(238, 0x17, 0x1B, 0x1F)), Padding = new Thickness(4), Child = bar }; bar.Background = Brushes.Transparent;
                overlay.PreviewKeyDown += Keys; overlay.Show(); Place(); moved = DateTime.Now; mouse.Start(); Fade(1);
            }
            else
            {
                mouse.Stop(); host.HideCursor(false); ((Border)overlay.Content).Child = null; overlay.Close(); overlay = null; bar.Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1B, 0x1F)); slot.Child = bar;
                N<DockPanel>("Top").Visibility = Visibility.Visible; N<Border>("Panel").Visibility = opt.On("panel", true) ? Visibility.Visible : Visibility.Collapsed;
                WindowState = WindowState.Normal; WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize; WindowState = before; Activate();
            }
            N<Button>("FullBtn").Content = on ? "\uE73F" : "\uE740"; grace = 4;
        }
        void Place()
        {
            var dpi = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice; var p = dpi.Transform(ui.PointToScreen(new Point(0, 0)));
            overlay.UpdateLayout(); overlay.Left = p.X + (ui.ActualWidth - overlay.ActualWidth) / 2; overlay.Top = p.Y + ui.ActualHeight - overlay.ActualHeight - 28;
        }
        void Fade(double to)
        {
            host.HideCursor(to == 0); overlay.IsHitTestVisible = to > 0; if (to > 0) Place();
            if (!SystemParameters.ClientAreaAnimation) { overlay.BeginAnimation(OpacityProperty, null); overlay.Opacity = to; return; }
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0 ? 220 : 150)) { EasingFunction = new CubicEase { EasingMode = to > 0 ? EasingMode.EaseOut : EasingMode.EaseIn } };
            overlay.BeginAnimation(OpacityProperty, a);
            var slide = new TranslateTransform(0, 0); ((Border)overlay.Content).RenderTransform = slide; if (to > 0) slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        void MouseWatch()
        {
            POINT p; GetCursorPos(out p); if (overlay == null) return;
            if (Math.Abs(p.X - lastMouse.X) + Math.Abs(p.Y - lastMouse.Y) > 3) { moved = DateTime.Now; lastMouse = p; if (!overlay.IsHitTestVisible) Fade(1); }
            else if (overlay.IsHitTestVisible && !overlay.IsMouseOver && !paused && (DateTime.Now - moved).TotalSeconds > 2.5) Fade(0);
        }

        // ---------- export ----------
        void DoExport()
        {
            if (export != null) { export.Cancel(); return; }
            if (!File.Exists(path)) { Toast("Only files on this PC can be saved as a smooth copy"); return; }
            double want = Motion.TargetFps(opt["target", "120"], src);
            if (want <= src.Fps * 1.02) { Toast("This video is already at the chosen rate"); return; }
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "MP4 video|*.mp4|MKV video|*.mkv", InitialDirectory = Path.GetDirectoryName(path), FileName = Path.GetFileNameWithoutExtension(path) + " " + Math.Round(want) + "fps" };
            if (d.ShowDialog(this) != true) return;
            if (string.Equals(Path.GetFullPath(d.FileName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) { Toast("Choose a different name from the original"); return; }
            var b = N<Button>("ExportBtn"); mpv.Set("pause", true);
            // Not tied to real time, so use the quality the user picked rather than a lowered one.
            var lv = Level.For(opt["quality", "auto"], opt.Int("maxh", 1080))[0];
            export = new Export(path, d.FileName, Motion.Chain(opt, src, lv, opt["target", "120"], true, false));
            export.Progress += p => Dispatcher.BeginInvoke((Action)(() => { if (export != null) b.Content = "Saving " + p + "%  (cancel)"; }));
            export.Done += err => Dispatcher.BeginInvoke((Action)(() => { export = null; b.Content = "Save smooth copy"; if (err != "cancelled") MessageBox.Show(this, err ?? "Saved:\n" + d.FileName, "Lumiglide"); }));
            b.Content = "Saving 0%  (cancel)"; export.Start();
        }
    }
}
