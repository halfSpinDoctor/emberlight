"""Writes madmom (offline RNN + DBN) reference beats for every audio file in a folder, as refs/<name>.json in the
format score_ours.py reads. usage: python make_refs.py <folder> [out folder]"""
import json, os, sys
sys.path.insert(0, os.path.dirname(__file__))
from compare import reference_beats
src = sys.argv[1]; out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "refs")
os.makedirs(out, exist_ok=True)
for f in sorted(os.listdir(src)):
    if not f.lower().endswith(".wav"): continue
    dst = os.path.join(out, os.path.splitext(f)[0] + ".json")
    if os.path.exists(dst): continue
    beats = reference_beats(os.path.join(src, f))
    json.dump({"reference": {"beats": beats}}, open(dst, "w"))
    print(f, len(beats), flush=True)
