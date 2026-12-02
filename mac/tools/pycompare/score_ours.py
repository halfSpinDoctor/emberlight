"""Scores `beatlab --beats` output against a reference in a compare.py --json file (its "reference" entry), fast, for tuning.
usage: python score_ours.py ours.json compare_all.json
Prints F-measure and CMLt from 15 s on, "tempo" (share of seconds where our local tempo is within 4% of the reference's,
half/double ok - judges tempo-following apart from beat phase) and F-measure per 30 s of the track."""
import json, sys, numpy as np, mir_eval
ref = np.array(json.load(open(sys.argv[2]))["reference"]["beats"])
ours = np.array(json.load(open(sys.argv[1]))["ours"]["beats"])
def f(t0, t1):
    r = ref[(ref >= t0) & (ref < t1)]; b = ours[(ours >= t0) & (ours < t1)]
    return mir_eval.beat.f_measure(r, b) if len(r) > 3 and len(b) > 1 else float("nan")
end = ref[-1]
full = mir_eval.beat.f_measure(ref[ref >= 15], ours[ours >= 15])
cml = mir_eval.beat.continuity(ref[ref >= 15], ours[ours >= 15])[1]
def local(beats, t):
    i = np.searchsorted(beats, t)
    w = beats[max(0, i - 4): i + 4]
    return 60 / np.median(np.diff(w)) if len(w) >= 4 else np.nan
ts = np.arange(15, end, 1.0)
agree = [min(abs(local(ours, t) / local(ref, t) / f - 1) for f in (0.5, 1, 2)) < 0.04 for t in ts]
tempo_ok = np.mean([a for a, t in zip(agree, ts) if not np.isnan(local(ours, t)) and not np.isnan(local(ref, t))])
segs = " ".join(f"{f(t, t+30):.2f}" for t in np.arange(0, end - 10, 30))
print(f"F {full:.3f} CMLt {cml:.3f} tempo {tempo_ok:.3f} | per 30 s: {segs}")
