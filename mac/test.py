"""Starts the built Mac app, checks real smoothing, and clicks the controls. Runs on GitHub's Mac machines."""
import json, os, re, socket, subprocess, sys, time
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
app = sys.argv[1]; clip = sys.argv[2]; out = os.path.join(root, "test-output"); os.makedirs(out, exist_ok=True)
mac = os.path.join(app, "Contents/MacOS/Lumiglide"); fails = []
def check(name, ok, info=""):
    print(("PASS " if ok else "FAIL ") + name, info, flush=True)
    if not ok: fails.append(name)
os.environ["LC_ALL"] = "en_US.UTF-8"
def start(extra, log):
    s = "/tmp/lg.sock"
    if os.path.exists(s): os.remove(s)
    p = subprocess.Popen([mac, "--input-ipc-server=" + s, "--log-file=" + log, "--ao=null", *extra, clip])
    for _ in range(100):
        time.sleep(0.2)
        try: k = socket.socket(socket.AF_UNIX); k.connect(s); break
        except OSError: pass
    else: raise SystemExit("engine did not start")
    k.settimeout(20); buf = k.makefile("rwb")
    def c(*a):
        buf.write((json.dumps({"command": a, "request_id": 9}) + "\n").encode()); buf.flush()
        while True:
            m = json.loads(buf.readline())
            if m.get("request_id") == 9: return m.get("data")
    return p, c
def names(c): return [f["name"] for f in c("get_property", "vf") or []]

# 1. Smoothing on a virtual 120 Hz screen, no window needed.
log = os.path.join(out, "engine.log"); p, c = start(["--vo=null", "--vo-null-fps=120", "--display-fps-override=120"], log)
time.sleep(8); g = lambda n: c("get_property", n)
rate, pos = g("estimated-vf-fps") or 0, g("time-pos") or 0
check("smoothing filter is running", "vapoursynth" in names(c), names(c)); check("output is about 120 fps", 115 < rate < 125, rate); check("video is playing", pos > 3, pos)
print("INFO quality used:", [f["params"]["user-data"][:22] for f in g("vf") if f["name"] == "vapoursynth"], "dropped", g("frame-drop-count"))
c("quit"); p.wait(10)
text = open(log, encoding="utf-8", errors="replace").read()
check("no filter errors", "Disabling filter" not in text); [print("  ", l) for l in [l for l in text.splitlines() if re.search(r"\[(e|f)\]|Error|dlopen", l)][:12]]

# 2. The real window: panel and timeline respond to one click.
try:
    p, c = start(["--focus-on=never"], os.path.join(out, "window.log")); g = lambda n: c("get_property", n); time.sleep(6)
    W, H = g("osd-width"), g("osd-height"); print("INFO window", W, H, "screen fps", g("display-fps"), "output", g("current-vo"))
    def click(x, y):
        c("mouse", int(x), int(y)); time.sleep(0.4); c("keydown", "MBTN_LEFT"); time.sleep(0.06); c("keyup", "MBTN_LEFT"); time.sleep(1)
    c("set_property", "pause", True); c("keypress", "p"); time.sleep(1); c("screenshot-to-file", os.path.join(out, "mac-window.png"), "window")
    k = min(max(1, g("display-hidpi-scale") or 1), H / 560); before = names(c)
    click(W - 34 * k - 10 * k, 78 * k); check("one click turns smoothing off", "vapoursynth" in before and "vapoursynth" not in names(c), (before, names(c)))
    t0 = g("time-pos"); c("mouse", int(W * 0.4), int(H - 10)); time.sleep(0.5); click(W * 0.55, H - 18 * k)
    check("one click on the timeline jumps", abs((g("time-pos") or 0) - t0) > 2, (t0, g("time-pos")))
    c("quit"); p.wait(10)
except (Exception, SystemExit) as x: check("window test", False, repr(x))
if fails:
    for n in os.listdir(out):
        if n.endswith(".log"): print("----", n); print("\n".join(open(os.path.join(out, n), errors="replace").read().splitlines()[-60:]))
sys.exit(1 if fails else 0)
