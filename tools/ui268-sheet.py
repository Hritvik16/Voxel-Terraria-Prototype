#!/usr/bin/env python3
"""Task 268: before/after sheet + full-size flip viewer from Screenshots/268/{before,after}.
Usage: python3 -I tools/ui268-sheet.py Screenshots/268"""
import json, os, sys
from PIL import Image, ImageDraw, ImageFont

root = sys.argv[1]
STATES = [("01_start", "session start"), ("02_play", "playing"), ("03_pickup", "after a dig"),
          ("04_f1_line", "F1 level 1"), ("05_f1_full", "F1 full"), ("06_f6_settings", "F6 settings"),
          ("07_e_inventory", "E inventory"), ("08_f7_playtest", "F7 playtest"), ("09_f2_help", "F2 controls"),
          ("10_climbing", "climbing"), ("11_underwater", "under water"), ("12_low_health", "low health"),
          ("13_720p_play", "720p playing"), ("14_720p_settings", "720p settings"), ("15_720p_help", "720p controls"),
          ("16_o_devmap", "O dev map")]
W, H, G, HEAD = 640, 360, 8, 28
try:
    font = ImageFont.truetype("/System/Library/Fonts/Helvetica.ttc", 18)
except OSError:
    font = ImageFont.load_default()
sheet = Image.new("RGB", (W * 2 + G, len(STATES) * (H + HEAD + G)), (20, 22, 28))
d = ImageDraw.Draw(sheet)
for i, (n, label) in enumerate(STATES):
    y = i * (H + HEAD + G)
    for side, arm in enumerate(("before", "after")):
        x = side * (W + G)
        d.text((x + 6, y + 5), f"{label}  --  {arm.upper()}", fill=(255, 196, 71), font=font)
        sheet.paste(Image.open(f"{root}/{arm}/{n}.png").convert("RGB").resize((W, H), Image.LANCZOS), (x, y + HEAD))
sheet.save(f"{root}/ui268_before_after.png")
html = """<!doctype html><meta charset="utf-8"><title>268 UI before / after</title>
<style>body{margin:0;background:#111;color:#eee;font:14px sans-serif}#bar{padding:8px}img{display:block;max-width:100%}
img.z{max-width:none}button{margin:2px;padding:4px 8px}button.on{background:#ffc247}</style>
<div id="bar"><b id="t"></b> &nbsp; left/right: state &nbsp; space or click: before/after &nbsp; Z: full size<div id="s"></div></div><img id="i">
<script>const S=__STATES__;let k=0,after=true;const i=document.getElementById('i'),t=document.getElementById('t'),s=document.getElementById('s');
S.forEach((e,n)=>{const b=document.createElement('button');b.textContent=e[1];b.onclick=()=>{k=n;show()};s.appendChild(b)});
function show(){const a=after?'after':'before';i.src=a+'/'+S[k][0]+'.png';t.textContent=S[k][1]+' -- '+a.toUpperCase();
[...s.children].forEach((b,n)=>b.className=n==k?'on':'')}
i.onclick=()=>{after=!after;show()};onkeydown=e=>{if(e.key=='ArrowRight')k=(k+1)%S.length;else if(e.key=='ArrowLeft')k=(k+S.length-1)%S.length;
else if(e.key==' '){after=!after;e.preventDefault()}else if(e.key=='z'||e.key=='Z')i.classList.toggle('z');else return;show()};show();</script>
""".replace("__STATES__", json.dumps(STATES))
open(f"{root}/viewer.html", "w").write(html)
print(f"{root}/ui268_before_after.png {sheet.size}; {root}/viewer.html")
