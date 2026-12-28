# Lumiglide motion pipeline. Runs inside mpv's VapourSynth filter.
# GPL-2.0-or-later (it drives the GPL MVTools plugin).
import os
from fractions import Fraction

import vapoursynth as vs

core = vs.core

opt = {
    "engine": "flow",    # flow | block | rife
    "target": "60",      # a frame rate, "display", or a multiple such as "x2"
    "quality": "2",      # 1 fast, 2 balanced, 3 high
    "mask": "40",        # artifact masking 0-100
    "scene": "50",       # scene cut sensitivity 0-100
    "cut": "repeat",     # repeat | blend
    "anime": "0",
    "maxh": "1080",      # processing height cap, 0 = none
    "gpu": "0",
    "model": "rife-v4.6_ensembleFalse",
    "threads": "0",
    "matrix": "0",       # source colour matrix code, 0 = guess from size
    "src": "0",          # exact source rate as num/den, 0 = ask mpv
    "half": "0",         # left/right comparison
}
for part in str(globals().get("user_data") or "").split("|"):
    if "=" in part:
        k, v = part.split("=", 1)
        opt[k.strip()] = v.strip()

I = lambda k: int(float(opt[k]))
clip = video_in
if I("threads") > 0:
    core.num_threads = I("threads")


def rational(fps):
    """23.976 -> 24000/1001, 25 -> 25/1, anything else -> close fraction."""
    for base in (24, 30, 48, 60, 120, 15, 12):
        if abs(fps - base * 1000 / 1001) < 0.004:
            return Fraction(base * 1000, 1001)
    if abs(fps - round(fps)) < 0.004:
        return Fraction(round(fps))
    return Fraction(fps).limit_denominator(1001)


fps_in = float(container_fps or 0)
if not 1 <= fps_in <= 1000:
    fps_in = 24000 / 1001
src = Fraction(opt["src"]) if opt["src"] != "0" else rational(fps_in)

t = opt["target"]
if t.startswith("x"):
    want = src * Fraction(t[1:])
else:
    want = Fraction(float(display_fps or 60) if t == "display" else float(t)).limit_denominator(1000)
    # Use the matching NTSC rate or whole multiple when it is within 0.2 %, so
    # original frames land on exact output slots instead of drifting past them.
    mult = Fraction(round(want / src * 2), 2)
    if mult > 1 and abs(src * mult / want - 1) < Fraction(2, 1000):
        want = src * mult

if want <= src * Fraction(102, 100) or clip.width < 64 or clip.height < 64:
    clip.set_output()          # already at or above the target
else:
    # MVTools and RIFE both need a plain YUV layout.
    if clip.format.color_family != vs.YUV or clip.format.subsampling_w != 1 or clip.format.bits_per_sample > 16:
        clip = core.resize.Bilinear(clip, format=vs.YUV420P10 if clip.format.bits_per_sample > 8 else vs.YUV420P8,
                                    matrix=1 if clip.format.color_family == vs.RGB else None)
    cap = I("maxh")
    if cap and clip.height > cap and clip.width > cap:
        k = cap / min(clip.height, clip.width)
        clip = core.resize.Bicubic(clip, round(clip.width * k / 4) * 4, round(clip.height * k / 4) * 4)

    clip = core.std.AssumeFPS(clip, fpsnum=src.numerator, fpsden=src.denominator)
    base, num, den = clip, want.numerator, want.denominator
    quality = max(1, min(3, I("quality")))
    scene = max(0, min(100, I("scene")))

    if opt["engine"] == "rife":
        fmt = clip.format.id
        # Mark cuts so the network never morphs one shot into another.
        # Detection runs on a small copy, which costs almost nothing.
        k = max(1, clip.height // 270)
        small = core.resize.Bilinear(clip, clip.width // k // 4 * 4, clip.height // k // 4 * 4, format=vs.YUV420P8)
        ssup = core.mv.Super(small, pel=1, chroma=False, levels=0)
        svec = core.mv.Analyse(ssup, isb=True, blksize=16, overlap=0, search=4, searchparam=2, chroma=False)
        small = core.mv.SCDetection(small, svec, thscd1=int(900 - 8 * scene), thscd2=int(190 - 1.2 * scene))
        marked = core.std.CopyFrameProps(clip, small, props=["_SceneChangeNext", "_SceneChangePrev"])
        hd = clip.height > 576
        mat = I("matrix") or (1 if hd else 6)
        rgb = core.resize.Bilinear(marked, format=vs.RGBS, matrix_in=mat)
        here = os.path.join(os.path.dirname(vs.__file__), "plugins", "rife", "models", opt["model"])
        out = core.rife.RIFE(rgb, model_path=here, fps_num=num, fps_den=den, gpu_id=I("gpu"),
                             gpu_thread=2, sc=True, uhd=clip.height > 1200)
        out = core.resize.Bilinear(out, format=fmt, matrix=mat)
    else:
        block = 32 if clip.height > 1200 else 16
        if quality == 1:
            block = 32 if clip.height > 700 else 16
        pel = 2 if quality == 3 and clip.height <= 1200 else 1
        anime = I("anime")
        sup = core.mv.Super(clip, pel=pel, hpad=block, vpad=block, sharp=1, rfilter=4)
        ana = dict(blksize=block, overlap=block // 2 if quality > 1 else block // 4,
                   search=5 if anime else (3 if quality == 3 else 4), searchparam=2 if quality < 3 else 4,
                   truemotion=0 if anime else 1, chroma=quality == 3, badsad=10000)
        bw = core.mv.Analyse(sup, isb=True, **ana)
        fw = core.mv.Analyse(sup, isb=False, **ana)
        if quality == 3 and block >= 16:
            rec = dict(blksize=block // 2, overlap=block // 4, thsad=200, search=4, searchparam=1)
            bw = core.mv.Recalculate(sup, bw, **rec)
            fw = core.mv.Recalculate(sup, fw, **rec)
        # Masking strength: a lower "ml" hides more of the doubtful motion.
        ml = 400.0 - 3.6 * max(0, min(100, I("mask")))
        args = dict(num=num, den=den, blend=opt["cut"] == "blend", ml=ml,
                    thscd1=int(900 - 8 * scene), thscd2=int(190 - 1.2 * scene))
        if opt["engine"] == "block":
            out = core.mv.BlockFPS(clip, sup, bw, fw, mode=3 if I("mask") else 0, **args)
        else:
            out = core.mv.FlowFPS(clip, sup, bw, fw, mask=0 if I("mask") == 0 else (1 if anime else 2), **args)

    if I("half"):
        w = out.width // 4 * 2
        old = core.std.AssumeFPS(base, fpsnum=src.numerator, fpsden=src.denominator)
        # Repeat source frames up to the output rate for the left half.
        hold = core.std.FrameEval(core.std.BlankClip(out, width=old.width, height=old.height, format=old.format.id, keep=True),
                                  lambda n, r=src / want: old[min(int(n * r), old.num_frames - 1)])
        out = core.std.CopyFrameProps(core.std.StackHorizontal([
            core.std.Crop(hold, right=out.width - w), core.std.Crop(out, left=w)]), out)
    out.set_output()
