"""Starts the built Mac app, checks real smoothing, and clicks the controls. Runs on GitHub's Mac machines."""
import glob, json, os, shutil, socket, subprocess, sys, time
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
app, clip = sys.argv[1], sys.argv[2]; out = os.path.join(root, "test-output"); os.makedirs(out, exist_ok=True)
macos = os.path.join(app, "Contents/MacOS"); lines, fails = [], []
def note(s): lines.append(s); print(s, flush=True)
def check(name, ok, info=""):
    note(("PASS " if ok else "FAIL ") + name + "  " + str(info))
    if not ok: fails.append(name)

def start(name, extra, exe="Lumiglide"):
    s = "/tmp/lg-%s.sock" % name
    p = subprocess.Popen([os.path.join(macos, exe), "--input-ipc-server=" + s, "--log-file=" + os.path.join(out, name + ".log"), "--ao=null", "--loop-file=inf", "--no-resume-playback", *extra, clip],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    k = None
    for _ in range(200):
        time.sleep(0.2)
        if p.poll() is not None: raise RuntimeError("closed at start with code %s" % p.returncode)
        try: k = socket.socket(socket.AF_UNIX); k.connect(s); break
        except OSError: k = None
    if not k: raise RuntimeError("did not start")
    k.settimeout(30); buf = k.makefile("rwb")
    def c(*a):
        buf.write((json.dumps({"command": a, "request_id": 9}) + "\n").encode()); buf.flush()
        while True:
            l = buf.readline()
            if not l: raise RuntimeError("closed")
            m = json.loads(l)
            if m.get("request_id") == 9: return m.get("data")
    return p, c
def stop(p, c):
    try: c("quit")
    except Exception: pass
    try: p.wait(10)
    except subprocess.TimeoutExpired: p.kill()
def filters(c): return [f["name"] for f in c("get_property", "vf") or []]
def quality(c): return "".join(f["params"]["user-data"].split("|maxh")[0] for f in c("get_property", "vf") or [] if f["name"] == "vapoursynth")

def crash_report():
    time.sleep(4)
    for f in sorted(glob.glob(os.path.expanduser("~/Library/Logs/DiagnosticReports/*.ips")), key=os.path.getmtime)[-1:]:
        shutil.copy(f, out); d = json.loads(open(f).read().split("\n", 1)[1]); img = d["usedImages"]
        note("  crash: %s %s" % (d.get("exception"), d.get("termination", {}).get("indicator")))
        for a in d.get("asi", {}).values(): note("  " + " ".join(a)[:300])
        for t in d["threads"]:
            if t.get("triggered"):
                note("  thread " + str(t.get("name") or t.get("queue")))
                for fr in t["frames"][:16]: note("    %s  %s" % (img[fr["imageIndex"]].get("name"), fr.get("symbol", hex(fr["imageOffset"]))))

# 1. Smoothing without a window. Quality may step down first, because these machines are slow.
try:
    p, c = start("engine", ["--vo=null", "--vo-null-fps=120", "--display-fps-override=120"]); g = lambda n: c("get_property", n)
    time.sleep(5); check("smoothing filter is running", "vapoursynth" in filters(c), quality(c)); pace = 0
    for _ in range(15):
        a, t = g("time-pos") or 0, time.time(); time.sleep(4); pace = ((g("time-pos") or 0) - a) / (time.time() - t)
        if pace > 0.93: break
    check("plays at full speed", pace > 0.93, "speed %.2f, %s" % (pace, quality(c)))
    rate = g("estimated-vf-fps") or 0; check("output is 120 fps", 118 < rate < 122, rate); stop(p, c)
    check("no filter errors", "Disabling filter" not in open(os.path.join(out, "engine.log"), errors="replace").read())
except Exception as x: check("engine test", False, repr(x)); crash_report()

# 2. The window. The first run is plain mpv, to tell an app fault from a limit of the test machine.
def survives(name, extra, exe="Lumiglide"):
    try:
        p, c = start(name, ["--focus-on=never", *extra], exe); time.sleep(9); ok = p.poll() is None and (c("get_property", "time-pos") or 0) > 0.2
        note("INFO window '%s': %s, output %s, screen %s Hz" % (name, "works" if ok else "failed", c("get_property", "current-vo"), c("get_property", "display-fps"))); stop(p, c); return ok
    except Exception as x: note("INFO window '%s': failed, %r" % (name, x)); crash_report(); return False
plain = survives("plain", ["--no-config", "--vo=gpu-next"], "mpv")
def controls(name):
    p, c = start(name, ["--focus-on=never"]); g = lambda n: c("get_property", n); time.sleep(8)
    W, H = g("osd-width"), g("osd-height"); note("INFO window %sx%s, output %s, screen %s Hz, %s" % (W, H, g("current-vo"), g("display-fps"), quality(c)))
    def click(x, y):
        c("mouse", int(x), int(y)); time.sleep(0.5); c("keydown", "MBTN_LEFT"); time.sleep(0.06); c("keyup", "MBTN_LEFT"); time.sleep(1.5)
    c("keypress", "p"); time.sleep(1.5); c("screenshot-to-file", os.path.join(out, "mac-window.png"), "window")
    k = min(max(1, g("display-hidpi-scale") or 1), H / 560); before = filters(c)
    click(W - 44 * k, 78 * k); check("one click turns smoothing off", "vapoursynth" in before and "vapoursynth" not in filters(c), filters(c))
    c("set_property", "pause", True); t0 = g("time-pos"); c("mouse", int(W * 0.4), int(H - 10)); time.sleep(0.7); click(W * 0.55, H - 18 * k)
    check("one click on the timeline jumps", abs((g("time-pos") or 0) - t0) > 2, "%.1f to %.1f" % (t0, g("time-pos") or 0)); stop(p, c)
try: controls("window")
except Exception as x:
    note("INFO app window failed: %r" % x); crash_report()
    rife = os.path.join(app, "Contents/Resources/engine/python/lib/python3.13/site-packages/vapoursynth/plugins/rife"); away = "/tmp/rife-away"
    shutil.move(rife, away); no_ai = survives("no-ai", []); shutil.move(away, rife)
    survives("smoothing-off-output-gpu", ["--vo=gpu"])
    check("app window", not plain, "plain mpv window %s here, without the AI plug-in %s" % ("works" if plain else "also fails", "works" if no_ai else "fails"))
print("\n======== SUMMARY ========\n" + "\n".join(lines))
sys.exit(1 if fails else 0)
