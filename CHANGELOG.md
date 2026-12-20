# Changelog

Both implementations share one version number: the C# app (`src/`) and the Python version (`python/`). Each
entry says which implementations have the change: **both**, **C#** (the Python port doesn't cover it, or a
`parity` issue is open), or **Python**.

## Unreleased

## 1.2.0 (2026-12-20)

- **An easier screen before a run, and colour throughout (#80).** What to know before a run is now three short
  sections (this run, before you start, while it runs) instead of paragraphs in a box, and the choice a warm oven
  gives is two lines. An oven's steps are numbered lists wherever they're shown, including the prompts between
  setpoints. Colours mean the same on every screen: bake is orange and convection purple, keys and options are cyan,
  and green, yellow and red are good, take care and bad. With `--conversion off` given, the app no longer explains
  how to turn the conversion off before the run. Has: **both**.

- **Putting bake or convection first (#78).** When one adjustment serves both modes and they need different
  ones, `--priority bake` (or `convection`) gets that mode right, and the report says how far out the other ends up
  and what to set for it. `run` saves the choice in the oven's profile; `--priority both` goes back to weighing the
  modes equally, which is still the default. Has: **both**.

- **Fixed:** saving gains from `characterise` or `analyze --save-gains` wrote back the oven's profile as it was
  when the run started, losing anything saved to it since. Has: **both**.

- **Updating the oven's gains (#75).** At the end of a run, the app compares it with the earlier runs of the same
  oven, made with the same meter and probe at other thermostat adjustments. If together they measure a different
  gain from the one saved in the oven's profile, it shows both and asks whether to update the profile. The run's
  report then uses the new gain. It warns when the setpoints disagree about the gain, which means one of the
  measurements may be bad. Has: **both**.

- **A results screen that's easier to read (#76).** The end of a run and `analyze` show the results in sections:
  the setpoints grouped by mode, what they mean, then the adjustment to set in a panel, what it does at each
  setpoint, and the oven's steps as a numbered list. What repeated the tables is gone from the screen; report.md
  keeps the full text. Has: **both**.

- **Fixed:** with a gain saved in the oven's profile, the report said both that the gain hadn't been measured and
  that it was using the measured one. It now says only the second. Has: **both**.

- **Fixed:** the link at the end of a run, to the run's folder, didn't open in Windows Terminal ("This link is
  invalid"): it was the bare path, which also has a space in it. The end of a run now lists report.md,
  results.json and readings.csv, each with its full path on a line of its own and as a file:// link. Has:
  **both**.

- **Convection conversion (#72).** Before a run with convection, the app now asks whether the oven's own
  convection conversion is off (the PHS925's Auto Recipe Conversion lowers convection settings by 25 °F),
  showing how to turn it off, and each convection prompt reminds you. The answer is saved with each convection
  setpoint (`conversionC` in `session.json`); `--conversion off|on` answers it in advance. With it on,
  convection is measured against what the oven aims at, and the report marks those setpoints. `analyze
  --conversion-was-on` and `--conversion-was-off` correct runs made without the answer, and the report says when
  convection is so much colder than bake that it may be the conversion. Has: **both**.

- The 121GW's steps for turning off auto power-off now say to do it each time the meter is switched on: on a
  real 121GW, switching it off turned auto power-off back on. Has: **both**.

- **Fixed:** the 121GW's auto power-off check before a run kept saying it was on after it had been turned off.
  It read the last packet the app had kept, which went stale when the meter dropped the link while its setup
  menu was open. Now it reads a packet from the last second, or waits for the next one. If none comes, the
  check connects again, and "check again" stays offered. Also fixed: reconnecting to a 121GW waits for a packet
  over the new link, not one from before it. Has: **both**.

- When a meter goes quiet, the app reconnects after 15 s instead of 2 min (#67). If it stays quiet, the app
  tries again after 30 s, 1 min, then every 2 min, for failed reconnects too. A stalled Bluetooth link costs
  about 15 s of readings. A meter that has switched itself off is tried about 7 times in 10 minutes instead of
  every 10 s or so. A meter woken a few minutes after it switched off can take up to 2 min to be noticed.
  Has: **both**.

- On Windows, Bluetooth LE meters needn't be paired (#65). The app scans for them for a few seconds and
  connects by address through WinRT. That fixes the EEVblog 121GW, which Windows could never reach before: it
  doesn't bond, so Windows "pairs" it without making the device the old way needs. Paired meters still go the
  old way. `meters` lists Bluetooth LE devices nearby as well as paired ones. Left to find a meter by itself,
  the app now scans when the one that answered last time doesn't answer, on Linux too. Has: **C#** (the Python
  port already scanned, through bleak).
  - **Builds:** a Windows build targets `net11.0-windows10.0.19041.0` (Windows 10 2004 or later). It ships
    the WinRT projection, about 24 MB unpacked. Linux builds are unchanged.

## 1.1.0 (2026-12-02)

- A known probe: `--probe ths-113-041`, the ThermoWorks crocodile clip oven probe (±1.5 °C from 100 to 333 °C,
  rated to 350 °C). A probe with a flat tolerance is reported as just "±1.5 °C". Has: **both**.
- Measure setpoints of a saved run again: `run --resume <folder> --redo 6-8`. Has: **both**.
  - **Replaces the old attempt:** the new one replaces it in the report, `results.json` and the
    characterisation. The old readings stay in `readings.csv`, where replay already kept the last attempt at each
    setpoint.
  - **Characterise runs:** each setpoint is measured at its own phase's adjustment. A resumed sitting asks you to
    check the adjustment before its first setpoint, and to change it when the next setpoint needs another,
    recorded as `adjustment-set:<°C>`. Setpoints at the other adjustment go first, so the oven ends at the run's
    own.
  - **Fixed:** resuming a characterise run no longer measures a phase-1 setpoint left unfinished at phase 2's
    adjustment without saying so.
  - **Carrying on:** a sitting stopped before its redos are done prints the command with `--redo` again.

## 1.0.0 (2026-11-21)

The first release.

- Release packages (#56).
  - **Windows:** a signed installer. It installs per user, adds a Start menu entry and optionally the PATH,
    and offers to install the .NET 11 runtime if it's missing.
  - **Linux:** `.deb` packages for Ubuntu, Debian and Raspberry Pi OS: the .NET app (amd64, arm64,
    self-contained) and the Python version (using Ubuntu's Python packages).
  - **The icon:** a new one for the app, the installer and the Linux menu entries.
  - **Checks:** each package is installed and run on a fresh runner before it's published, with checksums
    and build-provenance attestations.
  - **Fixed:** `build.ps1 -Version` no longer fails: the version argument was passed one character at a time.

- The UNI-T UT60BT, over Bluetooth LE: `--meter ut60bt` (#54). Has: **both**.
  - **How it reads:** in its temperature mode (°C or °F) with a type K thermocouple. The app asks the meter for
    its name, then for data. It retries with the other known data command while a request goes unanswered,
    since the open-source decoders disagree on which one to use.
  - **Battery:** its low-battery sign pauses the run for a battery swap.
  - **Auto power-off:** 15 minutes. The meter doesn't report it, so the app always warns, with the steps from
    the manual.
  - **Bluetooth LE links:** they can now write to the meter as well as listen.
  - **Not tried on a real meter yet.**

- Battery swaps without starting the setpoint again (#51). Has: **both**.
  - **What pauses it:** a battery meter running low (checked every minute), a reading jumping faster than an
    oven can change, or **B**.
  - **What happens:** the app tells you to swap the battery, then carries on with the same setpoint, its cycles
    so far kept.
  - **Gaps:** in the analysis, a gap of more than two minutes in the readings breaks the cycle it falls in. That
    cycle is left out, rather than joined across the gap. So the real 20 November run now has one clean cycle;
    its second "cycle" crossed a 16-minute gap.

- An oven that heats in steps (its elements taking turns, with dips) no longer has a step taken for reaching the
  setting and the rest for thermostat cycles: a turn short of the setting is withdrawn if the oven goes on well
  past it (#49). Found on a GE PHS925. Has: **both**.

- The Python app has the EEVblog 121GW, through bleak (`pip install "./python[ble]"`), on Windows, Linux and
  macOS, with no pairing needed (#39). Both apps: a 121GW reading can no longer be skipped, or take the next
  packet's time, when a packet arrives just as it's read; a link that fails part-way through opening is
  released; and the not-found help isn't printed twice. Has: **both**.

- The 34401A reads a type K thermocouple instead of a PT100: DC millivolts with cold-junction compensation
  (`--meter-option cj=22C`, 23 °C assumed when left off). The probe is a generic type K, and `--probe` picks a
  specific one. The run records its meter options in `session.json` (`meterOptions`). Has: **C#** (the Python
  app's 34401A is #38).

- Display fixes (#41). Has: **both**.
  - The big "set the adjustment" prompt keeps its minus sign: it showed "10 F" for −10 °F.
  - The dashboard fits the window: it's measured, not estimated, and a small window gets a compact layout.
  - With output redirected, "the oven is ready" is said once, not on every pass, and "ready in about under a minute" reads properly.
  - `analyze` of a real characterise run says to add `--save-gains`, not that it's a simulation.
  - A U1253B reading taken as the dial moves is judged by the new setting rather than lost.

- Stopping a session no longer crashes the app if the meter is busy (a Bluetooth write timing out after Stop), and `results.json` and `report.md` are saved as each setpoint finishes, so a crash, a closed window or a second Ctrl+C loses at most the setpoint in progress (#43). Has: **both**.

- Consistency fixes in the analysis and recording (#36). Has: **both**.
  - **Recording:**
    - `readings.csv` keeps full precision, so re-analysing a run gives exactly its live results.
    - Event names are cleaned like `raw`.
    - A simulation's events are on its own clock, so the file stays in time order.
  - **Re-analysis:**
    - It keeps the recorded reason, rather than calling a point "finished early by you".
    - Results are in order of index.
    - Combining runs keeps an unknown adjustment unknown.
    - A recording with no `session.json` gets the °F defaults.
    - A resumed run keeps the earlier sittings' unfinished points.
  - **Cycles:** a trough within 20 s of the last now joins the next cycle instead of being lost.
  - **The recommended adjustment:**
    - The same test for precision everywhere, and the same notion of "the same setpoint".
    - The "Within tolerance?" column judges a missing ±95 % as the verdict does.
    - A measured gain whose points lack a ±95 % has an unknown uncertainty.
    - Without the current adjustment, the search no longer assumes it's 0.
    - `--favour` with a shared adjustment weighs each mode once, with its own gain.
    - `--favour` and `--objective` can't be given together.
    - Each mode's reason for more setpoints is kept.

- The whole app in Python, drawn with Rich: `run`, `characterise`, `analyze`, `ovens` and `meters`, with the
  U1253B and the simulator. It has the same screens as the C# app, checked against the C# app's own rendering,
  and the same recording files. Has: **Python** (the 34401A and 121GW drivers: **C#** only, #38 and #39).
- Python port of the analysis: `oventracker-py analyze` reads a run's `readings.csv` and `session.json` and
  writes the same `results.json` and report as the C# app. Has: **Python**.
- `spec/`: the recording formats, with JSON Schemas, and the analysis, written down for both
  implementations. `testdata/`: recorded runs with their expected results, which both must reproduce. Has: **both**.
- `analyze --out <DIR>`, and `analyze` also writes `results-reanalysed.json` (or `results-combined.json`). Has: **both**.
- A driver for the EEVblog 121GW over Bluetooth LE, on Windows and (through BlueZ) Linux. Has: **C#**.
- A driver for the HP/Agilent 34401A with a PT100, through GPIB or RS-232, and `--meter-option`. Has: **C#**.
- The report shows times in the offset they were recorded with, not the PC's time zone. Has: **both**.
- Choose the connection type with `--resource` (serial settings, GPIB, VISA). Has: **C#**.
- `characterise`, oven profiles, and the best adjustment from measured gains. Has: **C#** (the analysis of a
  characterise run's readings: **both**).

- The first version: the U1253B through a U1177A, bake and convection, the live display, the report and the
  recommended adjustment. Has: **C#**.
