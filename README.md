# NINA Plugins

Custom plugins for **N.I.N.A.** (Nighttime Imaging 'N' Astronomy) **3.2**, by ArtTrail.
Each plugin is its own folder; build output (`bin/`, `obj/`) is not tracked.

---

## PandoraTargets

Adds a **Pandora Target** container to the Advanced Sequencer: a dropdown of 21 fixed
Pandora exoplanet targets with baked-in J2000 host-star coordinates, plus NINA's built-in
altitude chart. Pick a target → its RA/Dec and the chart update, and an inherited
Slew & Center follows the selection automatically.

- **Target framework:** NINA 3.2 / .NET 8 (`NINA.Plugin` 3.2.0.9001)
- **Build:** `dotnet build PandoraTargets/PandoraTargets.csproj -c Release`
- **Deploy:** the build copies `PandoraTargets.dll` into
  `%LOCALAPPDATA%\NINA\Plugins\3.0.0\PandoraTargets\` (restart NINA to load it).
  A running NINA holds the DLL locked, so close NINA before rebuilding to deploy.
- **Example sequence:** `PandoraTargets/examples/Pandora_Targets.json` — a ready-made
  sequence: Cool Camera → one Pandora Target block (prep: Switch Filter R → Slew & Center →
  Autofocus; imaging: 1h loop of a Smart Exposure + Synchronize Dome, with an
  Autofocus-after-HFR-increase trigger) → shutdown (Park Dome/Scope → Warm Camera →
  Set Switch → Disconnect All). Exposure time and filter are editable per session;
  duplicate the block to image several targets in one night.

Host-star coordinates were resolved once from the NASA Exoplanet Archive and baked into
`PandoraTargetCatalog.cs` (no runtime lookup).

**Targets (21):** GJ 3470 b, GJ 436 b, HD 189733 b, HD 260655 c, TOI-1807 b, TOI-181 b,
TOI-544 b, TOI-674 b, V1298 Tau c, WASP-52 b, HAT-P-11 b, HAT-P-26 b, HD 110067 b,
L 98-59 d, TOI-1268 b, TOI-2076 b, TOI-3884 b, TOI-700 c, WASP-107 b, WASP-69 b, WASP-80 b.

---

## SequenceTimeEstimate

Adds a **dockable panel** (Imaging tab) — **"Sequence ETA"** — showing a live, best-effort
estimate of the loaded Advanced Sequence's **remaining time** and **finish clock**. It recomputes
on a 1-second timer, so it tracks edits while you build and counts down while it runs.

NINA deliberately provides no end-time for the Advanced Sequencer (conditional/variable operations
can't be predicted), so this is an *approximation*: it walks the sequence tree and sums
**Loop for Time Span** durations, **fixed-count exposures** (+ camera download), and **tunable
per-type overhead** for autofocus / slew-and-center / filter changes (editable in the panel). While
running it uses each Time Span's live *Remaining* and skips completed items, so it sharpens as it goes.

Since v1.1.0 the panel also lists **each target block** (Deep Sky Object container) with its start → end
clock and duration, and — in an expander — the **frames and imaging time per filter** inside it
(exposure + download; the filter is the last *Switch Filter* before each exposure, including the one in a
Smart Exposure). Fixed-count loops give exact counts. A *Loop for Time Span* / *Loop Until Time* doesn't
say how many passes it makes, so its time is split by each filter's share of one simulated pass and
marked **≈**. Exposures outside any target block count toward the total only.

- **Target framework:** NINA 3.2 / .NET 8 (`NINA.Plugin` 3.2.0.9001)
- **Build:** `dotnet build SequenceTimeEstimate/SequenceTimeEstimate.csproj -c Release`
  (add `-p:SkipNinaDeploy=true` to build without copying into NINA's plugin folder)
- **Use:** after install + a NINA restart, enable the **Sequence ETA** panel in the Imaging tab.

---

## OptimizeExposure

Adds an Advanced Sequencer instruction — **"Optimize Exposure for Photometry"** (v1.2.0) — meant to
run once at the start of a target block (after Slew & Center, before the Smart Exposure). It updates the first
Smart Exposure after it in its own container, including one nested in an Instruction Set (fixed in v1.2.2: earlier
versions missed a nested one and updated the target's first Smart Exposure instead). Use one per filter block. At run time it:

1. Takes a **test frame** (matching the Smart Exposure's filter/gain/offset/binning),
2. **Plate-solves** it (NINA's configured solver) and locates the target by the block's coordinates,
3. Measures the star with **FluxLab's `FitsPhotometry.Core`** (peak, total light, sky),
4. Works out the **headroom** — how much the peak may still climb from **sharper seeing** and
   **lower airmass** later in the block,
5. Sets the Smart Exposure's exposure so the **worst-case peak** sits at a chosen % of full well,
   repeating until converged (safety cap). On any problem it falls back to a seed exposure and
   **never aborts the sequence**.

Full well is worked out from each test frame — EGAIN from the FITS header, the ADC's real bit depth
from the pixel values — so nothing has to be typed in (an optional datasheet *pixel* full well is
honoured if lower). A confirmation PNG with the measured star circled is saved alongside the target's
images.

### 📘 Lesson: Exposure, Full Well and Headroom

**[OptimizeExposure/docs/OptimizeExposure_Lesson.pdf](OptimizeExposure/docs/OptimizeExposure_Lesson.pdf)** —
an illustrated, plain-language guide to the ideas behind the plugin's settings, with worked numbers
from a real ASI183MM Pro frame:

- light → electrons → ADU, and what **EGAIN** is (vs the camera's Gain setting)
- **ADC bit depth vs full well** — the "ruler" vs the "bucket", and which one limits you
- why a 12-bit camera's 16-bit FITS values are all multiples of 16 (**ADU scale**)
- the **peak** pixel vs the star's total light
- **headroom**: sharper seeing (peak × (FWHM ratio)²) and lower airmass (extinction)
- how the pieces combine into the exposure the plugin sets, plus a settings quick-reference

Regenerate it with `python OptimizeExposure/docs/make_lesson.py <raw_light.fits>`
(needs numpy, matplotlib, astropy, scipy, reportlab, Pillow).

- **Target framework:** NINA 3.2 / .NET 8 (`NINA.Plugin` 3.2.0.9001)
- **Reference:** FluxLab `FitsPhotometry.Core` (net8.0, zero deps)
- **Build:** `dotnet build OptimizeExposure/OptimizeExposure.csproj -c Release`
- **Settings (all per instruction — no plugin-wide options):** target peak % of full well, seed
  exposure (0 = the Smart Exposure's), max passes, exposure range, seeing headroom (Best seeing /
  Multiplier / Off) + best seeing (″) / multiplier, airmass look-ahead (h) + extinction (0 = typical
  for the filter), optional pixel full well, confirmation PNG + folder. Each field has a tooltip; the
  Plugins tab shows full instructions.


**Comp candidates (v1.3.0, report only):** stars in the final test frame within a brightness window of the target
(default 1 mag brighter to 3 mag fainter; 86% of the comps VariLab has picked on this telescope fall inside it) are
measured with the target's aperture. The PNG (cyan rings) and log report their count, median and faintest electrons, and
the total of the 10 closest in brightness, at the chosen exposure. It never changes the exposure; the real comps are
picked later by the photometry software.


---

## LiveCalibration

Two Advanced Sequencer instructions (category **Live Calibration**) that have **FITS Calibrator**
calibrate a target's frames while the sequence is still imaging it. They talk to FITS Calibrator
over **Orbit**, the shared inter-app library included here as the `Orbit` submodule.

- **Start FITS Calibrator Monitoring** — put it at the start of a target block. It asks FITS
  Calibrator to watch a folder (and its subfolders) and write calibrated frames to an output folder.
  Leave *Watch folder* blank to use the target's folder from NINA's image file pattern; *Output
  folder* is required.
- **End FITS Calibrator Session** — put it at the end of the same block. It tells FITS Calibrator the
  target is done and moves on without waiting.
- **Never fails the sequence:** if FITS Calibrator is not running, not answering or refuses, the
  instruction shows why on the block, logs a warning, and the sequence carries on.
- **Settings (Plugins tab):** start FITS Calibrator if it isn't running, how long to wait for it,
  reply timeout, and a *Test connection* button.
- **New frames only:** frames already in the folder when the session starts are left alone.
- **FITS Calibrator on another computer:** pair the two once with the code FITS Calibrator shows
  (Tools > Settings > Orbit > Pair a Computer), then enter the folder NINA saves to as both computers
  see it. FITS Calibrator must already be open there.
- **Requires** FITS Calibrator 3.2.0 or later with Orbit connections allowed.
- **Target framework:** NINA 3.2 / .NET 8 (`NINA.Plugin` 3.2.0.9001)
- **Build:** clone with `git clone --recurse-submodules` (or run `git submodule update --init` in an
  existing clone), then `dotnet build LiveCalibration/LiveCalibration.csproj -c Release`. The build
  outputs `LiveCalibration.dll` and `ArtTrail.Orbit.dll`; both go in the NINA plugin folder.

---

## License

All plugins in this repository are released under the **MIT License** — see [LICENSE](LICENSE).
Copyright (c) 2026 Arthur T. Trail. Each plugin's build copies `LICENSE` into its NINA plugin
folder alongside the DLL(s); that copy also covers `FitsPhotometry.Core.dll` (from FluxLab, MIT,
same copyright holder), which ships with OptimizeExposure, and `ArtTrail.Orbit.dll` (Orbit, MIT,
same copyright holder), which ships with LiveCalibration.
