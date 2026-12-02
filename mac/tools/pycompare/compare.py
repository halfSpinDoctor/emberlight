#!/usr/bin/env python3
"""Run real-time-capable Python beat trackers (aubio, BeatNet) over an audio file and print their tempo over time
in the same style as mac/tools/beatlab, so they can be compared with Emberlight's tracker.

Both trackers are causal: every beat they report was decided from audio up to that moment. For a fair comparison the
tempo shown at time T is derived the same way for every tracker, from the beats each reported up to T (median
inter-beat interval over the last WINDOW seconds); aubio's own running tempo estimate is shown too.

    python compare.py song.m4a --expect 127 [--from 30 --to 120] [--every 15] [--only aubio|beatnet] [--json out.json]

See README.md for setting up the Python environment.
"""
import argparse, json, os, shutil, statistics, subprocess, sys, tempfile, time

WINDOW = 15.0          # seconds of beats used for the derived tempo (beatlab's default window)
TOLERANCE = 3.0        # BPM; half and double the expected tempo count as agreeing (as in beatlab)


def to_wav(path, tmp):
    """16-bit mono 44.1 kHz WAV via macOS afconvert (any format macOS decodes); WAVs are used as they are."""
    if path.lower().endswith(".wav"):
        return path
    out = os.path.join(tmp, "audio.wav")
    subprocess.run(["afconvert", "-f", "WAVE", "-d", "LEI16@44100", "-c", "1", path, out], check=True)
    return out


def clip(wav, start, end, tmp):
    """Cuts [start, end) out of the WAV (the trackers then see it as a track of its own)."""
    if start == 0 and end is None:
        return wav
    import wave
    with wave.open(wav) as w:
        rate, width, ch = w.getframerate(), w.getsampwidth(), w.getnchannels()
        w.setpos(int(start * rate))
        frames = w.readframes(int(((end if end is not None else w.getnframes() / rate) - start) * rate))
    out = os.path.join(tmp, "clip.wav")
    with wave.open(out, "wb") as o:
        o.setnchannels(ch); o.setsampwidth(width); o.setframerate(rate); o.writeframes(frames)
    return out


# ---- the trackers: each returns (beat_times_seconds, extra) ----

def run_aubio(wav):
    import aubio
    hop, win = 512, 1024
    src = aubio.source(wav, 0, hop)                  # 0 = the file's own sample rate
    tempo = aubio.tempo("default", win, hop, src.samplerate)
    beats, own_bpm, n = [], [], 0
    while True:
        samples, read = src()
        if tempo(samples):
            beats.append(tempo.get_last_s())
        t = (n + read) / src.samplerate
        own_bpm.append((t, tempo.get_bpm()))         # aubio's own running estimate (0 until it has one)
        n += read
        if read < hop:
            break
    return beats, {"own_bpm": own_bpm}


def run_beatnet(wav):
    from BeatNet.BeatNet import BeatNet
    # 'online' + particle filter: BeatNet's causal mode, run on a file instead of the microphone.
    estimator = BeatNet(1, mode="online", inference_model="PF", plot=[], thread=False)
    out = estimator.process(wav)                     # rows of [time, 1 = beat | 2 = downbeat]
    return [float(t) for t, _ in out], {"downbeats": [float(t) for t, k in out if int(k) == 2]}


TRACKERS = {"aubio": run_aubio, "beatnet": run_beatnet}


def reference_beats(wav):
    """The yardstick: madmom's offline RNN + DBN tracker. It reads the whole file, so it can see the future; it is
    not ground truth, but on steady music it is far more accurate than any causal tracker."""
    from madmom.features.beats import RNNBeatProcessor, DBNBeatTrackingProcessor
    act = RNNBeatProcessor()(wav)
    return [float(b) for b in DBNBeatTrackingProcessor(fps=100)(act)]


# ---- scoring beat positions against the reference ----

def score(name, beats, ref, skip, duration):
    """Standard mir_eval beat metrics, plus the signed timing offset (a tracker's beat minus the nearest reference
    beat; positive = late). Beats before `skip` seconds are ignored for everyone: the trackers need time to settle."""
    import mir_eval, numpy as np
    b = np.array([x for x in beats if x >= skip]); r = np.array([x for x in ref if x >= skip])
    if len(b) < 4 or len(r) < 4:
        print(f"  {name:8s} too few beats to score ({len(b)})")
        return None
    f = mir_eval.beat.f_measure(r, b)
    cemgil = mir_eval.beat.cemgil(r, b)[0]
    _, cmlt, _, amlt = mir_eval.beat.continuity(r, b)
    idx = np.abs(r[None, :] - b[:, None]).argmin(axis=1)
    off = (b - r[idx]) * 1000
    half = np.median(np.diff(r)) * 500                       # beats further than half a beat from any reference beat are errors of
    near = off[np.abs(off) < half]                            # tempo or phase, not timing, so offsets are taken from the rest
    row = dict(f=f, cemgil=cemgil, cmlt=cmlt, amlt=amlt, n=len(b), nref=len(r),
               offset_med=float(np.median(near)) if len(near) else float("nan"),
               offset_sd=float(np.std(near)) if len(near) else float("nan"), kept=len(near) / len(b))
    print(f"  {name:8s} F {f:.2f}  CMLt {cmlt:.2f}  AMLt {amlt:.2f}  Cemgil {cemgil:.2f}   beats {len(b)}/{len(r)}   "
          f"offset {row['offset_med']:+.0f} ms (sd {row['offset_sd']:.0f}), {row['kept'] * 100:.0f}% within half a beat")
    return row


def segment_table(results, ref, start, duration, seg):
    """F-measure per stretch of the track plus the reference's own tempo there: shows WHERE a tracker goes wrong,
    and where the tempo changes (the reference follows it, being offline)."""
    if seg <= 0:
        return
    import mir_eval, numpy as np
    names = [n for n in results if n != "reference"]
    print(f"\nPER {seg:g} s SEGMENT: reference tempo, then F-measure per tracker (blank = too few beats to score)")
    print("  " + "from".rjust(7) + "  ref BPM  " + "  ".join(n.rjust(7) for n in names))
    t = start
    while t < start + duration - seg / 3:
        r = np.array([x for x in ref if t <= x < t + seg])
        row = ""
        for n in names:
            b = np.array([x for x in results[n]["beats"] if t <= x < t + seg])
            row += "  " + (f"{mir_eval.beat.f_measure(r, b):7.2f}" if len(r) >= 4 and len(b) >= 2 else " " * 7)
        bpm = 60 / np.median(np.diff(r)) if len(r) >= 4 else float("nan")
        print(f"  {t:6.0f}s  {bpm:7.1f} {row}")
        t += seg


# ---- reporting ----

def tempo_from_beats(beats, t):
    """Median inter-beat interval of the beats in the WINDOW seconds before t, as BPM (None if too few beats)."""
    recent = [b for b in beats if t - WINDOW <= b <= t]
    if len(recent) < 4:
        return None
    gaps = [b - a for a, b in zip(recent, recent[1:])]
    return 60.0 / statistics.median(gaps)


def agrees(bpm, expect):
    return bpm is not None and any(abs(bpm - expect * f) <= TOLERANCE * f for f in (0.5, 1, 2))


def report(name, beats, extra, duration, every, expect, elapsed):
    print(f"\n== {name}  ({len(beats)} beats, {elapsed:.1f} s to process {duration:.0f} s of audio)")
    own = dict(extra.get("own_bpm", [])) if "own_bpm" in extra else None
    own_times = [t for t, _ in extra.get("own_bpm", [])]
    derived = []
    t = every
    while t <= duration + 1e-6:
        bpm = tempo_from_beats(beats, t)
        derived.append((t, bpm))
        line = f"{t:7.1f}s  " + (f"{bpm:6.1f} BPM" if bpm else "     -    ")
        if own_times:
            i = min(range(len(own_times)), key=lambda k: abs(own_times[k] - t))
            line += f"   (aubio's own estimate: {extra['own_bpm'][i][1]:.1f})"
        print(line)
        t += every
    if beats:
        gaps = [b - a for a, b in zip(beats, beats[1:])]
        print(f"  first beat at {beats[0]:.2f} s; inter-beat interval median {statistics.median(gaps) * 1000:.0f} ms"
              f", spread (stdev) {statistics.pstdev(gaps) * 1000:.0f} ms")
    have = [(t, b) for t, b in derived if b]
    if expect and have:
        ok = [t for t, b in have if agrees(b, expect)]
        first = f"first agreeing at {ok[0]:.0f} s" if ok else "never agrees"
        print(f"  agrees with {expect:g} BPM (+-{TOLERANCE:g}, half/double ok): {len(ok)}/{len(have)} lines, {first}")
    if expect and extra.get("own_bpm"):
        times = [t for t, _ in extra["own_bpm"]]
        sampled = []
        for t, _ in derived:   # the same lines as the table above
            sampled.append(extra["own_bpm"][min(range(len(times)), key=lambda k: abs(times[k] - t))][1])
        sampled = [b for b in sampled if b > 0]
        ok = [b for b in sampled if agrees(b, expect)]
        if sampled:
            print(f"  aubio's own estimate agrees on {len(ok)}/{len(sampled)} samples (every {every:g} s); "
                  f"it reports far fewer beats than there are, so judge its tempo by this, not the beat-derived lines")
    return {"beats": beats, **{k: v for k, v in extra.items() if k != "own_bpm"}}


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("audio")
    p.add_argument("--expect", type=float, help="the tempo you believe is right")
    p.add_argument("--from", dest="start", type=float, default=0.0)
    p.add_argument("--to", dest="end", type=float)
    p.add_argument("--every", type=float, default=15.0, help="print a line every N seconds")
    p.add_argument("--only", choices=TRACKERS, help="run just one tracker")
    p.add_argument("--json", help="also write each tracker's beat times to this file")
    p.add_argument("--ours", help="beat times from `beatlab --beats FILE --halve 1000` to score alongside the others")
    p.add_argument("--no-score", action="store_true", help="skip the beat-position scoring (and the reference tracker)")
    p.add_argument("--segment", type=float, default=30.0, help="length of the per-segment table (F-measure and tempo per stretch), 0 = off")
    p.add_argument("--skip", type=float, default=15.0, help="ignore beats before this many seconds when scoring (default 15)")
    a = p.parse_args()

    results = {}
    with tempfile.TemporaryDirectory() as tmp:
        wav = clip(to_wav(a.audio, tmp), a.start, a.end, tmp)
        import wave
        with wave.open(wav) as w:
            duration = w.getnframes() / w.getframerate()
        print(f"{os.path.basename(a.audio)}: analysing {duration:.0f} s" + (f", expecting {a.expect:g} BPM" if a.expect else ""))
        for name, fn in TRACKERS.items():
            if a.only and a.only != name:
                continue
            try:
                started = time.time()
                beats, extra = fn(wav)
                results[name] = report(name, beats, extra, duration, a.every, a.expect, time.time() - started)
                # beat times are relative to the clip; shift them back to the track's own time for --json
                results[name]["beats"] = [b + a.start for b in beats]
            except ImportError as e:
                print(f"\n== {name}: not installed ({e}); see README.md", file=sys.stderr)
        ref_raw = None
        if not a.no_score and (results or a.ours):
            print("\n(running the offline reference tracker...)")
            ref_raw = reference_beats(wav)
    if not a.no_score and (results or a.ours):
        if a.ours:
            with open(a.ours) as f:
                results["ours"] = json.load(f)["ours"]
        print("\n== reference: madmom offline RNN + DBN (sees the whole file, not causal; not ground truth)")
        ref = [b + a.start for b in ref_raw]
        print(f"  {len(ref)} reference beats, median interval {statistics.median([y - x for x, y in zip(ref, ref[1:])]) * 1000:.0f} ms"
              f" = {60 / statistics.median([y - x for x, y in zip(ref, ref[1:])]):.1f} BPM")
        print(f"\nBEAT POSITIONS vs the reference (beats before {a.skip:g} s ignored; F/Cemgil use a 70 ms window, CMLt/AMLt need a steady run)")
        for name, r in results.items():
            score(name, r["beats"], ref, a.skip + a.start, duration)
        segment_table(results, ref, a.start, duration, a.segment)
        print("  offset = tracker's beat minus the nearest reference beat: a causal tracker that predicts well sits near 0,"
              " one that only reacts to onsets sits late. Ours is sampled at the predicted beat, before any --lead-ms.")
        results["reference"] = {"beats": ref}
    if a.json:
        with open(a.json, "w") as f:
            json.dump(results, f, indent=1)
        print(f"\nbeat times written to {a.json}")


if __name__ == "__main__":
    main()
