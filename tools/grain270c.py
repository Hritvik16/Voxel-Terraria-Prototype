#!/usr/bin/env python3
"""tools/grain270c.py <ShimmerDemo run dir> <out dir> -- task 270c (grain footprint fade). Reads shimmer.txt of a -shimmerdemo
run with arms play (-grainfade 0), j0, grain0, fade, fadewide, play2 (still, 16 deg), prints the share table (share of play's
still flicker each arm removes: (play - arm) / play, on mean |dL|, d2 and rel5; play2 = the run-to-run floor), compares the
kept still frames in a NEAR crop (bottom quarter of the frame: the ground in front of the camera) and a FAR crop (the band
above the frame centre): mean |dRGB| of the 4-frame average against play, and the local grain contrast (sd of the 4-frame
average minus its 5x5 box blur). Writes <out dir>/grain270c.txt, crop zooms, pair sheets and a full-size flip viewer.html."""
import sys, os, re, json, shutil
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
txt = open(os.path.join(src, "shimmer.txt")).read().splitlines()
pat = re.compile(r"^SHIMMER (?P<name>\S+) mean (?P<mean>[\d.]+) hot (?P<hot>[\d.]+) d2 (?P<d2>[\d.]+) hot2 (?P<hot2>[\d.]+) .*? "
                 r"rel5 (?P<rel5>[\d.]+) rel10 (?P<rel10>[\d.]+) dark (?P<dark>[\d.]+) (?P<rows>rows .*?) clock .*?\| (?P<desc>.*)$")
R, order = {}, []
for ln in txt:
    m = pat.match(ln)
    if not m: continue
    parts = m["name"].split("_"); si = next(i for i, q in enumerate(parts) if q in ("16deg", "noon"))
    pose, sun, arm, cond = "_".join(parts[:si]), parts[si], "_".join(parts[si + 1:-1]), parts[-1]
    R[(pose, sun, arm, cond)] = {k: float(m[k]) for k in ("mean", "hot", "d2", "hot2", "rel5", "rel10", "dark")}
    R[(pose, sun, arm, cond)]["rows"] = m["rows"]
    if (pose, sun) not in order: order.append((pose, sun))
ARMS = ["play", "play2", "j0", "grain0", "alb0", "vary0", "fade", "fadewide"]
rep = []
def P(s=""): rep.append(s); print(s)
P(f"task 270c: grain footprint fade; run {os.path.basename(src.rstrip('/'))}; still camera, clock paused, play path (FSR 3 dyn), play = -grainfade 0")
P("share = (play - arm) / play of the metric (positive = the arm removes that share of play's flicker); play2 = play again (floor)")
P("")
P(f"{'pose':11s} {'sun':5s} {'arm':8s} | {'mean|dL|':8s} {'share':6s} | {'d2':6s} {'share':6s} | {'rel5 %':6s} {'share':6s} | {'%px>24':7s} | rows")
for ps in order:
    base = R.get(ps + ("play", "still"))
    if not base: continue
    for arm in ARMS:
        r = R.get(ps + (arm, "still"))
        if not r: continue
        def sh(k): return f"{(base[k] - r[k]) / base[k] * 100:+5.0f}%" if base[k] > 0 else "   --"
        P(f"{ps[0]:11s} {ps[1]:5s} {arm:8s} | {r['mean']:8.3f} {sh('mean')} | {r['d2']:6.3f} {sh('d2')} | {r['rel5']:6.2f} {sh('rel5')} | {r['hot']:7.3f} | {r['rows']}")
    P("")

# ---- kept still frames: near / far crops ----
def load4(ps, arm):
    fs = [os.path.join(src, f"{ps[0]}_{ps[1]}_{arm}_still_f{k}.png") for k in range(4)]
    fs = [f for f in fs if os.path.exists(f)]
    if not fs: return None
    return np.mean([np.asarray(Image.open(f).convert("RGB"), dtype=np.float64) for f in fs], axis=0)
def crops(img):
    H, W = img.shape[:2]
    return {"near": img[H * 3 // 4:, W // 4: W * 3 // 4], "far": img[H * 3 // 8: H // 2, W // 4: W * 3 // 4]}
def grain_sd(a):
    im = Image.fromarray(np.clip(a, 0, 255).astype(np.uint8))
    bl = np.asarray(im.filter(ImageFilter.BoxBlur(2)), dtype=np.float64)
    l = lambda x: 0.2126 * x[..., 0] + 0.7152 * x[..., 1] + 0.0722 * x[..., 2]
    return float(np.std(l(a) - l(bl)))
P("kept still frames 0-3, averaged: crop near = bottom quarter, centre half (ground in front); far = rows 3/8-1/2, centre half")
P(f"{'pose':11s} {'sun':5s} {'arm':8s} | near: mean|dRGB| vs play, grain sd | far: mean|dRGB| vs play, grain sd | frame f0 byte-equal px in near crop vs play f0")
CROPS = {}
for ps in order:
    ref = load4(ps, "play")
    if ref is None: continue
    rc = crops(ref)
    f0p = np.asarray(Image.open(os.path.join(src, f"{ps[0]}_{ps[1]}_play_still_f0.png")).convert("RGB"))
    for arm in ARMS:
        a = load4(ps, arm)
        if a is None: continue
        c = crops(a); CROPS[(ps, arm)] = c
        f0 = os.path.join(src, f"{ps[0]}_{ps[1]}_{arm}_still_f0.png")
        eq = ""
        if os.path.exists(f0):
            n0 = crops(np.asarray(Image.open(f0).convert("RGB")))["near"]; np0 = crops(f0p)["near"]
            eq = f"{100.0 * np.mean(np.all(n0 == np0, axis=2)):.1f} %"
        P(f"{ps[0]:11s} {ps[1]:5s} {arm:8s} | {np.mean(np.abs(c['near'] - rc['near'])):6.2f}  {grain_sd(c['near']):6.2f} | "
          f"{np.mean(np.abs(c['far'] - rc['far'])):6.2f}  {grain_sd(c['far']):6.2f} | {eq}")
    P("")
for ln in txt:
    if ln.startswith("mem at the end") or ln.startswith("SHIMMER DEMO"): P(ln.strip())
open(os.path.join(out, "grain270c.txt"), "w").write("\n".join(rep) + "\n")
shutil.copy2(os.path.join(src, "shimmer.txt"), os.path.join(out, "shimmer_raw.txt"))
for f in os.listdir(src):
    if f.endswith((".png", ".jpg")): shutil.copy2(os.path.join(src, f), os.path.join(out, f))

# ---- crop zooms (x2, nearest) + heat pair sheets ----
def lab(dr, x, y, t):
    dr.rectangle([x, y, x + 7 * len(t) + 10, y + 16], fill=(0, 0, 0)); dr.text((x + 5, y + 2), t, fill=(255, 204, 85))
for (ps, arm), c in CROPS.items():
    for k in ("near", "far"):
        im = Image.fromarray(np.clip(c[k], 0, 255).astype(np.uint8)); im = im.resize((im.width * 2, im.height * 2), Image.NEAREST)
        im.save(os.path.join(out, f"crop_{k}_{ps[0]}_{ps[1]}_{arm}.png"))
w, h = 960, 540
for ps in order:
    sel = [a for a in ("play", "grain0", "alb0", "vary0", "fade", "play2") if os.path.exists(os.path.join(out, f"{ps[0]}_{ps[1]}_{a}_still_heat.png"))]
    if len(sel) < 2: continue
    sheet = Image.new("RGB", (2 * w, h * ((len(sel) + 1) // 2)), (17, 17, 17)); dr = ImageDraw.Draw(sheet)
    for i, a in enumerate(sel):
        x, y = (i % 2) * w, (i // 2) * h
        sheet.paste(Image.open(os.path.join(out, f"{ps[0]}_{ps[1]}_{a}_still_heat.png")).convert("RGB").resize((w, h)), (x, y))
        r = R.get(ps + (a, "still"))
        lab(dr, x, y, f"{ps[0]} {ps[1]} still: {a}  mean |dL| {r['mean']:.3f}, d2 {r['d2']:.3f}" if r else a)
    sheet.save(os.path.join(out, f"sheet_{ps[0]}_{ps[1]}_heat.png"))
S = []
for ps in order:
    g = f"{ps[0]} {ps[1]}"
    for a in ("play", "fade", "grain0", "alb0", "vary0", "play2", "fadewide"):
        fn = f"{ps[0]}_{ps[1]}_{a}_still_f0.png"
        if os.path.exists(os.path.join(out, fn)):
            S.append(dict(g=g, name=f"{g} {a} frame 0", file=fn, caption=f"still frame 0, arm {a}: flip play / fade (should look the same up close; far grass a touch smoother) / grain0 (no grain anywhere)"))
    for k in ("near", "far"):
        for a in ("play", "fade", "grain0"):
            fn = f"crop_{k}_{ps[0]}_{ps[1]}_{a}.png"
            if os.path.exists(os.path.join(out, fn)):
                S.append(dict(g=g, name=f"{g} {k} crop {a}", file=fn, caption=f"{k} crop x2, 4-frame average, arm {a}: near = the per-voxel grain must be the same in play and fade"))
    for a in ("play", "j0", "grain0", "alb0", "vary0", "fade", "fadewide", "play2"):
        fn = f"{ps[0]}_{ps[1]}_{a}_still_heat.png"; r = R.get(ps + (a, "still"))
        if os.path.exists(os.path.join(out, fn)) and r:
            S.append(dict(g=g, name=f"{g} still {a} HEAT", file=fn, caption=f"per-pixel mean |dL| (black -> red -> yellow at 12/255); mean {r['mean']:.3f}, d2 {r['d2']:.3f}"))
html = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "shimmer270.py")).read()
html = html[html.index('html = """') + 10: html.index('""".replace("__S__"')]
html = html.replace("Task 270: shimmer diagnosis", "Task 270c: grain footprint fade").replace("__S__", json.dumps(S))
open(os.path.join(out, "viewer.html"), "w").write(html)
print(f"{len(R)} cases, {len(S)} viewer images -> {out}")
