# pycompare

Runs real-time-capable Python beat trackers over an audio file and prints their tempo over time, to compare with
Emberlight's own tracker (`mac/tools/beatlab`). Only **causal** trackers are included, since Emberlight's runs live:
**aubio** and **BeatNet** (online mode, particle filter). Offline-only ones (librosa, madmom's DBN, Beat This!) are left out on purpose.

Not part of the solution; nothing in the app depends on it.

## Set up

BeatNet pulls in madmom, torch and PyAudio and wants an older Python than the system's 3.14/3.15, so use a conda env.
The plain `pip install` route fails in three places (found 2026-12-02), hence the extra steps:

    conda create -n beatcmp python=3.10 -y
    conda install -n beatcmp -c conda-forge portaudio -y        # no conda-forge aubio or pyaudio package exists
    P=$(conda info --base)/envs/beatcmp
    conda run -n beatcmp pip install "numpy<2" cython "setuptools<81" wheel      # setuptools 81+ drops pkg_resources (madmom needs it)
    # aubio's C extension doesn't compile with current clang unless this warning is downgraded
    CFLAGS="-I$P/include -Wno-incompatible-function-pointer-types" LDFLAGS="-L$P/lib" \
        conda run -n beatcmp pip install --no-build-isolation aubio pyaudio librosa torch
    # madmom 0.16.1 on PyPI doesn't import on Python 3.10; the GitHub master does
    CFLAGS="-Wno-incompatible-function-pointer-types" conda run -n beatcmp pip install --no-build-isolation --no-deps \
        "git+https://github.com/CPJKU/madmom.git"
    conda run -n beatcmp pip install --no-build-isolation --no-deps BeatNet
    conda run -n beatcmp pip install "numpy<2" scipy mido      # keep numpy below 2

Check: `conda run -n beatcmp python -c "import aubio, madmom; from BeatNet.BeatNet import BeatNet"`.

## Run

    conda activate beatcmp
    python mac/tools/pycompare/compare.py "/path/to/song.m4a" --expect 127
    python mac/tools/pycompare/compare.py song.m4a --from 30 --to 120 --every 5 --only beatnet --json beats.json

Input is converted with macOS `afconvert` (any format macOS decodes). Output is one line per interval per tracker, the
tempo derived from the beats that tracker had reported (median inter-beat interval over the last 15 s, the same for
every tracker), plus a summary: first beat time, interval spread, and how often it agrees with `--expect`.
Run `beatlab` with the same `--expect` on the same file to compare.

## Scoring beat positions

Tempo agreement says nothing about whether beats land on the beat, so `compare.py` also scores beat *times*. With no
ground-truth annotations it uses **madmom's offline RNN + DBN tracker** as the yardstick (it reads the whole file; steady
electronic music is its best case, but it is a reference, not truth) and `mir_eval` for the standard metrics: F-measure
and Cemgil (70 ms windows), CMLt (longest correct run) and AMLt (also accepts half/double tempo and off-beat). It also
prints each tracker's median timing offset against the nearest reference beat (positive = late). Beats before `--skip`
(default 15 s) are ignored for every tracker. Needs `pip install mir_eval` in the env.

To include Emberlight's tracker, export its beats first (`--halve 1000` so it reports every beat, not every second one):

    dotnet run --project mac/tools/beatlab -c Release -- song.m4a --halve 1000 --beats ours.json
    python mac/tools/pycompare/compare.py song.m4a --expect 127 --ours ours.json

`--no-score` skips this (and the reference run). The first result is in `mac/CLAUDE.md`.

## Notes
- aubio reports only some beats (20 of ~90 on a clean 124 BPM test loop) but its own running tempo estimate is right, so
  the summary scores that estimate separately. BeatNet reported 72 beats and 125.0 BPM on the same loop.
- BeatNet takes about a third of real time on this Mac (CPU); aubio is instant.
