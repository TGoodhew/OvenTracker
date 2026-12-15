# Oven temperature accuracy

Run 2026-11-20 15:57 with OvenTracker simulated meter on simulator. A setpoint is accurate when its mean, including the ±95 % interval, is within ±15.0 °F of the setting.

## Findings

- Bake: runs 7.8 °F hot on average over 2 setpoints (worst 7.8 °F). The error is about the same at every setpoint, so the oven's thermostat adjustment can correct it. The thermostat swings 33.8 °F peak to peak, one cycle every 2.9 min.
- Convection: runs 16.3 °F hot on average over 2 setpoints (worst 16.8 °F). The error is about the same at every setpoint, so the oven's thermostat adjustment can correct it. The thermostat swings 17.4 °F peak to peak, one cycle every 2.3 min.
- Bake and convection (one adjustment for both): set the oven's thermostat adjustment to −12 °F (it's 0 °F now). Details are under Best adjustment.
- At 350 °F, convection is 16.1 °F cooler than bake.
- At 400 °F, convection is 16.8 °F cooler than bake.
- Convection 350 °F (aiming at 325 °F) and 400 °F (aiming at 375 °F) were measured with the oven's convection conversion on, so their offsets are against what the oven was aiming at, not the setting. For a characterisation, turn the conversion off and measure them again.

## Each setpoint

| Mode | Set | Measured | Offset | ±95 % | Verdict | Swing | Range | Cycle | To temp | First peak | Time | Used |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Bake | 350 °F | 357.8 °F | +7.8 °F | 0.3 °F | Accurate | 33.9 °F | 341–375 | 2.9 min | 21 min | +15.0 °F | 51 min | 4 cycles |
| Bake | 400 °F | 407.7 °F | +7.7 °F | 0.2 °F | Accurate | 33.7 °F | 391–425 | 2.9 min | 2 min | +17.4 °F | 33 min | 4 cycles |
| Convection | 350 °F (conversion on: aims at 325 °F) | 341.8 °F | +16.8 °F | 0.2 °F | Out of tolerance | 17.4 °F | 333–351 | 2.3 min | 6 min | — | 23 min | 4 cycles |
| Convection | 400 °F (conversion on: aims at 375 °F) | 390.9 °F | +15.9 °F | 0.3 °F | Out of tolerance | 17.4 °F | 382–400 | 2.3 min | 3 min | +21.5 °F | 21 min | 4 cycles |

*Measured* is the time-weighted mean over whole thermostat cycles once the oven had settled; *±95 %* is how sure that mean is. *Swing* is the average peak-to-peak of a cycle and *Range* the lowest and highest readings while measuring. *To temp* is from pressing Start to first reaching the setting (or the thermostat first turning round, for an oven that runs cold); *First peak* is the first high point against the setting, which is the overshoot when it is positive.

## Best adjustment

**Bake and convection (one adjustment for both): set the oven's thermostat adjustment to −12 °F (it's 0 °F now).**

- This makes the overall error across the setpoints measured as small as it can.
- Afterwards every setpoint measured should be within 4.8 °F of its setting, which is about the probe's own accuracy.
- This assumes the adjustment moves the oven by the same amount at every setting. That hasn't been measured for this oven: after adjusting, run the same setpoints again and analyze both runs together (see docs/oven-control-model.md).

| Mode | Set | Now | After adjusting | ±95 % | Within tolerance? |
| --- | --- | --- | --- | --- | --- |
| Bake | 350 °F | +7.8 °F | −4.2 °F | 0.3 °F | Yes |
| Bake | 400 °F | +7.7 °F | −4.3 °F | 0.2 °F | Yes |
| Convection | 325 °F | +16.8 °F | +4.8 °F | 0.2 °F | Yes |
| Convection | 375 °F | +15.9 °F | +3.9 °F | 0.3 °F | Yes |

[Reading the results and adjusting the oven](https://github.com/TGoodhew/OvenTracker/blob/main/docs/adjusting-the-oven.md) explains how to enter the adjustment.

## Bake and convection

| Set | Bake | Convection | Convection − Bake | Real difference? | Swing bake / conv | To temp bake / conv |
| --- | --- | --- | --- | --- | --- | --- |
| 350 °F | 357.8 °F | 341.8 °F | −16.1 °F | Yes | 33.9 °F / 17.4 °F | 21 min / 6 min |
| 400 °F | 407.7 °F | 390.9 °F | −16.8 °F | Yes | 33.7 °F / 17.4 °F | 2 min / 3 min |

## How long each setpoint needed

- The first setpoint took 51 min (39 min to settle, then 12 min measuring).
- Later setpoints took 21 min to 33 min (median 23 min), since the oven was already hot.
- Each result needed 4 full thermostat cycles to pin the mean to ±2.0 °F; the app counts these as it goes, so the time adapts to your oven.

| Mode | Set | Settling | Measuring | Total | Ended |
| --- | --- | --- | --- | --- | --- |
| Bake | 350 °F | 39 min | 12 min | 51 min | settled and measured |
| Bake | 400 °F | 21 min | 12 min | 33 min | settled and measured |
| Convection | 350 °F | 13 min | 9 min | 23 min | settled and measured |
| Convection | 400 °F | 12 min | 9 min | 21 min | settled and measured |

## How far to trust it

- The ±95 % column is the statistical uncertainty only. The probe itself adds its own: a standard-grade type K thermocouple is good to the greater of ±4.0 °F and ±0.75 % of the temperature, ±4.0 °F at 400 °F, and the meter's own accuracy (in its data sheet) adds to that. An offset smaller than these may be the probe, not the oven.
- The probe measures the air where you put it. Ovens are hotter near the elements and walls, so keep it in the centre for every run if you want to compare runs.
- If your oven converts convection temperatures down automatically (often by 25 °F / 15 °C), the convection setting entered here should be the one the oven actually targets.

Settings: precision ±2.0 °F, at least 4 cycles, up to 120 min per setpoint. Oven's thermostat adjustment during the run: 0 °F. Raw data: `readings.csv`.
