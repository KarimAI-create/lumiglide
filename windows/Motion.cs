using System;
using System.Collections.Generic;
using System.IO;

namespace Lumiglide
{
    /// <summary>Settings file: key=value lines next to the EXE, or in AppData when that folder is read-only.</summary>
    class Settings
    {
        readonly Dictionary<string, string> d = new Dictionary<string, string>();
        public readonly string Dir;
        string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public Settings()
        {
            Dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            try { Directory.CreateDirectory(Dir); var t = Path.Combine(Dir, ".w"); File.WriteAllText(t, ""); File.Delete(t); }
            catch (Exception) { Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lumiglide"); Directory.CreateDirectory(Dir); }
            try { foreach (var l in File.ReadAllLines(FilePath)) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); } } catch (Exception) { }
        }
        public string this[string k, string def] { get { string v; return d.TryGetValue(k, out v) ? v : def; } }
        public int Int(string k, int def) { int v; return int.TryParse(this[k, ""], out v) ? v : def; }
        public bool On(string k, bool def) { return this[k, def ? "1" : "0"] == "1"; }
        public void Put(string k, object v) { d[k] = v is bool ? ((bool)v ? "1" : "0") : Convert.ToString(v, U.C); }
        public void Forget(string prefix) { foreach (var k in new List<string>(d.Keys)) if (k.StartsWith(prefix)) d.Remove(k); }
        public void Save() { try { var l = new List<string>(); foreach (var p in d) l.Add(p.Key + "=" + p.Value); File.WriteAllLines(FilePath, l); } catch (Exception) { } }
    }

    /// <summary>One rung of the automatic quality ladder, best first.</summary>
    class Level
    {
        public string Name, Engine; public int Quality, Cap;
        public Level(string n, string e, int q, int cap) { Name = n; Engine = e; Quality = q; Cap = cap; }

        public static readonly Level[] Auto = {
            new Level("High", "flow", 3, 1080), new Level("Good", "flow", 2, 1080), new Level("Good, 720p", "flow", 2, 720),
            new Level("Light", "block", 1, 1080), new Level("Light, 720p", "block", 1, 720) };
        public static readonly Level[] Ai = { new Level("AI", "rife", 2, 0), new Level("AI, 720p", "rife", 2, 720), new Level("AI, 540p", "rife", 2, 540) };

        public static Level[] For(string q, int cap)
        {
            if (q == "auto") return Auto;
            var list = new List<Level>();
            if (q == "ai") { foreach (var l in Ai) if (l.Cap == 0 || cap == 0 || l.Cap < cap) list.Add(l); }
            if (q == "high") list.Add(new Level("High", "flow", 3, 0));
            if (q == "high" || q == "flow") list.Add(new Level("Good", "flow", 2, 0));
            if (q != "light") list.Add(new Level("Good, 720p", "flow", 2, 720));
            list.Add(new Level("Light", "block", 1, 0)); list.Add(new Level("Light, 720p", "block", 1, 720));
            return list.ToArray();
        }
    }

    class Source { public double Fps; public int W, H; public string Matrix = ""; public double Display = 60; public string CropWH; }

    static class Motion
    {
        /// <summary>23.976 becomes 24000/1001, so timing stays exact over a whole film.</summary>
        public static string Rational(double f)
        {
            foreach (int b in new[] { 24, 30, 48, 60, 120, 15, 12 }) if (Math.Abs(f - b * 1000 / 1001.0) < 0.004) return (b * 1000) + "/1001";
            if (Math.Abs(f - Math.Round(f)) < 0.004) return Math.Round(f) + "/1";
            return Math.Round(f * 1000) + "/1000";
        }

        static Dictionary<string, object> Filter(string name, string label, params string[] kv)
        {
            var p = new Dictionary<string, object>(); for (int i = 0; i + 1 < kv.Length; i += 2) p[kv[i]] = kv[i + 1];
            var f = new Dictionary<string, object>(); f["name"] = name; f["label"] = label; f["enabled"] = true; f["params"] = p; return f;
        }

        public static double TargetFps(string t, Source s) { return t == "x2" ? s.Fps * 2 : t == "display" ? (s.Display > 20 ? s.Display : 60) : double.Parse(t, U.C); }

        public static List<object> Chain(Settings o, Source s, Level lv, string target, bool on, bool compare)
        {
            var l = new List<object>();
            if (s.CropWH != null) { var c = s.CropWH.Split(':'); l.Add(Filter("lavfi-crop", "crop", "w", c[0], "h", c[1], "x", c[2], "y", c[3])); }
            if (!on) return l;
            double want = TargetFps(target, s);
            if (want <= s.Fps * 1.02) return l;
            string src = Rational(s.Fps);
            // Even spacing first: phone clips and streams often have uneven frame times.
            l.Add(Filter("lavfi-fps", "even", "fps", src));
            int cap = o.Int("maxh", 1080);
            if (lv.Cap > 0 && (cap == 0 || lv.Cap < cap)) cap = lv.Cap;
            int m = s.Matrix.StartsWith("bt.2020") ? 9 : s.Matrix == "bt.709" ? 1 : s.Matrix == "bt.601" ? 6 : 0;
            string ud = string.Join("|", new[] { "engine=" + lv.Engine, "quality=" + lv.Quality, "maxh=" + cap, "src=" + src,
                "target=" + (target == "display" ? U.F(want, "0.###") : target), "mask=" + o.Int("mask", 40), "scene=" + o.Int("scene", 50),
                "cut=" + (o.On("blendcut", false) ? "blend" : "repeat"), "anime=" + (o.On("anime", false) ? 1 : 0), "gpu=" + o.Int("gpu", 0),
                "model=" + o["model", "rife-v4.6_ensembleFalse"], "matrix=" + m, "half=" + (compare ? 1 : 0) });
            l.Add(Filter("vapoursynth", "motion", "file", Path.Combine(Mpv.EngineDir, "smooth.vpy"), "buffered-frames", "8", "concurrent-frames", lv.Engine == "rife" ? "4" : "auto", "user-data", ud));
            return l;
        }
    }
}
