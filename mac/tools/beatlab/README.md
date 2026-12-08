# beatlab

An offline lab for Emberlight's beat tracker. It runs an audio file through the **same beat-tracking code the app
uses** (`src/Emberlight.Core/Audio/`, shared with the Windows version, referenced as a project), so what it prints is what the app
would do with that music. Use it to tune the tracker against real tracks instead of only synthetic clicks.

Not part of `Emberlight.Mac.sln` and nothing in the app depends on it. Plain `net10.0`; no NuGet. macOS only for
non-WAV input (it uses the system's `afconvert`); a 16-bit WAV works anywhere.

## Run

    dotnet run --project mac/tools/beatlab -c Release -- "/path/to/song.m4a" --expect 128

Any format macOS can decode works (m4a, mp3, aiff, flac...). Options (also `--help`):

| option | meaning | default |
|---|---|---|
| `--from <s>` / `--to <s>` | analyse only this part of the track | whole file |
| `--every <s>` / `--verbose` | print a line every N seconds / every second | 15 |
| `--expect <bpm>` | the tempo you believe is right; the summary says how often the tracker agrees (within 3 BPM, half and double count) | none |
| `--bands` | print each band's autocorrelation at 0.5, 1, 1.5, 2, 3 and 4 beats of `--expect` for the 15 s before each line: which band carries the beat? Needs `--expect` | off |
| `--beats <file>` | write the predicted beat times (the moments slides would advance on) as JSON for `tools/pycompare` to score; add `--halve 1000` for every beat | off |
| `--halve <bpm>` `--window <s>` `--lock <c>` `--release <c>` `--lead-ms <ms>` | the app's Beat settings | the app's defaults |

## Output

One line per interval, as the tracker would see the last 15 s at that point:

    120.0s   127.0 BPM  conf 0.29  phase 0.65  LOCK  127(0.29)  85(0.19)  171(0.16)

- the tracked tempo, the confidence (how strongly the band-equalised, smoothed onset signal repeats at it), the phase
  confidence, whether the tracker is locked (the app would follow the beat rather than the fallback timer), and the top
  tempo candidates with their scores (the same numbers as the `I` overlay and the `N` graphs);
- a summary: confidence p10 / median / p90 / max, % of lines locked, the most common tempo, and agreement with
  `--expect`.

Read the **candidates** when a tempo is wrong: a rival candidate with a score near the winner's (85 against 127, say)
usually means a syncopated pattern (here 3+3+2 hi-hats) is competing with the real pulse.

## Tuning loop

1. Run it on a few tracks you know the tempo of (`--expect`), on a section where it goes wrong (`--from/--to`,
   `--verbose`), and with `--bands` to see which bands repeat at the beat.
2. Change `src/Emberlight.Core/Audio/BeatTracker.cs` / `OnsetEnvelope.cs` (generic Core changes land on `main` first), run again (the tool rebuilds Core).
3. Run `dotnet run --project tests/Emberlight.Tests` (the beat tests live there now) so the synthetic tests still hold.

Findings so far are in `mac/CLAUDE.md` ("Beat sync"). Files can be long: a 6-minute track takes about a second.
