using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Lumiglide
{
    /// <summary>Writes a smoothed copy with a second engine process. Tries hardware encoders first.</summary>
    class Export
    {
        readonly string input, output, part; readonly List<object> chain; volatile bool cancelled; Process proc;
        public event Action<int> Progress; public event Action<string> Done;
        public Export(string i, string o, List<object> c) { input = i; output = o; chain = c; part = Path.Combine(Path.GetDirectoryName(o), Path.GetFileNameWithoutExtension(o) + ".part" + Path.GetExtension(o)); }
        public void Cancel() { cancelled = true; try { if (proc != null && !proc.HasExited) proc.Kill(); } catch (Exception) { } }
        public void Start() { new Thread(Run) { IsBackground = true }.Start(); }

        // The %length% form keeps any character in a path or option safe. Length is in bytes.
        static string Lit(string s) { return "%" + Encoding.UTF8.GetByteCount(s) + "%" + s; }

        public static string ChainText(List<object> chain)
        {
            var fs = new List<string>();
            foreach (Dictionary<string, object> f in chain)
            {
                var ps = new List<string>(); foreach (var p in (Dictionary<string, object>)f["params"]) ps.Add(p.Key + "=" + Lit((string)p.Value));
                fs.Add("@" + f["label"] + ":" + f["name"] + "=" + string.Join(":", ps.ToArray()));
            }
            return string.Join(",", fs.ToArray());
        }

        void Run()
        {
            string err = "No video encoder worked on this PC.";
            foreach (var enc in new[] { "h264_nvenc|preset=p5,cq=19,rc=vbr,b=0", "h264_amf|quality=balanced,rc=cqp,qp_i=20,qp_p=22", "libx264|preset=veryfast,crf=18" })
            {
                if (cancelled) break;
                var e = enc.Split('|');
                var a = new List<string> { "--no-config", input, "--o=" + part, "--vf=" + ChainText(chain), "--ovc=" + e[0], "--ovcopts=" + e[1], "--oac=aac", "--oacopts=b=256k", "--sid=no", "--hwdec=auto-copy-safe", "--msg-level=all=error,statusline=status", "--term-status-msg=PCT ${=percent-pos}" };
                var si = Mpv.Info(Path.Combine(Mpv.EngineDir, "mpv.com"), a); si.RedirectStandardOutput = si.RedirectStandardError = true; si.StandardOutputEncoding = si.StandardErrorEncoding = Encoding.UTF8;
                var log = new StringBuilder(); int last = -1;
                DataReceivedEventHandler on = (s, d) =>
                {
                    if (d.Data == null) return; var m = Regex.Match(d.Data, @"PCT (\d+)");
                    if (m.Success) { int p = Math.Min(99, int.Parse(m.Groups[1].Value)); if (p != last) { last = p; if (Progress != null) Progress(p); } }
                    else if (d.Data.Trim() != "") lock (log) log.AppendLine(d.Data);
                };
                try
                {
                    proc = new Process { StartInfo = si }; proc.OutputDataReceived += on; proc.ErrorDataReceived += on; proc.Start(); Job.Add(proc); proc.BeginOutputReadLine(); proc.BeginErrorReadLine(); proc.WaitForExit();
                    if (cancelled) break;
                    // The engine carries on without a broken filter, so any filter error means the result is not smooth.
                    bool filterFailed = log.ToString().Contains("Disabling filter") || log.ToString().Contains("vapoursynth");
                    if (proc.ExitCode == 0 && !filterFailed && File.Exists(part) && new FileInfo(part).Length > 1000)
                    { if (File.Exists(output)) File.Delete(output); File.Move(part, output); err = null; break; }
                    if (log.Length > 0) err = "Could not save the copy.\n" + log.ToString().Substring(0, Math.Min(500, log.Length));
                }
                catch (Exception x) { err = x.Message; }
            }
            if (err != null || cancelled) try { File.Delete(part); } catch (Exception) { }
            if (Done != null) Done(cancelled ? "cancelled" : err);
        }
    }
}
