#!/usr/bin/env python3
"""tools/playtest267-sheet.py <dir> -- task 267: contact sheet (playtest267_sheet.png, 4 across, labelled) and a
full-size viewer.html (left/right = image, Z = fit width | 100 %) of the -playtestdemo stills in <dir>."""
import sys, os, glob, json
from PIL import Image, ImageDraw

d = sys.argv[1]
CAP = {
    "menu": "the Playtest menu (F7) open over the yard: GO TO rows with distances, TEST YARD, PLAYER, CLOCK, FEATURES",
    "yard_front": "test yard, front: the dig cubes softest to hardest (one per pick tier), the 6 m wall with torches, the sand pile",
    "yard_above": "test yard from above: pad, grapple pillar, climbing wall, dig-cube row, lava | water tray, water pool, sand pile",
    "yard_night": "test yard at midnight: the wall's torches lighting it (torch flood)",
    "arrive_card": "arrival with the hint card (bottom centre): what to try here and which keys",
}
files = sorted(glob.glob(os.path.join(d, "*.png")))
files = [f for f in files if not os.path.basename(f).startswith("playtest267_sheet")]
order = ["menu", "yard_front", "yard_above", "yard_night", "arrive_card"]
def key(f):
    n = os.path.splitext(os.path.basename(f))[0]
    return (order.index(n), n) if n in order else (len(order), n)
files.sort(key=key)
S = []
for f in files:
    n = os.path.splitext(os.path.basename(f))[0]
    cap = CAP.get(n) or ("station arrival, midday, sun behind the camera: " + n.split("_", 2)[-1] + " -- the subject should be in the middle of the frame")
    S.append({"name": n, "caption": cap, "file": os.path.basename(f)})

w, h, cols = 480, 270, 4
rows = (len(S) + cols - 1) // cols
sheet = Image.new("RGB", (cols * w, rows * h), (17, 17, 17))
dr = ImageDraw.Draw(sheet)
for i, s in enumerate(S):
    im = Image.open(os.path.join(d, s["file"])).convert("RGB").resize((w, h))
    x, y = (i % cols) * w, (i // cols) * h
    sheet.paste(im, (x, y))
    dr.rectangle([x, y, x + 8 * len(s["name"]) + 10, y + 18], fill=(0, 0, 0))
    dr.text((x + 5, y + 3), s["name"], fill=(255, 204, 85))
sheet.save(os.path.join(d, "playtest267_sheet.png"))

html = """<!doctype html><html><head><meta charset="utf-8"><title>Task 267: Playtest hub</title>
<style>body{margin:0;background:#111;color:#eee;font:15px -apple-system,Helvetica,sans-serif}
#bar{padding:8px 12px;background:#222}#wrap{overflow:auto;height:calc(100vh - 84px)}
img{display:block;image-rendering:pixelated}b{color:#ffcc55}#err{color:#ff6666}</style></head><body>
<div id="bar"><b id="t"></b> &nbsp; <span id="c"></span> <span id="err"></span><br>
Keys: left/right = image, Z = zoom (fit width | 100 %).</div>
<div id="wrap"><img id="im"></div>
<script>
const S=__S__;
let i=0,fit=true;const im=document.getElementById('im');
im.onerror=()=>{document.getElementById('err').textContent=' MISSING FILE: '+im.getAttribute('src');};
function show(){const s=S[i];document.getElementById('err').textContent='';im.src=s.file;
document.getElementById('t').textContent=(i+1)+'/'+S.length+'  '+s.name;
document.getElementById('c').textContent=s.caption;im.style.width=fit?'100%':'auto';}
document.onkeydown=e=>{const k=e.key.toLowerCase();
if(k=='arrowright')i=(i+1)%S.length;else if(k=='arrowleft')i=(i+S.length-1)%S.length;
else if(k=='z')fit=!fit;show();};show();
</script></body></html>
""".replace("__S__", json.dumps(S))
open(os.path.join(d, "viewer.html"), "w").write(html)
print(f"{len(S)} images -> playtest267_sheet.png, viewer.html")
