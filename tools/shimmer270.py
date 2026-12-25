#!/usr/bin/env python3
"""tools/shimmer270.py <ShimmerDemo run dir> [more run dirs] <out dir> -- task 270: read shimmer.txt (Playground -shimmerdemo), print
the per-case table and the ranking of switches by their share of play's flicker, copy the images to <out dir>, build
contact sheets (one per pose/sun: heat of every arm, still camera) and a full-size viewer.html (left/right = image,
up/down = jump a group, Z = fit | 100 %). Writes <out dir>/shimmer270.txt."""
import sys, os, re, json, shutil
from collections import defaultdict
from PIL import Image, ImageDraw

*srcs, out = sys.argv[1:]
src = srcs[-1]
os.makedirs(out, exist_ok=True)
R = {}
order_arms, order_ps, lines = [], [], []
pat = re.compile(r"^SHIMMER (?P<name>\S+) mean (?P<mean>[\d.]+) hot (?P<hot>[\d.]+)(?: d2 (?P<d2>[\d.]+) hot2 (?P<hot2>[\d.]+))? "
                 r"thirds (?P<t0>[\d.]+)/(?P<t1>[\d.]+)/(?P<t2>[\d.]+) maxpair (?P<maxpair>[\d.]+) pairs (?P<pairs>\d+) failed (?P<failed>\d+) "
                 r"ooo \d+ (?P<rows>rows .*?) clock (?P<clock>\S+) \| (?P<desc>.*)$")
for sd in srcs:   # a later run's case replaces an earlier one's
    ls = open(os.path.join(sd, "shimmer.txt")).read().splitlines()
    lines += [f"[{os.path.basename(sd.rstrip('/'))}] " + l for l in ls if not l.startswith("SHIMMER ")]
    for ln in ls:
        m = pat.match(ln)
        if not m: continue
        parts = m["name"].split("_")
        cond = parts[-1]
        si = next(i for i, q in enumerate(parts) if q in ("16deg", "noon"))
        pose, sun, arm = "_".join(parts[:si]), parts[si], "_".join(parts[si + 1:-1])
        R[(pose, sun, arm, cond)] = dict(mean=float(m["mean"]), hot=float(m["hot"]), d2=float(m["d2"]) if m["d2"] else None,
                                         hot2=float(m["hot2"]) if m["hot2"] else None, thirds=(float(m["t0"]), float(m["t1"]), float(m["t2"])),
                                         maxpair=float(m["maxpair"]), pairs=int(m["pairs"]), failed=int(m["failed"]), rows=m["rows"],
                                         desc=m["desc"], run=os.path.basename(sd.rstrip("/")))
        if arm not in order_arms: order_arms.append(arm)
        if (pose, sun) not in order_ps: order_ps.append((pose, sun))
conds = [c for c in ["still", "clock", "walk", "flip"] if any(k[3] == c for k in R)]
def metric(r, cond, base=None):
    """still: mean |dL| (frame to frame); clock / walk / flip: d2 (second difference) when this case AND the play
    case it is compared with both have it (run 2), else |dL| for both (never one metric against the other)."""
    if cond != "still" and r.get("d2") is not None and (base is None or base.get("d2") is not None): return r["d2"], r["hot2"], "d2"
    return r["mean"], r["hot"], "dL"
rep = []
def P(s=""): rep.append(s); print(s)

P(f"task 270 shimmer: {', '.join(srcs)}")
for ln in lines:
    if "SHIMMER DEMO" in ln or "readback check" in ln or "[stream]" in ln or "] == " in ln or "town:" in ln or "mem at" in ln or "settle play" in ln or "  flip " in ln:
        P("  " + ln[:300])
P()
P("still: mean |dL| (0-255 luma, frame to frame, 960x540 grid) / % px > 24. clock / walk / flip: d2 = mean |L(t) - 2L(t-1) + L(t-2)|")
P("(smooth change ~0, A-B-A flicker 2x its amplitude) / % px d2 > 24, where the run had it, else |dL|. Arm cells: value (change vs play)")
for cond in conds:
    P(f"\n### condition: {cond}")
    P("| pose sun | " + " | ".join(order_arms) + " |"); P("|" + "---|" * (len(order_arms) + 1))
    for ps in order_ps:
        base = R.get(ps + ("play", cond))
        cells = []
        for a in order_arms:
            r = R.get(ps + (a, cond))
            if not r: cells.append("-"); continue
            if a == "play" or not base:
                v, h, k = metric(r, cond)
                cells.append(f"{v:.2f} / {h:.2f}{'' if k == 'dL' or cond == 'still' else ' d2'}" + (f" [dL {r['mean']:.2f}]" if k == "d2" else ""))
            else:
                v, h, k = metric(r, cond, base)
                bv = metric(base, cond, r)[0]
                cells.append((f"{v:.2f} / {h:.2f} ({100 * (v - bv) / bv:+.0f}%)" if bv > 0 else f"{v:.2f} / {h:.2f}") + (" dL" if cond != "still" and k == "dL" else ""))
        P(f"| {ps[0]} {ps[1]} | " + " | ".join(cells) + " |")

P("\n### ranking: share of play's flicker each switch removes (mean over pose/sun of (play - arm) / play; same metric as above)")
RANK = {}
for cond in conds:
    rows = []
    for a in order_arms:
        if a == "play": continue
        sm, sh, n = 0.0, 0.0, 0
        for ps in order_ps:
            b, r = R.get(ps + ("play", cond)), R.get(ps + (a, cond))
            if not b or not r: continue
            bv, bh, _ = metric(b, cond, r); v, h, _ = metric(r, cond, b)
            if bv <= 0: continue
            sm += (bv - v) / bv; sh += (bh - h) / bh if bh > 0 else 0.0; n += 1
        if n: rows.append((sm / n, sh / n, a, n))
    rows.sort(reverse=True)
    RANK[cond] = rows
    if not rows: continue
    P(f"\n{cond}: | rank | switch | share of flicker removed (mean) | share of % > 24 removed | cases |"
      + ("" if cond == "still" else "  (d2 where both runs have it: j0 hard skyfill0 suncache0 native none_540; dL vs play's dL otherwise)"))
    for i, (sm, sh, a, n) in enumerate(rows):
        P(f"  | {i + 1} | {a} | {100 * sm:+.0f} % | {100 * sh:+.0f} % | {n} |")
P("\nrows per case (play): the dyn rows each burst ran at")
for ps in order_ps:
    for cond in conds:
        r = R.get(ps + ("play", cond))
        if r: P(f"  {ps[0]} {ps[1]} {cond}: {r['rows'][:200]}")
P("\nthirds (top / middle / bottom of frame, mean |dL|), still, play:")
for ps in order_ps:
    r = R.get(ps + ("play", "still"))
    if r: P(f"  {ps[0]} {ps[1]}: {r['thirds'][0]:.2f} / {r['thirds'][1]:.2f} / {r['thirds'][2]:.2f}")
open(os.path.join(out, "shimmer270.txt"), "w").write("\n".join(rep) + "\n")

# ---- images ----
for sd in srcs:
    for f in os.listdir(sd):
        if f.endswith((".png", ".jpg")): shutil.copy2(os.path.join(sd, f), os.path.join(out, f))
    shutil.copy2(os.path.join(sd, "shimmer.txt"), os.path.join(out, f"shimmer_raw_{os.path.basename(sd.rstrip('/'))}.txt"))
def lab(dr, x, y, t):
    dr.rectangle([x, y, x + 7 * len(t) + 10, y + 16], fill=(0, 0, 0)); dr.text((x + 5, y + 2), t, fill=(255, 204, 85))
w, h = 480, 270
for ps in order_ps:
    for cond in conds:
        def hf(a):   # clock / walk / flip: the second-difference heat when the run wrote one
            f2 = f"{ps[0]}_{ps[1]}_{a}_{cond}_heat2.png"
            return f2 if cond != "still" and os.path.exists(os.path.join(out, f2)) else f"{ps[0]}_{ps[1]}_{a}_{cond}_heat.png"
        arms = [a for a in order_arms if os.path.exists(os.path.join(out, hf(a)))]
        if not arms: continue
        cols = 4; rows_n = (len(arms) + 1 + cols - 1) // cols
        sheet = Image.new("RGB", (cols * w, rows_n * h), (17, 17, 17)); dr = ImageDraw.Draw(sheet)
        tiles = [("ref (play frame 0)", f"{ps[0]}_{ps[1]}_play_ref.jpg")] + [(a, hf(a)) for a in arms]
        for i, (t, fn) in enumerate(tiles):
            p = os.path.join(out, fn)
            if not os.path.exists(p): continue
            x, y = (i % cols) * w, (i // cols) * h
            sheet.paste(Image.open(p).convert("RGB").resize((w, h)), (x, y))
            r = R.get(ps + (t, cond))
            if r: mv, mh, mk = metric(r, cond)
            lab(dr, x, y, t + (f"  {mk} {mv:.2f} / {mh:.1f}%" if r else ""))
        sheet.save(os.path.join(out, f"sheet_{ps[0]}_{ps[1]}_{cond}.png"))

S = []
for ps in order_ps:
    g = f"{ps[0]} {ps[1]}"
    for k in range(4):
        fn = f"{ps[0]}_{ps[1]}_play_still_f{k}.png"
        if os.path.exists(os.path.join(out, fn)):
            S.append(dict(g=g, name=f"{g} play still frame {k}", file=fn, caption="consecutive frames, camera still, clock paused: flip frames 0-3 to see the flicker itself"))
    for cond in conds:
        for a in order_arms:
            fn = f"{ps[0]}_{ps[1]}_{a}_{cond}_heat.png"
            r = R.get(ps + (a, cond))
            fn2 = f"{ps[0]}_{ps[1]}_{a}_{cond}_heat2.png"
            if cond != "still" and r and r.get("d2") is not None and os.path.exists(os.path.join(out, fn2)):
                S.append(dict(g=g, name=f"{g} {cond} {a} FLICKER HEAT (d2)", file=fn2,
                              caption=f"per-pixel mean |L(t) - 2L(t-1) + L(t-2)| (smooth motion ~0, flicker bright; black -> red -> yellow at 12/255); d2 {r['d2']:.2f}, {r['hot2']:.2f}% > 24 -- {r['desc']}"))
            if os.path.exists(os.path.join(out, fn)):
                S.append(dict(g=g, name=f"{g} {cond} {a} HEAT", file=fn,
                              caption=f"per-pixel mean |dL| over {r['pairs'] if r else '?'} frame pairs (black -> red -> yellow at 12/255) over the darkened frame; mean {r['mean']:.2f}, {r['hot']:.2f}% > 24 -- {r['desc'] if r else ''}"))
            if cond == "still":
                fr = f"{ps[0]}_{ps[1]}_{a}_ref.jpg"
                if os.path.exists(os.path.join(out, fr)):
                    S.append(dict(g=g, name=f"{g} {a} frame", file=fr, caption=f"first frame of the still burst with switch {a} ({r['desc'] if r else ''})"))
html = """<!doctype html><html><head><meta charset="utf-8"><title>Task 270: shimmer diagnosis</title>
<style>body{margin:0;background:#111;color:#eee;font:15px -apple-system,Helvetica,sans-serif}
#bar{padding:8px 12px;background:#222}#wrap{overflow:auto;height:calc(100vh - 84px)}
img{display:block;image-rendering:pixelated}b{color:#ffcc55}#err{color:#ff6666}</style></head><body>
<div id="bar"><b id="t"></b> &nbsp; <span id="c"></span> <span id="err"></span><br>
Keys: left/right = image, up/down = previous/next pose+sun group, Z = zoom (fit width | 100 %).</div>
<div id="wrap"><img id="im"></div>
<script>
const S=__S__;
let i=0,fit=true;const im=document.getElementById('im');
im.onerror=()=>{document.getElementById('err').textContent=' MISSING FILE: '+im.getAttribute('src');};
function show(){const s=S[i];document.getElementById('err').textContent='';im.src=s.file;
document.getElementById('t').textContent=(i+1)+'/'+S.length+'  '+s.name;
document.getElementById('c').textContent=s.caption;im.style.width=fit?'100%':'auto';}
function jump(d){const g=S[i].g;let j=i;do{j=(j+d+S.length)%S.length;}while(S[j].g==g&&j!=i);
if(d<0){const h=S[j].g;while(S[(j-1+S.length)%S.length].g==h&&j>0)j--;}i=j;}
document.onkeydown=e=>{const k=e.key.toLowerCase();
if(k=='arrowright')i=(i+1)%S.length;else if(k=='arrowleft')i=(i+S.length-1)%S.length;
else if(k=='arrowdown')jump(1);else if(k=='arrowup')jump(-1);
else if(k=='z')fit=!fit;show();};show();
</script></body></html>
""".replace("__S__", json.dumps(S))
open(os.path.join(out, "viewer.html"), "w").write(html)
print(f"{len(R)} cases, {len(S)} viewer images -> {out}")
