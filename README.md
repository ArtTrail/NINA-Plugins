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

- **Target framework:** NINA 3.2 / .NET 8 (`NINA.Plugin` 3.2.0.9001)
- **Build:** `dotnet build SequenceTimeEstimate/SequenceTimeEstimate.csproj -c Release`
- **Use:** after install + a NINA restart, enable the **Sequence ETA** panel in the Imaging tab.
