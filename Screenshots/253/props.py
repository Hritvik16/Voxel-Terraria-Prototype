# Task 253 (WORLD_FILL_BUDGET sec. 5 E4): solid props at -solidprops 0/1/2/3, 16 deg, counts + memory only (rule 10).
# Reads Logs/overnight/253/costsplit_p<L>.txt + player_p<L>.log (Screenshots/253/run.sh). Run: python3 -I Screenshots/253/props.py
import re, os
O = "Logs/overnight/253"
POSES = ["walk_near", "forest_eye", "props_close"]
LEVELS = ["0", "1", "2", "3"]
LEAF_RATE = 0.305   # M tier-0 steps per 1 % of screen, porous leaves (task 248, 16 deg; sec. 1b.2)

def parse(path):
    out = {}
    if not os.path.exists(path): return out
    cur = None
    for line in open(path):
        m = re.match(r"== (\S+):", line)
        if m: cur = m.group(1); out.setdefault(cur, {"rs": {}, "mat": {}, "mem": None, "shells": None}); continue
        if cur is None: continue
        r = out[cur]
        m = re.match(r"\s+(primary|sun|sky)\s+(0-10 m|10-40 m|40-82 m|82 m\+|all)\s+([\d,]+)\s+([\d.]+)%\s+([\d,]+)\s+([\d.]+)\s+\S+\s+\S+\s+(\d+)%", line)
        if m:
            r["rs"][(m.group(1), m.group(2))] = {"rays": int(m.group(3).replace(",", "")), "steps": int(m.group(5).replace(",", "")), "t0": int(m.group(7))}
            continue
        m = re.match(r"\s+(0-10 m|10-40 m|40-82 m|82 m\+|all)\s+((?:[\d.]+%\s*){10})$", line)
        if m:
            v = [float(x) for x in re.findall(r"([\d.]+)%", m.group(2))]
            r["mat"][m.group(1)] = dict(zip(["screen", "leaf", "wood", "ground", "other", "none", "porous", "solid", "solidng", "fringe"], v))
            continue
        m = re.search(r"CPU brick pool cap [\d,]+ peak ([\d,]+).*GPU body pool cap [\d,]+ peak ([\d,]+) refused (\d+).*in use ([\d,]+), sealed ([\d,]+).*peak ([\d.]+) MB", line)
        if m: r["mem"] = [float(x.replace(",", "")) for x in m.groups()]; continue
        m = re.search(r"\[shells\] fill wait.*?stored/missing/in flight:\s+(.*?)\s+total stored (\d+), missing (\d+)", line)
        if m and r["shells"] is None: r["shells"] = (m.group(1), int(m.group(2)), int(m.group(3)))
    return out

def t0(r, kinds=("primary", "sun", "sky")):
    return sum(r["rs"][(k, "all")]["steps"] * r["rs"][(k, "all")]["t0"] / 100 for k in kinds if (k, "all") in r["rs"]) / 1e6

def grep_last(lv, tag):
    p = f"{O}/player_p{lv}.log"
    if not os.path.exists(p): return "-"
    ls = [l.strip() for l in open(p) if tag in l]
    return ls[-1] if ls else f"(no {tag} line)"

def valve(lv):
    p = f"{O}/player_p{lv}.log"
    return sum(1 for l in open(p) if "[valve]" in l) if os.path.exists(p) else -1

def changed(pose, lv, thr=24):
    try:
        from PIL import Image
        import numpy as np
    except ImportError: return float("nan")
    a, b = f"Screenshots/253/{pose}_p0.png", f"Screenshots/253/{pose}_p{lv}.png"
    if not (os.path.exists(a) and os.path.exists(b)): return float("nan")
    A = np.asarray(Image.open(a).convert("RGB")).astype(int); B = np.asarray(Image.open(b).convert("RGB")).astype(int)
    if A.shape != B.shape: return float("nan")
    return 100.0 * float((np.abs(A - B).max(axis=2) > thr).mean())

R = {lv: parse(f"{O}/costsplit_p{lv}.txt") for lv in LEVELS}
print("==== sun 16 deg, -raystats 1 (32-frame GPU windows); changed % = pixels > 24/255 different from -solidprops 0 (props + their shadows + noise)")
print(f"{'pose':12} {'lvl':3} {'t0 all M':>9} {'t0 prim':>8} {'t0 sun':>7} {'t0 sky':>7} {'wood %':>7} {'ground %':>8} {'leaf %':>7} {'none %':>7} {'changed %':>9}")
for p in POSES:
    for lv in LEVELS:
        r = R[lv].get(p)
        if not r or not r["rs"]: print(f"{p:12} {lv:3} (missing)"); continue
        m = r["mat"].get("all", {})
        ch = changed(p, lv) if lv != "0" else 0.0
        print(f"{p:12} {lv:3} {t0(r):9.2f} {t0(r, ('primary',)):8.2f} {t0(r, ('sun',)):7.2f} {t0(r, ('sky',)):7.2f} {m.get('wood', 0):6.1f}% {m.get('ground', 0):7.1f}% {m.get('leaf', 0):6.1f}% {m.get('none', 0):6.1f}% {ch:8.1f}%")
    r0 = R["0"].get(p)
    for lv in LEVELS[1:]:
        r = R[lv].get(p)
        if not (r0 and r and r0["rs"] and r["rs"]): continue
        d = t0(r) - t0(r0); ch = changed(p, lv)
        rate = d / ch if ch == ch and ch > 0 else float("nan")
        print(f"{'':12} d{lv}  {d:+9.2f} M tier-0 steps ({100 * d / t0(r0):+.1f} %); per 1 % of screen changed {rate * 1e3:+.0f} k (leaf +{LEAF_RATE * 1e3:.0f} k)")
print("\n==== memory ([mem] line after each pose; peaks are cumulative over the launch's poses) and shells (stored/missing/in flight after the 60 s wait)")
print(f"{'lvl':3} {'pose':12} {'CPU peak':>9} {'GPU peak':>9} {'refused':>7} {'GPU in use':>10} {'sealed':>8} {'proc peak MB':>12}  shells")
for lv in LEVELS:
    for p in POSES:
        r = R[lv].get(p)
        if r and r["mem"]:
            m = r["mem"]; s = r["shells"]
            print(f"{lv:3} {p:12} {m[0]:9,.0f} {m[1]:9,.0f} {m[2]:7.0f} {m[3]:10,.0f} {m[4]:8,.0f} {m[5]:12.1f}  {s[0] + f'  total {s[1]}' if s else '-'}")
    print(f"{lv:3} [valve] lines: {valve(lv)};  {grep_last(lv, '[props]')[:160]}")
