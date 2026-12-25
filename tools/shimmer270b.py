#!/usr/bin/env python3
"""tools/shimmer270b.py <ShimmerDemo run dir> <out dir> -- task 270b (sky fill settles): read shimmer.txt of a -shimmerdemo run
with arms play (= settle OFF, -skyfillsettle 0) and settle1, print the OFF vs ON table (mean |dL|, % px > 24, d2, and the
RELATIVE shade metric rel5 / rel10 = % of dark pixels changing > 5 % / > 10 % over 4 frames), the EDIT lines, copy the
images, build heat pair sheets (OFF | ON per pose/sun/cond) and a full-size flip viewer.html (left/right = image, up/down =
group, Z = zoom). Writes <out dir>/shimmer270b.txt."""
import sys, os, re, json, shutil
from PIL import Image, ImageDraw

src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
txt = open(os.path.join(src, "shimmer.txt")).read().splitlines()
pat = re.compile(r"^SHIMMER (?P<name>\S+) mean (?P<mean>[\d.]+) hot (?P<hot>[\d.]+) d2 (?P<d2>[\d.]+) hot2 (?P<hot2>[\d.]+) .*? "
                 r"rel5 (?P<rel5>[\d.]+) rel10 (?P<rel10>[\d.]+) dark (?P<dark>[\d.]+) .*?\| (?P<desc>.*)$")
epat = re.compile(r"^EDIT (?P<name>\S+) .*?before (?P<b>[\d.]+) final (?P<f>[\d.]+) -> right after (?P<r>\S+) frames \((?P<s>[-\d.]+) s at (?P<ms>\d+) ms")
R, E, order = {}, {}, []
for ln in txt:
    m = pat.match(ln)
    if m:
        parts = m["name"].split("_"); si = next(i for i, q in enumerate(parts) if q in ("16deg", "noon"))
        pose, sun, arm, cond = "_".join(parts[:si]), parts[si], "_".join(parts[si + 1:-1]), parts[-1]
        R[(pose, sun, arm, cond)] = {k: float(m[k]) for k in ("mean", "hot", "d2", "hot2", "rel5", "rel10", "dark")}
        if (pose, sun) not in order: order.append((pose, sun))
    e = epat.match(ln)
    if e:
        parts = e["name"].split("_"); si = next(i for i, q in enumerate(parts) if q in ("16deg", "noon"))
        E[("_".join(parts[:si]), parts[si], "_".join(parts[si + 1:-1]))] = dict(b=float(e["b"]), f=float(e["f"]), r=e["r"], s=float(e["s"]), ms=int(e["ms"]))
    elif ln.startswith("EDIT "):
        print(ln)
rep = []
def P(s=""): rep.append(s); print(s)
OFF, ON = "play", "settle1"
P(f"task 270b: sky fill settles, OFF (play, -skyfillsettle 0) vs ON (settle1); run {os.path.basename(src.rstrip('/'))}")
P("rel5 / rel10 = % of DARK pixels (luma 6-64 of 255 four frames back) whose luma changed > 5 % / > 10 % over 4 frames (270's relative shade metric)")
P("")
P(f"{'pose':11s} {'sun':5s} {'cond':5s} | {'mean|dL| off -> on':20s} | {'%px>24':14s} | {'d2':13s} | {'rel5 %':16s} | {'rel10 %':16s} | dark %")
agg = {}
for ps in order:
    for cond in ("still", "clock", "walk"):
        a, b = R.get(ps + (OFF, cond)), R.get(ps + (ON, cond))
        if not a or not b: continue
        def ch(x, y): return f"{(y - x) / x * 100:+.0f}%" if x > 0 else "  --"
        P(f"{ps[0]:11s} {ps[1]:5s} {cond:5s} | {a['mean']:.3f} -> {b['mean']:.3f} {ch(a['mean'], b['mean']):5s} | {a['hot']:.3f} -> {b['hot']:.3f} | "
          f"{a['d2']:.2f} -> {b['d2']:.2f} | {a['rel5']:5.2f} -> {b['rel5']:5.2f} {ch(a['rel5'], b['rel5']):5s} | {a['rel10']:5.2f} -> {b['rel10']:5.2f} {ch(a['rel10'], b['rel10']):5s} | {a['dark']:.1f}")
        for k in ("mean", "rel5", "rel10"):
            agg.setdefault((cond, k), [0.0, 0.0]); agg[(cond, k)][0] += a[k]; agg[(cond, k)][1] += b[k]
P("")
for (cond, k), (x, y) in sorted(agg.items()):
    P(f"sum over poses x suns, {cond:5s} {k:5s}: off {x:.3f} on {y:.3f} ({(y - x) / x * 100 if x else 0:+.0f} %)")
P("")
P("EDIT (dig 1 voxel 0.1 m above a shaded up face; frames until the face's 25 px box stays within tol of its final luma for 10 frames)")
for k, e in sorted(E.items()):
    P(f"  {k[0]} {k[1]} {k[2]:8s}: before {e['b']:.1f} final {e['f']:.1f} -> right after {e['r']} frames = {e['s']:.2f} s at {e['ms']} ms/frame")
for ln in txt:
    if ln.startswith("mem at the end") or "[stream]" in ln: P(ln.strip())
open(os.path.join(out, "shimmer270b.txt"), "w").write("\n".join(rep) + "\n")
shutil.copy2(os.path.join(src, "shimmer.txt"), os.path.join(out, "shimmer_raw.txt"))

# ---- images ----
for f in os.listdir(src):
    if f.endswith((".png", ".jpg")): shutil.copy2(os.path.join(src, f), os.path.join(out, f))
def lab(dr, x, y, t):
    dr.rectangle([x, y, x + 7 * len(t) + 10, y + 16], fill=(0, 0, 0)); dr.text((x + 5, y + 2), t, fill=(255, 204, 85))
w, h = 960, 540
for ps in order:
    for cond in ("still", "clock", "walk"):
        fa, fb = f"{ps[0]}_{ps[1]}_{OFF}_{cond}_heat.png", f"{ps[0]}_{ps[1]}_{ON}_{cond}_heat.png"
        if not (os.path.exists(os.path.join(out, fa)) and os.path.exists(os.path.join(out, fb))): continue
        sheet = Image.new("RGB", (2 * w, h), (17, 17, 17)); dr = ImageDraw.Draw(sheet)
        for i, (t, fn, arm) in enumerate([("settle OFF (today)", fa, OFF), ("settle ON", fb, ON)]):
            sheet.paste(Image.open(os.path.join(out, fn)).convert("RGB").resize((w, h)), (i * w, 0))
            r = R.get(ps + (arm, cond))
            lab(dr, i * w, 0, f"{ps[0]} {ps[1]} {cond}: {t}  mean |dL| {r['mean']:.2f}, rel5 {r['rel5']:.1f} %, rel10 {r['rel10']:.1f} %" if r else t)
        sheet.save(os.path.join(out, f"pair_{ps[0]}_{ps[1]}_{cond}.png"))
S = []
for ps in order:
    g = f"{ps[0]} {ps[1]}"
    for arm, t in ((OFF, "OFF"), (ON, "ON")):
        fr = f"{ps[0]}_{ps[1]}_{arm}_ref.jpg"
        if os.path.exists(os.path.join(out, fr)):
            S.append(dict(g=g, name=f"{g} settle {t}: frame", file=fr, caption=f"first frame of the still burst, settle {t}: flip OFF/ON (the two should look the same)"))
    for arm, t in ((OFF, "OFF"), (ON, "ON")):
        for k in range(4):
            fn = f"{ps[0]}_{ps[1]}_{arm}_still_f{k}.png"
            if os.path.exists(os.path.join(out, fn)):
                S.append(dict(g=g, name=f"{g} settle {t} still frame {k}", file=fn, caption=f"consecutive frames, camera still, clock paused, settle {t}: flip 0-3 to see the shade breathe (OFF) or hold (ON)"))
    for cond in ("still", "clock", "walk"):
        for arm, t in ((OFF, "OFF"), (ON, "ON")):
            fn = f"{ps[0]}_{ps[1]}_{arm}_{cond}_heat.png"; r = R.get(ps + (arm, cond))
            if os.path.exists(os.path.join(out, fn)) and r:
                S.append(dict(g=g, name=f"{g} {cond} settle {t} HEAT", file=fn,
                              caption=f"per-pixel mean |dL| (black -> red -> yellow at 12/255) over the darkened frame; mean {r['mean']:.2f}, rel5 {r['rel5']:.1f} %, rel10 {r['rel10']:.1f} %"))
    for arm, t in ((OFF, "OFF"), (ON, "ON")):
        for k in (9, 12, 20, 40, 99):
            fn = f"{ps[0]}_{ps[1]}_{arm}_edit_f{k}.png"
            if os.path.exists(os.path.join(out, fn)):
                S.append(dict(g=g, name=f"{g} EDIT settle {t} frame {k}", file=fn,
                              caption=f"dig at frame 10 (9 = the voxel still there, 99 = settled); the dug face is at the probe box -- settle {t}"))
html = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "shimmer270.py")).read()
html = html[html.index('html = """') + 10: html.index('""".replace("__S__"')]
html = html.replace("Task 270: shimmer diagnosis", "Task 270b: sky fill settles").replace("__S__", json.dumps(S))
open(os.path.join(out, "viewer.html"), "w").write(html)
print(f"{len(R)} cases, {len(E)} edits, {len(S)} viewer images -> {out}")
