using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Interop;

namespace Lumiglide
{
    /// <summary>Empty child window that the engine draws into.</summary>
    class VideoHost : HwndHost
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            // WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS
            return new HandleRef(this, CreateWindowEx(0, "static", "", 0x56000000, 0, 0, 10, 10, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
        }
        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr c);
        [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr i, IntPtr n);
        bool hidden;
        /// <summary>Clicks and wheel on the picture, as player command names.</summary>
        public event Action<string> Mouse;
        public void HideCursor(bool h) { if (hidden == h) return; hidden = h; SetCursor(h ? IntPtr.Zero : LoadCursor(IntPtr.Zero, (IntPtr)32512)); }

        // The engine disables its own window when embedded, so input on the picture is taken here.
        protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            string c = null;
            switch (msg)
            {
                case 0x84: handled = true; return (IntPtr)1;                                  // hit test: solid
                case 0x20: if (hidden) { SetCursor(IntPtr.Zero); handled = true; return (IntPtr)1; } break;
                case 0x201: c = "focus"; break;
                case 0x203: c = "fullscreen"; break;
                case 0x205: c = "pause"; break;
                case 0x20A: c = (short)((long)w >> 16) > 0 ? "volup" : "voldown"; break;
            }
            if (c != null) { handled = true; if (Mouse != null) Dispatcher.BeginInvoke(Mouse, c); return IntPtr.Zero; }
            return base.WndProc(hwnd, msg, w, l, ref handled);
        }
        protected override void DestroyWindowCore(HandleRef h) { DestroyWindow(h.Handle); }
    }

    /// <summary>One engine process and its JSON control pipe.</summary>
    class Mpv : IDisposable
    {
        public Process Proc;
        public event Action<Dictionary<string, object>> Message;
        public event Action Exited;
        NamedPipeClientStream pipe;
        readonly object gate = new object();
        readonly Dictionary<int, Action<object>> waiting = new Dictionary<int, Action<object>>();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        int nextId;
        volatile bool closing;

        public static string EngineDir { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine"); } }

        public static string Quote(string a)
        {
            // Standard Windows argument quoting, including trailing backslashes.
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); slashes = 0; continue; }
                sb.Append('\\', slashes).Append(c); slashes = 0;
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        public static ProcessStartInfo Info(string exe, IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (var a in args) sb.Append(Quote(a)).Append(' ');
            var si = new ProcessStartInfo(exe, sb.ToString()) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = EngineDir };
            // Point the engine at the bundled runtime and shield it from any installed one.
            si.EnvironmentVariables["VSSCRIPT_PATH"] = Path.Combine(EngineDir, @"python\Lib\site-packages\vapoursynth\vsscript.dll");
            foreach (var v in new[] { "PYTHONHOME", "PYTHONPATH", "MPV_HOME" }) si.EnvironmentVariables.Remove(v);
            return si;
        }

        public void Start(List<string> args)
        {
            string name = "lumiglide-" + Guid.NewGuid().ToString("N");
            args.Insert(0, "--no-config");
            args.Insert(1, @"--input-ipc-server=\\.\pipe\" + name);
            Proc = new Process { StartInfo = Info(Path.Combine(EngineDir, "mpv.exe"), args), EnableRaisingEvents = true };
            Proc.Exited += delegate { if (!closing && Exited != null) Exited(); };
            Proc.Start(); Job.Add(Proc);
            pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            for (int i = 0; ; i++)
            {
                try { pipe.Connect(250); break; }
                catch (Exception) { if (i > 60 || Proc.HasExited) throw new IOException("The video engine did not start."); Thread.Sleep(50); }
            }
            new Thread(ReadLoop) { IsBackground = true }.Start();
        }

        void ReadLoop()
        {
            try
            {
                var rd = new StreamReader(pipe, new UTF8Encoding(false));
                string line;
                while ((line = rd.ReadLine()) != null)
                {
                    Dictionary<string, object> m;
                    try { m = json.Deserialize<Dictionary<string, object>>(line); } catch (Exception) { continue; }
                    if (m == null) continue;
                    object id;
                    if (m.TryGetValue("request_id", out id) && !m.ContainsKey("event"))
                    {
                        Action<object> cb;
                        lock (waiting) { if (waiting.TryGetValue(Convert.ToInt32(id), out cb)) waiting.Remove(Convert.ToInt32(id)); }
                        object data = null;
                        if (cb != null) { m.TryGetValue("data", out data); cb(data); }
                    }
                    else if (Message != null) Message(m);
                }
            }
            catch (Exception) { }
        }

        public void Cmd(params object[] a) { Send(null, a); }
        public void Get(string prop, Action<object> cb) { Send(cb, "get_property", prop); }
        public void Set(string prop, object v) { Send(null, "set_property", prop, v); }

        void Send(Action<object> cb, params object[] a)
        {
            var d = new Dictionary<string, object>(); d["command"] = a;
            lock (gate)
            {
                int id = ++nextId; d["request_id"] = id;
                if (cb != null) lock (waiting) waiting[id] = cb;
                try { var b = Encoding.UTF8.GetBytes(json.Serialize(d) + "\n"); pipe.Write(b, 0, b.Length); } catch (Exception) { }
            }
        }

        public void Dispose()
        {
            closing = true;
            try { Cmd("quit-watch-later"); if (!Proc.WaitForExit(1500)) { Proc.Kill(); Proc.WaitForExit(2000); } } catch (Exception) { }
            try { pipe.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>Windows ends every engine process in this job when the player goes away, even after a crash.</summary>
    static class Job
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string n);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr j, int c, IntPtr p, int l);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
        static readonly IntPtr job = Create();
        static IntPtr Create()
        {
            var j = CreateJobObject(IntPtr.Zero, null); const int size = 144; // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, 64-bit
            var m = Marshal.AllocHGlobal(size); for (int i = 0; i < size; i++) Marshal.WriteByte(m, i, 0);
            Marshal.WriteInt32(m, 16, 0x2000); // LimitFlags = KILL_ON_JOB_CLOSE
            SetInformationJobObject(j, 9, m, size); Marshal.FreeHGlobal(m); return j;
        }
        public static void Add(Process p) { try { AssignProcessToJobObject(job, p.Handle); } catch (Exception) { } }
    }

    static class U
    {
        public static readonly CultureInfo C = CultureInfo.InvariantCulture;
        public static double Num(object o) { if (o == null || o is string || o is bool) return 0; try { return Convert.ToDouble(o, C); } catch (Exception) { return 0; } }
        public static string F(double d, string f) { return d.ToString(f, C); }
        public static string Time(double s) { if (s < 0 || double.IsNaN(s)) s = 0; var t = TimeSpan.FromSeconds(s); return t.TotalHours >= 1 ? ((int)t.TotalHours) + t.ToString(@"\:mm\:ss") : t.ToString(@"m\:ss"); }
    }
}
