"""Builds tempo-change test tracks from the EDM set: the first 70 s of A, then B from its beat nearest 30 s, optionally
time-stretched (ffmpeg atempo), cut on a beat. Writes <out>/<name>.wav and refs-out/<name>.json with the madmom reference
beats of both parts joined and "cut" (the join time) and "bpm_after". Needs refs from make_refs.py first.
usage: python make_changes.py <edm folder> <out folder> <refs-out folder>"""
import json, os, subprocess, sys, numpy as np, soundfile as sf
src, out, rout = sys.argv[1:4]
refs = os.path.join(os.path.dirname(__file__), "refs")
os.makedirs(out, exist_ok=True); os.makedirs(rout, exist_ok=True)
PAIRS = [  # A, B, stretch of B
    ("obsidian sc", "shining eyes sc", 1.0), ("Bloom minimal tribal", "deep end sc", 1.0),
    ("crytalized sc", "Broken Arrows sc", 1.0), ("Broken Arrows sc", "place of paths sc", 1.0),
    ("Regarde-moi Couler Watch Me Move eqd", "obsidian sc", 1.10), ("shining eyes sc", "Heart is healing prog house", 0.90),
    ("deep end sc", "De nouveau sur la route on the road again sc", 1.15), ("coastlines sc", "Forbidden Temple", 1.20),
    ("see my love", "crytalized sc", 0.85), ("place of paths sc", "Flew id Motion", 1.0),
]
def beats(n): return np.array(json.load(open(f"{refs}/{n}.json"))["reference"]["beats"])
for a, b, st in PAIRS:
    ya, sr = sf.read(f"{src}/{a}.wav"); bb = beats(a)
    ta = bb[bb <= 70][-1]
    yb_path = "/tmp/_stretch.wav"
    subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", f"{src}/{b}.wav", "-ar", str(sr), "-filter:a", f"atempo={st}", yb_path], check=True)
    yb, sr2 = sf.read(yb_path); assert sr == sr2
    bbeats = beats(b) / st
    tb = bbeats[bbeats >= 30][0]
    y = np.concatenate([ya[: int(round(ta * sr))], yb[int(round(tb * sr)):]])
    name = f"{a[:12].strip()} to {b[:12].strip()} x{st}".replace(" ", "_")
    sf.write(f"{out}/{name}.wav", y, sr, subtype="PCM_16")
    after = bbeats[bbeats >= tb] - tb + ta
    ref = np.concatenate([bb[bb <= ta], after[1:]])
    bpm_b = 60 / np.median(np.diff(bbeats))
    json.dump({"reference": {"beats": ref.tolist()}, "cut": float(ta), "bpm_before": float(60 / np.median(np.diff(bb))), "bpm_after": float(bpm_b)}, open(f"{rout}/{name}.json", "w"))
    print(name, round(ta, 1), round(60 / np.median(np.diff(bb)), 1), "->", round(bpm_b, 1), flush=True)
