# Emberlight for macOS - notes for Claude Code

Read `PLAN.md` (this folder) first: it has the decisions, the Windows-to-Mac mapping and the phases. The root
`CLAUDE.md` still applies (license, attribution, architecture rule, behaviour decisions); this file adds the Mac
rules.

- **`mac` is pushed to GitHub as a backup copy** (user's decision, 2026-11-26; it was local-only before). It is a
  permanent separate branch: never merge it into `main`, never open a PR from it, never build releases against it
  (the release workflow only runs on `v*` tags, CI only on `main`). `main` is merged into `mac`, not the reverse.
  Push only to `origin`/`mac`, and only when the user asks.
- Work on the `mac` branch only. Everything Mac-specific stays under `mac/`; never put Mac-specific code in
  `src/Emberlight.Core`. Generic Core changes (a parameter with today's Windows value as the default) go to `main`
  first and are merged into `mac`.
- AppKit via .NET for macOS, UI built in code. No NuGet, no bundled native libraries.
- Mac conventions (Cmd, top menu bar, Trash, Finder), the Windows app's layout and command names.
- Personal build only: no signing, packaging or release workflow.
- **File commands:** the user first decided (2026-10-17) to leave them out, then asked for them on 2026-12-03, so
  **Copy To, Move To, Rename and Move to Trash are ported**, and the slideshow's Delete key (see "File operations" below),
  plus the Image menu's EXIF rotate and dropping files/folders onto the window (ported 2026-12-03, same section). Every
  file command Windows has is now on the Mac.

## AI upscaling of small slides (branch `upscale`, started 2026-12-07) - the new W8A8 models are not yet tried in the running slideshow
Pictures smaller than the display (in display pixels, `UpscalePlan.ShouldUpscale`; still images only, never GIFs, not at
actual size, not above `UpscaleMaxMegapixels` (2.5), and only when the slideshow would enlarge the picture by at least `UpscaleMinGain` (2.0x by default since 2026-12-08, the user's choice - it was 1.4; a saved settings file keeps its own value; display pixels per picture pixel, so on a HiDPI display a picture shown at "96%" in the `I` overlay, which counts points, is really enlarged 1.92x; `UpscalePlan.Evaluate` returns the reason, shown in the `I` overlay)) are upscaled 2x by Core ML Real-ESRGAN on the Neural Engine and shown instead
of the plain interpolation. Zoomed-in views just stretch that bitmap (no second upscale). The user chose the x2 model
over x4plus (5x slower, painterlier) after benchmarking with `mac/tools/coremllab`. Since 2026-12-08 the app uses its own conversion of the official
`RealESRGAN_x2plus` (BSD-3-Clause, Xintao Wang et al.) quantized to W8A8 (`mac/tools/upscalepy`), not the hujaber/huggingface one (that fp16 512 model is no longer used).
`mac/tools/upscalelab` tests Apple's VTFrameProcessor super-resolution scalers, which need macOS 26 (never run: dev Mac is on 15).
- **Upscale indicator (`Slideshow/UpscaleIndicator.cs`, `MacSettings.UpscaleIndicator`, Y toggles, on by default):** a small badge in the slideshow's lower-left corner, shown only while upscaling is on and its model is
  installed. "AI" is bright when the slide on screen is the upscale (`_showingUpscale`) and dim otherwise (not upscaled, or still pending); the pie is the queue worked off: `1 - UpscaleService.Pending / (UpscaleAhead + 1)` (the user wanted it this way round): full disc = nothing waiting, empty = the queue is at its maximum.
  The pie's outer ring turns dark red while the slide on screen is waiting for its own upscale (`_waitingForUpscale`: queued or being made, including the WaitForIt hold). Refreshed from `UpdateInfo` and the service's `Changed` event. `Emberlight --indicator-test PREFIX` renders its states to PNGs. `Emberlight --prefs-test FILE` renders the Upscaling preferences tab to a PNG (light appearance), to check its layout without opening the window. Not yet watched in a running slideshow.
- **Colour matching (`Imaging/ColourMatch.cs`, `MacSettings.UpscaleMatchColour`, on by default, Real-ESRGAN only):** Real-ESRGAN W8A8 drifts in colour (less saturated, away from yellow;
  mean colour-only dE 1.87, worst crop 4.6; half from the network, half from quantization). After the tiles are stitched, the result's 2x2 average is compared with the original and the
  broad difference (averaged over 2x2 blocks, blurred, enlarged 4x) is added back: dE 0.35 / worst 0.46, +1 dB PSNR, detail untouched, ~2% of the time. Sigma 0 (exact) looks soft and ghosted; don't "improve"
  the blur to 0. The cache key includes the setting. The app's output equals the Python prototype (`tools/upscalepy/colour_fix_proto.py`) to rounding; see README "Colour fix".
- **Model choice (Preferences > Upscaling > Model, `MacSettings.UpscaleModel`):** a dropdown with a single entry, Real-ESRGAN x2plus W8A8. **PiperSR-2x was removed 2026-12-10** (the user judged it
  didn't work well: ~3.7x faster and higher PSNR but too soft). The dropdown and the `UpscaleModel` enum stay so another model can be added later: a new enum member (the popup index is the
  enum value), its entries in `ImageUpscaler.TileShapes`/`FeatureNames` and `AppPaths.UpscaleModelName`, a popup item, and a credit line. The disk cache key includes the model. A saved
  `UpscaleModel` of 1 (old PiperSR) is reset to Real-ESRGAN by `MacSettings.Sanitize`. Leftover `PiperSR-2x-256x256.mlpackage` files in the Models folder are ignored and can be deleted. History: `tools/upscalepy/README.md` Round 4.
- **Models:** not in the repo; four fixed-shape W8A8 packages `RealESRGANx2-W8A8-<W>x<H>.mlpackage` for 256x256, 384x384, 384x256 and 256x384 in
  `~/Library/Application Support/Emberlight/Models/` (a compiled `.mlmodelc` is made beside each on first use; a missing shape is simply not used; none = the
  feature quietly does nothing). Built by `mac/tools/upscalepy` (`convert.py WxH`, then `quantize.py ... --calib 32 --bright --tag _br`).
- **Model download (2026-12-10):** Preferences > Upscaling > Model has a "Download models" button that fetches the models from the user's own server into the Models folder. The address is
  `MacSettings.ModelDownloadUrl` in mac-settings.json, **empty by default** (never hard-code it: the `mac` branch is on GitHub); with no valid URL the button says "Set a download URL…" and opens
  a dialog with a text field (`PromptForDownloadUrl`: OK validates, https only / http for localhost, saves to mac-settings.json at once; a bad address is explained and asked again; Cancel changes nothing). Once set, the button downloads. Hand edits of the file are
  picked up too (it is re-read on each click). There is no UI to change a saved URL: edit the file. The URL points to `models.json` (`ModelManifest`: name, url, sha256, size per
  zipped `.mlpackage`; made by `tools/upscalepy/make_manifest.sh`). `Imaging/ModelDownload.cs` (`ModelInstaller`, no AppKit, unit tested in `ModelDownloadTests`): files must be on the manifest's own host, only names the app wants are taken,
  SHA-256 and size are checked, unpacking is `/usr/bin/ditto -x -k` into a `.download-*` work folder inside Models, the zip must hold exactly the package folder, and only when everything checked out are old packages (and their compiled `.mlmodelc`) replaced, so a
  failure or Cancel changes nothing. The download stops when Preferences closes. A model already loaded in memory is replaced at the next launch. The hash guards against corruption, not a hacked server. Built and unit tested; the button and a real download are **not yet tried by hand**.
- **Files:** `Imaging/ImageUpscaler.cs` (`UpscalePlan.Choose` picks the shape with the least work = windows x area; `Axis` lays windows out: as few as keep >= 8 px of margin, spread evenly inside the picture; the model is ~94% of the time, ~21-50 ms per window), `Imaging/UpscaleCache.cs`
  (PNGs in `$TMPDIR/Emberlight-upscale/pid-N`, deleted at quit, orphans of crashed runs swept at start, size limit via
  `SizeBudgetLru`, default 1 GB, key = path + mtime + size), `Slideshow/UpscaleService.cs` (one worker thread, priority queue,
  `Retain` drops jobs for slides the user left), hooks in `SlideshowWindowController.DisplayCurrentAsync`/`Preload`,
  `SlideImageView.CrossfadeTo`. Pure logic is unit tested (`UpscaleTests`); the Core ML and UI parts are not.
- **Settings:** everything is in **Preferences > Upscaling** (global on/off `UpscaleEnabled`, min gain, megapixel cap, fade vs wait + their
  times, look-ahead, cache size, and the model credit with a link to github.com/xinntao/Real-ESRGAN); the Slideshow menu
  keeps three quick items (on/off, how it appears, look-ahead). Saved in mac-settings.json. The cache size is read at start-up only.
- **Modes** (`UpscaleMode`): "Show Now, Fade to Upscaled" (plain picture first, cross-fade when ready, `UpscaleFadeMs`; a cached upscale is
  shown from the start with no fade); "Wait for Upscaled" (previous slide stays up for at most `UpscaleWaitMs`, then as the fade mode). The
  user wants to compare both by eye - the fade might look distracting. (The first version had an `Off` mode; `Sanitize` turns a saved 0 into
  `UpscaleEnabled = false`.)
- **Look-ahead** (`UpscaleAhead`, default 3): how many *qualifying* slides ahead are upscaled in the
  background (`UpscalePlan.LookAhead`: slides that fail the gain/size/GIF tests are skipped and don't count; at most 100 are looked at; their
  header checks are cached per view size/settings). While the user flips quickly only the slide on screen stays queued. **Bug found 2026-12-07:** `Preload()` used to *skip* when the slide came up less than 200 ms after `Navigate()` stamped `_lastNavTicks` - which is every slide of an auto-advancing show with small pictures - and the stale-job cleanup on that path emptied the queue each slide, so nothing was ever looked ahead (`queued 0` in the overlay). Now the preload is deferred with a timer until the slide has settled (`_preloadTimer`), which also makes the ordinary decode preload run in auto-advance. The overlay refreshes on `UpscaleService.Changed`. A running cross-fade is removed
  when the next slide is set (`SlideImageView.SetImage`), otherwise it faded the old picture into the new one. How far is right is still to be found by trying (an upscale takes 0.3-1+ s; beat sync changes slides every 0.5 s).
- The `I` overlay shows the upscale state of the slide and the service's last job time, queue and cache size.
- **Speed (M4, measured 2026-12-07):** ~0.8 s per megapixel of source: 720p 1.1 s, 1080p 1.9 s, 2000x1500 1.9 s (12 windows). Batching and a second
  Neural Engine instance don't help (ANE already saturated); ANE + GPU together gains only ~13%. The model is warmed up at launch and
  when a slideshow opens (`UpscaleService.WarmUpIfEnabled`). The compact RealESRGAN-x4v3 (2.2 MB) was benchmarked too and is *not* faster: 91 ms per 256 px tile on the ANE (106 ms GPU) = 2.2 s for 720p->1440p vs 1.0 s for the x2 model, so it was dropped.
- **Speeding it up further (2026-12-07/08, details in `tools/upscalepy/README.md`):** the old model was 100% on the ANE already; `fastPrediction`/`.all` changed nothing.
  The user kept the Real-ESRGAN x2 model and asked for other input sizes and W8A8. Findings: ANE cost is flat per pixel (~640 ms/MP fp16) whatever the input
  size, so other sizes only cut waste (work per picture pixel 1.64 with 512 only -> 1.31 with the four shapes); **W8A8 is ~2x faster on the ANE (~315-340 ms/MP)**
  with ~33 dB PSNR vs fp16 on held-out family photos (the user judged the worst crops fine, slightly washed colours). Gotchas: calibrate on *bright* crops too
  (`--bright`; plain random crops clipped highlights: 27 dB mean/18 dB worst became 33/28), weights-only int8 gives no speed, `RangeDim` models run ~15x slower
  (off the ANE), an enumerated-shape W8A8 model never finished loading (ANECompilerService wedged, had to be restarted by the user), 512 W8A8 calibration doesn't
  fit a 16 GB Mac's memory. Result in the app (`--upscale-test`): 1280x720 -> 2560x1440 in ~0.55 s, 1920x1080 in ~0.8 s, 2000x1500 -> 4000x3000 in ~1.5 s.
  PiperSR-2x was found as another fast option; tried later and dropped (see Model choice).
- `Emberlight --upscale-test in.jpg out.png [runs]` runs just the upscaler, no UI (verified: same output and speed as Swift).
- **Memory leak, fixed 2026-12-21:** a slideshow left upscaling overnight grew the app to 53.5 GB (jetsam report) and froze the Mac. Cause: Core ML returns
  each prediction and its output pixel buffer autoreleased, and `UpscaleService`'s worker is a dedicated `Thread`. .NET for macOS
  (`System.Threading.Thread.EnableAutoreleasePool`) wraps a dedicated thread in a single pool that drains only when the thread exits,
  so those objects were never freed, about 1.8 MB per tile (thread-pool work items get a pool each, so `Task.Run` code is fine). Fix: an
  `NSAutoreleasePool` per tile in `ImageUpscaler.UpscaleLocked` (plus disposing the output `CVPixelBuffer`) and per job in `WorkerLoop`.
  **Rule: any new long-lived thread that calls Objective-C APIs in a loop must drain a pool per iteration.** `Emberlight --upscale-soak in.jpg [runs]`
  repeats decode + upscale + PNG cache write on such a thread and prints the physical footprint (`MemoryProbe`): before the fix 120 runs of a 1.2 MP picture
  grew 355 MB -> 3.4 GB; after, it stays at 330-470 MB (garbage-collector sawtooth).

## Archives (from `main`) - Mac front end added 2026-12-22
Core does listing, reading, unpacking, the slow-archive rule and the messages (`docs/archive-support-plan.md`, phase 4).
The Mac side: View > Archives, the status-bar Archives checkbox and Preferences > View (also Include slow archives);
`ImageIOHelpers.OpenSource` (every decoder goes through it: files by URL, archive entries from memory); Move To, Rename,
Move to Trash and the Image menu are greyed for pictures in archives; Show in Finder shows the archive; File > Open
Folder can choose an archive while Archives is on. `ArchiveStore.PictureTypes` is set to ImageIO's full list, so HEIC and
the like are unpacked from solid and compressed archives. **.NET's `ProcessExit` does not run when the Mac app quits**,
so `WillTerminate` calls `ArchiveStore.Clear()`; the empty `pid-N` folder left in `$TMPDIR` is swept by a later run.
Tried in the running app with ZIP, solid 7z and `.tar.gz` (by a temporary in-app hook, not by hand): grid, tree,
read-only refusals, Copy To, slideshow, the switch. **Not tried:** clicking the controls by hand, drag and drop, Open
With, the Open Folder panel, progress on a large slow archive, RAR (no samples).

## Fast as possible (` in the slideshow) - merged from `main` 2026-12-15
Core's `SlidePace`/`SlideshowCommand.ToggleFastMode` came with the merge; the Mac side is in `SlideshowWindowController` (`ToggleFastMode`/`StopFastMode`/`LoadTimed`,
same design as Windows' `SlideshowWindow`) plus the optional `pace` argument of `SlidePreloadCache.Preload`, so background decodes are timed too. The interval follows load + display times;
while on, preloading ignores the 200 ms settle rule and looks only ahead; a timer key or `B` leaves it, and ` again restores the old interval. AI upscaling is paused while it runs
(`SetUpscale`, shared with `U`) and restored after (also when the slideshow closes). Built and the Mac tests pass; **not yet tried in a running slideshow**.

## Beat sync (B in the slideshow) - added 2026-11-30
Slides change to the music playing on the Mac. Unit tested (the beat tests live in Core's `tests/Emberlight.Tests` since 2026-12-08). The user ran v1 on 2026-11-30: the Core Audio
tap and permission prompt work, and the BPM shows in the overlay. **The user tested the rewritten tempo/phase tracker (including the
2026-12-03 stickiness, free-running and early-switch changes) on several real tracks on 2026-12-03 and confirmed by ear that it works
well**, with the half-beat wobble after boutine's tempo switch resolving quickly enough not to matter. (The user listens on wired speakers,
mostly electronic music with the beat in snares/synths, not only the kick.) The unit tests cover the pieces, not the tuning: that
was done against real tracks with `tools/beatlab` and `tools/pycompare`.
- **Branch:** developed on a `beatdetect` branch (cut from `mac`, at the user's request), fast-forward merged into `mac` and
  deleted on 2026-12-03; work on `mac` again. Never merged into `main`.
- **Moved to Core, 2026-12-08:** the Windows version got beat sync too, and the shared logic (`Fft`, `OnsetEnvelope`, `BeatTracker`,
  `BeatAnalyzer`, `BeatDiagnostics`, `BeatEngine`, `BeatText`, `ISystemAudioSource`) now lives in `src/Emberlight.Core/Audio/` (merged
  from `main`; the Mac copies and `BeatTests` were deleted). Changes to the tracker are generic Core changes: make them on `main` first.
  The beat settings are Core's `AppSettings.Beat*` (saved in the shared `settings.json`), used directly: Mac's Preferences > Beat tab edits
  them and the slideshow uses `BeatText.OptionsFrom`/`DebugLines(snapshot, settings)`. The `Beat*` properties that `MacSettings` used to
  have were deleted, with no migration (a tuned value in an old `mac-settings.json` is just ignored).
- **Files** (`Emberlight.Mac/Audio/`): `SystemAudioTap` (Core Audio process tap, macOS 14.2+, via P/Invoke into
  CoreAudio + `objc_msgSend` for `CATapDescription` - the .NET bindings don't cover it; needs `AllowUnsafeBlocks`),
  implementing Core's `ISystemAudioSource` (it turns missing-framework errors into `InvalidOperationException`, which
  `BeatEngine.TryStart` reports as a toast). The pure logic (`Fft`, `OnsetEnvelope`, `BeatTracker`, `BeatAnalyzer`, `BeatEngine`) is in Core.
  - **Onset strength** (`OnsetEnvelope`): 1024-sample Hann frames, hop 512, six bands (30-120 ... 5000-12000 Hz),
    log(1 + 100 x magnitude) per band, positive change per band (log spectral flux). One value per ~10.7 ms; the frame
    event also hands out the six band fluxes. Their sum is the "onset strength" the silence test and the visualiser use.
  - **Tempo** (`BeatTracker.Update`, every 0.5 s over the last 5-30 s): autocorrelation of the *band-equalised* signal:
    each band's flux divided by its own spread over the window (padded by 10% of the average spread, so an empty band
    isn't blown up), the two bass bands counted double (`BandWeights`), summed, smoothed over 5 frames
    ([1,2,3,2,1]/9). A tempo scores by how strongly that repeats 1, 2 and 4 beats apart (weights 1/0.5/0.25) times a
    mild prior around 120 BPM (sigma 0.8 octave); range 60-190; the winner is then refined (parabola on the score
    *without* the prior, which otherwise drags it toward 120); a new tempo must win 3 updates in a row.
  - **Tuned on a real track** (2026-11-30, "365 (Extended Mix)", 6.4 min of house; the file is really 127.0 BPM, measured
    over 128 beats, not the 128 on its label). Adding the bands up raw read 85 BPM (2/3 of the beat, from 3+3+2
    hi-hat patterns) 40% of the time and gave confidence 0.09-0.3 in bass-heavy stretches, because broadband non-repeating
    bursts dominated the sum. Equalising + smoothing + bass weighting: tempo right in 100% of windows, confidence p10
    0.43 / median 0.71 / max 0.96 (was 0.21 / 0.62 / 0.93); still right and locked 30 dB quieter. Offline experiments (gain,
    band counts, max-over-bands, local-mean subtraction...) found smoothing the largest lever; the gain barely matters.
    Unit tests pin equalising, smoothing and refinement (each fails when that piece is removed); the 120 BPM prior is
    still untested (removing it changes nothing in the synthetic tests).
  - **Lock:** hysteresis on the confidence value: locks at `BeatLockConfidence` (default 0.10), releases below
    `BeatReleaseConfidence` (default 0.05, never above the lock value). Both are settings; the defaults were picked by
    hand, not tuned on real music. Unlocked = the fallback timer runs.
  - **Phase:** a 24-beat comb slid over a signal that counts the two bass bands 15x more than the tempo search does; the grid
  moves 60% toward each new estimate (retuned 2026-12-02, see below). Slides advance on
    predicted grid beats (every second one above the halving limit), earlier/later by `BeatLeadMs`.
  - Rewritten 2026-11-30 (v1 was onset peak-picking + interval histogram: read tempo 20-40 BPM high on syncopated
    electronic music and advanced on arbitrary hits instead of the beat).
- **Tuning tool:** `mac/tools/beatlab` runs any audio file through the app's own beat-tracking source files and prints
  tempo, confidence and lock over time (plus per-band autocorrelation with `--bands`); not in the solution. Use it, not
  only the synthetic tests, when changing `BeatTracker`/`OnsetEnvelope`. See its README.
- **Compared with Python trackers** (`mac/tools/pycompare`, 2026-12-02, test track only - the one we tuned on): tempo, ours
  126.8-127.0 on every line; aubio 128.9 (steady but 1.5% fast, sits ~216 ms late/off-beat); BeatNet online 125.0 with octave
  errors in 3 of 12 windows and a third of the beats missing. Beat positions against madmom's offline DBN as the yardstick:
  ours F 0.88 / CMLt 0.88 / offset +4 ms (sd 56); BeatNet F 0.76 / CMLt 0.38 / +0 ms (sd 32); aubio F 0.21 / AMLt 0.70 / +216 ms.
  Needs a second, untuned track before drawing conclusions. See the pycompare README.
- **Phase retune on boutine.m4a** (2026-12-02; the user's track with tempo changes ~90 -> 95 -> 128 BPM; scored against madmom's
  offline DBN with `pycompare/score_ours.py`; the user confirmed by ear that the old tracker sat on the off-beats from ~3:15 to
  ~3:35 and only recovered at ~3:45-4:00). Weighting the bass bands in the *phase* search only (hi-hats/snares are often on the
  off-beat, the kick on the beat) was the big win: boutine F 0.82 -> 0.91, steady track 0.88 -> 0.95, and the off-beat stretch
  after the tempo change shrank from ~25 s to ~8 s. A longer comb (24) and faster grid pull (0.6) added a little. Tried and
  rejected: shorter tempo windows (8-12 s), recency-weighted autocorrelation, switching tempo after 1-2 updates instead of 3
  (none helped). **Tempo lag, tried 2026-12-02 and reverted:** a second tempo analysis on only the last 6 s, switching at once when it
  clearly prefers another tempo and stopping the long window from flipping it back. It catches boutine's 95 -> 128 change at
  196 s instead of 200 s (the change is at ~191 s; a few beats of new tempo are needed, so ~4-5 s is about the floor for
  autocorrelation), but only that exact setting (6 s window, ratio 0.6, min score 0.3, 2 updates) was neutral: every neighbour
  (5/7/8 s, ratio 0.4/0.8, min score 0.2, 1 or 4 updates) lost 4-10 points of F on boutine from false switches, and the gain
  itself (tempo agreement 0.940 -> 0.952) is inside the metric's noise. Not worth the fragility without more test tracks.
- **EDM test set and phase stickiness** (2026-12-03): 15 steady 4-on-the-floor tracks (the user's, in `tools/examples/edm/*.wav`, not in git;
  madmom references in `tools/pycompare/refs/`, made with `pycompare/make_refs.py`). Baseline mean F 0.861, tempo 0.979: tempo is
  already right, the loss was in *phase*. Cause (checked on coastlines at 65-95 s): in a kickless stretch the bass sits on 16ths and
  the hats on the off-beat, so the comb picks the off-beat and holds it for 30 s. Fix: **stickiness** in `UpdatePhase` - offsets within
  a quarter beat of the grid's own get a bonus (1x the comb's best-minus-mean spread) scaled by a trust that rises 0.0125 per update
  while the plain best offset agrees with the grid and falls 0.02 while it doesn't (0 after any restart). Mean F 0.861 -> 0.926 (worst
  track 0.69 -> 0.79), boutine 0.910 -> 0.920, test.m4a unchanged. It is a sharp-ish optimum: stick 0.7 -> 0.887, 1.4 -> 0.843, and
  too strong a grip or fast trust growth keeps a wrong initial lock (F 0 on see my love). Not helped by: bass share (PhaseBass 15-100
  identical, band 0 alone worse), comb length/decay, grid pull. Remaining misses (all pine, coastlines, place of paths, Forbidden
  Temple) are mostly kickless sections where madmom itself is a guess. Tempo lag was not visible on these tracks (steady tempo).
  Tuning harness (scratchpad, not in repo): beatlab `--beats` per track, scored by mir_eval F/CMLt/tempo.
- **Free-running through kickless stretches** (2026-12-03, same day): in the weak segments the tempo was steady but the comb's
  confidence fell to 0.1-0.4 (normal 0.65-0.75) and the grid wandered 0.2-0.5 beat off for the length of the break. Now, when the
  confidence is under 0.85x its recent typical value and the grid is trusted (>= 0.5), the update is skipped and the grid just
  runs on its tempo (`HoldRelative`). EDM mean F 0.926 -> 0.961 (worst 0.79 -> 0.87), test.m4a 0.950 -> 0.985, boutine unchanged
  (the trust condition keeps a new tempo's grid being fixed fast: without it boutine fell to 0.84). An absolute threshold of 0.6
  scored the same but failed at 0.5 (coastlines 0.44: held with a drifting grid) and 0.7+; the relative one has a 0.8-0.85
  plateau and fails only at 0.95. Risk: free-running leans on the tempo being accurate (drift = tempo error x beats held).
- **Tempo-change test set and early switch** (2026-12-03): `pycompare/make_changes.py` joins EDM tracks at a beat (first 70 s of A,
  then B from its beat nearest 30 s, some time-stretched with ffmpeg `atempo`, e.g. 120 -> 143.7 or 125 -> 108 BPM) into 10 tracks
  with a known change (`tools/examples/changes/*.wav`, not in git; references in `pycompare/refs_changes/`, madmom beats of both parts plus
  the cut time). Measured: time until our local tempo is within 4% of the new one and stays, and until 6 beats in a row land
  within 70 ms of the reference. Baseline 8.4 s / 8.9 s (the long window must be over half new audio, plus 1.5 s of hysteresis).
  Shorter *tempo windows* trade lag for steady accuracy (8 s: 5.3 s / 6.2 s, but steady F 0.960 -> 0.947 and boutine/test down; two things:
  all pine and Heart wobble in breaks, and spurious switches). So the phase history is now decoupled (`MinHistorySeconds` 16, the
  tempo uses only the preference's window) and an **early switch** was added (`QuickSeconds` 8, margin 1.2, min score 0.3, 2 updates,
  octave/3:2 ratios excluded - see the constants' comment): lag 8.4 -> 6.8 s, phase 8.9 -> 7.4 s, no change on steady tracks,
  boutine (0.920) or test (0.984). Tried and dropped: tempo refinement by the phase comb (no gain), electing the tempo by comb
  sharpness (false switches, F 0.87-0.95), limiting the comb to frames since the switch (no effect). Without the octave and min-score
  guards the early switch flipped boutine/test (F 0.907 / 0.967). A 6 s quick window finds changes another second sooner but
  costs 0.007 mean F. The remaining ~5 s is roughly the physical floor for autocorrelation. Not tried: a true period-tracking loop.
  **Also noticed:** boutine's switch at ~190 s still leaves ~10 s off-beat (ref changes at ~191; ours -0.5 beat until ~208).
  **Still open (minor):** the first ~20 s of boutine read as half the reference's 176 BPM; the constants were tuned on these tracks, though the user's listening tests on other tracks (2026-12-03) found no problems.
- **Key:** `B` (not `9`: 1-9 are the auto-advance seconds), mapped in `SlideshowCommandMap.Map` to Core's `SlideshowCommand.ToggleBeatSync` (`N` to `ToggleBeatVisualizer`), as on Windows. Beat mode keeps Core's timer state active with the fallback interval as its
  seconds, so Space-to-pause and end-of-show still work; the NSTimer then only fires when no beat is locked. Any timer
  key (1-9, 0, `!`, `@`) leaves beat mode; B again restores the previous interval.
- **Debug lines** (BPM, halving, lock, confidence, onsets, input level) are appended to the slideshow info overlay (`I`) by
  `BeatDebugText`. A level of about -99 dB means silence - usually the permission was denied (macOS then delivers
  silence instead of failing).
- **Debug visualiser** (`N` in the slideshow, needs beat sync on; `Slideshow/BeatVisualizerWindow.cs`): a small (380 x ~230) borderless,
  non-key `NSPanel` added as a child of the slideshow window (so it stays above it, at its level and in its Space), draggable
  by its background, redrawn at 30 Hz from `BeatAnalyzer.Diagnostics()`. Header (BPM, halving, lock state + confidence), one
  tall graph (120 px) of the tempo score (y axis auto-scales to the best score, `VizMath.AutoScaleMax`; raw and x-preference
  curves, candidates, tracked tempo, halving limit, lock/release confidence lines), and a footer (phase, lead, level, SILENT).
  The FFT spectrum and onset-strength graphs were removed 2026-12-02 (the user found them unhelpful); `BeatDiagnostics` still
  carries their data. Drawing is CoreGraphics in code; not yet seen in a live slideshow with the new layout.
- **Settings** (Core's `AppSettings`, Preferences > **Beat** tab, which holds every beat option): `BeatHalveAboveBpm` 120, `BeatWindowSeconds` 15,
  `BeatFallbackSeconds` 0.5, `BeatLeadMs` 100 (changed from 0 on 2026-12-08 to match Windows; a saved settings file keeps its own value; positive = slides change earlier), `BeatShowDebug` on. Deliberately left out: "advance every N beats".
- **Gotcha (found 2026-11-30):** edits to `Emberlight.Mac/Info.plist` are *not* picked up by an incremental build - the
  merged `obj/<config>/net10.0-macos/<rid>/AppManifest.plist` stays stale (it still said version 0.1 and lacked the audio
  key, so macOS never asked for permission). After changing Info.plist, delete the `AppManifest.plist` files under
  `Emberlight.Mac/obj` and rebuild; check with `plutil -p <app>/Contents/Info.plist`.
- **Version:** the Mac app's version is separate from `main`'s and is set in `Emberlight.Mac.csproj` (`<Version>`) and `Info.plist` (`CFBundleShortVersionString`, `CFBundleVersion`). Merging `main` does not update them: bump all three by hand after merging a release, then delete the `AppManifest.plist` files under `Emberlight.Mac/obj` (see the gotcha above) or About keeps showing the old version.
- Info.plist has `NSAudioCaptureUsageDescription`. A rebuilt ad-hoc-signed app may be asked for the permission again.

## Synced with `main` on 2026-12-01 (merged into `mac` with the beat work)
Brought across from the Windows changes: slideshow `I` = file info on/off and new `E` = EXIF on/off (separate switches;
`OverlayPanel.Show` can now show the EXIF block alone), `D` = reshuffle (random off: jump to a random image),
`.` / `,` (the `>` `<` keys) = next/previous subfolder (slideshow, and View > Next/Previous Subfolder in the browser via the
key monitor, enabled only while Include Subfolders is on). Ctrl+Down/Up are taken by macOS, so Mac differs from Windows
here, and the slideshow quits with `/` (not `.`) on Mac; Core and Windows are unchanged. Core does the logic (`SubfolderJumper`, `SlideshowState.JumpSubfolder/Reshuffle`);
the Mac side is key map, help keys and glue. Built and unit tested; **not yet run by hand** (Ctrl+Left/Right folder
jumps are free on the user's Macs).

## File operations (Copy To, Move To, Rename, Move to Trash) - added 2026-12-03
In the File menu (after Start Slideshow) and the thumbnails' right-click menu (Copy To…, Move To…, Rename…, then Move to Trash), same
names and handlers as Windows' menu, as the root CLAUDE.md's design rule requires. Core does the work (`FileTransfer.TransferAll`,
`FileDeletion`, never overwriting, "(2)" for a taken name, moving into the same folder leaves the file); the Mac side is glue in
`MainWindowController` (`TransferSelected`, `TrashSelected`, `BuildFileOperationItems`), `MacTrash` (`IRecycleBin` via
`NSFileManager.TrashItem`) and the grid's `MenuForEvent` override (no menu over empty space; right-clicking an unselected
thumbnail selects just it, inside a selection keeps the selection).
- Move to Trash asks first every time, Yes/No, in Core's wording ("...to the Trash?"); then selects the file that took its place.
  Shortcut **Cmd+Delete**; a plain Delete or forward-Delete press while the grid has focus does the same (key monitor).
- **Volumes without a Trash (network shares), fixed 2026-12-03 after the user's test:** `NSFileManager.TrashItem` fails there, which first
  only showed "N file(s) couldn't be deleted". Now `MacTrash.TrashOrDelete` does what Finder does: files the Trash can't take
  are listed in one warning with the system's reason ("Delete Immediately" / Cancel, Cancel is the default; it can't be undone),
  and are deleted for good only if confirmed. Used by the browser and the slideshow Delete key. The user tested the fix on a network volume on 2026-12-03 and confirmed it works.
- Copy/Move use an `NSOpenPanel` (folders only, can create a folder). The status bar shows `TransferResult.Summary`.
- The File menu has `AutoEnablesItems = false`: its file commands are greyed by `SyncFileMenu` (from `UpdateStatus`) while nothing is selected.
- **Rename…** (F2 as a menu key equivalent, one file at a time, greyed out otherwise; F2 with nothing/several selected says so in the
  status bar): `Browser/RenameWindow` (an `NSWindow` run modally, like `PinNameWindow`) checks the name as it is typed with Core's
  `FileRename.Problem` and Mac rules (`RenameWindow.Rules`: no `/` or `:`, 255 UTF-8 bytes, no reserved names), selects the name
  without its extension, and asks Yes/No before changing the extension. The file goes back in the grid under its new name, selected.
- **Slideshow Delete key** (`SlideshowWindowController.DeleteCurrent`): asks first (Yes/No), trashes the slide on screen and shows the
  next one; auto-advance is held while asking. The slideshow window's level is lowered to normal while the alert is up (at screen-saver
  level it would hide the alert), then restored. A failure shows `DisplayText.RecycleFailed` in the message overlay.
- **Show in Finder** (Mac only, 2026-12-03; File menu and right-click menu, after Rename, no shortcut because Cmd+R is Random):
  `ShowSelectedInFinder` calls `NSWorkspace.ActivateFileViewer` with the selected files (several are all highlighted in one window).
- **Image menu** (Rotate Left / Rotate Right (EXIF tag), Reset Orientation Tag; no shortcuts, not in the right-click menu, as on
  Windows): `MainWindowController.RotateSelected` calls Core's `OrientationEditor.Rotate` (honours `PreserveModifiedDateOnEdit`), then
  resets those thumbnails and clears them from the slideshow preload cache (with "keep the modified date" on, the cache would
  otherwise think the file is unchanged and show the old orientation). Files without an orientation tag are skipped; the status bar says so.
- **Drag and drop** (`Browser/DropTargetView`, the window's content view): dropping files or folders from Finder opens the first item,
  as on Windows: a folder opens as is, a file opens its folder with the file selected (`OpenDropped`). The grid and tree don't register
  for drags themselves, so AppKit hands the drop to this ancestor. There is no dragging *out* of the app (Windows has none either).
- **Tested by the user, 2026-12-03:** they built and tried the latest Mac build (all of the above plus Image menu, drag and drop and Show in
  Finder). The only problem reported was the network-volume Trash case, fixed and confirmed (see above). They did not list which features
  they exercised one by one. Nothing here is covered by unit tests: it is AppKit glue over tested Core code.

## Group by Folder (from `main` v0.2.3) - added 2026-12-03
View > Group by Folder (off by default, greyed out unless Include Subfolders is on; saved in the shared `AppSettings.GroupByFolder`).
Core does the ordering (`FolderGroups`, `FileListing.SetGrouping`); the Mac side is glue, mirroring Windows: `MainWindowController.ApplyGrouping`
(called in `NavigateAsync` before the comparer is read, and when the menu item is toggled, which re-sorts without a rescan) sets
`ThumbnailGridController.GroupLabeler`, and `ThumbnailCollectionItem.Configure` draws the marker on the first image of each subfolder
(a 3 pt gray bar down the left edge plus a small dark label with the folder name). Built, Core tests pass; the user tried it on 2026-12-03 ("looks great").
The browser grid only: like Windows, the slideshow does not use the grouping.

## Toolchain: `net10.0-macos`, minimum macOS 15 - changed 2026-11-25
At the user's request the Mac app moved from `net8.0-macos` (macOS 10.15+, kept for macOS 12 support on the old
2018 Mac mini) to **`net10.0-macos` with `SupportedOSPlatformVersion` 15.0**, matching the laptop it is built on
(macOS 15.8.x). The old Mac mini is no longer a target. Consequences:
- `Emberlight.Core.Net8` and `mac/global.json` were deleted: the Mac app and Mac tests reference the real
  `src/Emberlight.Core` (net10.0) directly, and the default .NET 10 SDK is used everywhere.
- **Xcode 26.3 + Microsoft.macOS 27.0, verified 2026-11-25:** every workload set offered by the 10.0.4xx SDK
  (10.0.400-10.0.404) carries macOS 27.x, so there is no older workload to pin (that would need an older SDK
  band). Instead build with **`-p:ValidateXcodeVersion=false`** (it bypasses the "needs Xcode 27" check). With it,
  Debug (`dotnet run`) builds and runs on this machine (arm64, macOS 15.8), and Release builds too.
- `Registrar=dynamic` is back in the csproj: Release otherwise fails with MT0179 (needs the macOS 27 SDK headers).
  `PublishTrimmed`/`LinkMode` were removed (net10 rejects them: NETSDK1102).
- **Release launch crash, fixed 2026-11-25:** the Release `.app` was killed at launch ("Code Signature Invalid").
  Cause: every `Contents/MonoBundle/*.dylib` had an invalid ad-hoc signature after the build, and `codesign --deep`
  on the bundle doesn't reach them. `build.sh` now re-signs each dylib and then the bundle. Verified: the Release
  app then stays running.
- **Apple silicon (arm64) only:** the csproj sets `RuntimeIdentifier` `osx-arm64`; Intel Macs are not supported.
- Old notes about macOS 12 (e.g. the `NSColorWell` comment in `PreferencesWindow.cs`) are historical.

## Release build properties
The net8-era `PublishTrimmed=true` + `LinkMode=None` pair was dropped for net10 (see Toolchain above); only
`Registrar=dynamic` remains, for the Xcode 26.3 vs macOS 27 SDK gap. Drop it once Xcode 27 is installed.

## Commands
    sudo dotnet workload install macos          # once per machine, under the .NET 10 SDK
    cd mac && dotnet build Emberlight.Mac.sln -p:ValidateXcodeVersion=false
    cd mac && dotnet run --project Emberlight.Mac -p:ValidateXcodeVersion=false
    dotnet run --project tests/Emberlight.Tests          # Core tests (net10.0)
    cd mac && dotnet run --project Emberlight.Mac.Tests  # Mac-only pure logic, once any exists (net10.0)
    cd mac && dotnet run --project tools/beatlab -c Release -- song.m4a --expect 128   # beat tracker on a real track (see tools/beatlab/README.md)

## Mac-only settings
`MacSettings` (`Emberlight.Mac/MacSettings.cs`, saved as `mac-settings.json` beside `settings.json`, linked into
`Emberlight.Mac.Tests`) holds settings that exist only on macOS, so Core's `AppSettings` stays untouched. Added
2026-11-30: slideshow stacking (above everything, the old screen-saver level, or normal, so other apps' always-on-top
windows such as Picture in Picture stay visible) and "full screen in its own desktop Space" (native `ToggleFullScreen`
on a titled, resizable window with a hidden title bar; leaving full screen via the green button or Ctrl+Cmd+F leaves the
slideshow running in a normal window, Esc/Q quit). Auto-advance holds while the window is occluded (another Space or
app in front) and resumes on return, without touching the user's own pause (`_awayHold` in the controller). Both are in
Preferences > Slideshow. Built and unit tested, **not yet run by hand** - try the Space mode (Esc, Ctrl+Cmd+F, swipe
away) before relying on it.
