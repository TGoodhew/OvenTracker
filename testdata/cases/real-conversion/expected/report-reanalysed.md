# Oven temperature accuracy

Run 2026-12-14 17:06 with EEVblog 121GW on ble:00:00:00:00:00:00. A setpoint is accurate when its mean, including the ±95 % interval, is within ±15.0 °F of the setting.

## Findings

- Bake: runs 20.0 °F hot on average over 1 setpoint (worst 20.0 °F). The thermostat swings 21.9 °F peak to peak, one cycle every 14.8 min.
- Convection: runs 43.3 °F cold on average over 1 setpoint (worst 43.3 °F). The thermostat swings 10.9 °F peak to peak, one cycle every 2.2 min.
- Bake and convection (one adjustment for both): set the oven's thermostat adjustment to +25 °F (it's 0 °F now). Details are under Best adjustment.
- At 350 °F, convection is 63.3 °F cooler than bake.
- Convection is much colder than bake at 350 °F, and no one confirmed the GE Profile PHS925ST1SS's convection conversion was off for this run. If it was on, about 25 °F of that is the conversion, not the oven. Check the setting, and if it was on, analyze the run again with --conversion-was-on (giving the convection setpoints' numbers), or measure them again with it off.

## Each setpoint

| Mode | Set | Measured | Offset | ±95 % | Verdict | Swing | Range | Cycle | To temp | First peak | Time | Used |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Bake | 350 °F | 370.0 °F | +20.0 °F | 0.9 °F | Out of tolerance | 21.9 °F | 359–381 | 14.8 min | 17 min | +39.8 °F | 109 min | 4 cycles |
| Convection | 350 °F | 306.7 °F | −43.3 °F | 2.0 °F | Out of tolerance | 10.9 °F | 297–314 | 2.2 min | 1 min | — | 56 min | 12 cycles |

*Measured* is the time-weighted mean over whole thermostat cycles once the oven had settled; *±95 %* is how sure that mean is. *Swing* is the average peak-to-peak of a cycle and *Range* the lowest and highest readings while measuring. *To temp* is from pressing Start to first reaching the setting (or the thermostat first turning round, for an oven that runs cold); *First peak* is the first high point against the setting, which is the overshoot when it is positive.

## Best adjustment

**Bake and convection (one adjustment for both): set the oven's thermostat adjustment to +25 °F (it's 0 °F now).**

- This makes the overall error across the setpoints measured as small as it can.
- Afterwards the worst setpoint is still 33.2 °F out, so the table below says what to set to make up for it.
- This assumes the adjustment moves the oven by the same amount at every setting. That hasn't been measured for this oven: after adjusting, run the same setpoints again and analyze both runs together (see docs/oven-control-model.md).
- Using the gain measured on this oven before (its profile, from characterise): each degree of adjustment moves it 0.58 degrees.
- To set it on the GE Profile PHS925ST1SS: 1. Touch BROIL HI/LO and BAKE at the same time until the display shows SF. 2. Touch BAKE. The display shows the adjustment set now. 3. Touch BAKE again to switch between positive (hotter) and negative (cooler). 4. Type the amount on the number pads, e.g. 1 then 0 for 10. 5. Check the display shows the right sign, then touch START.
- With one setpoint per mode, the app can't tell an error that's the same at every setting from one that grows with temperature. Worth adding: 300 °F, 400 °F.

| Mode | Set | Now | After adjusting | ±95 % | Within tolerance? |
| --- | --- | --- | --- | --- | --- |
| Bake | 350 °F | +20.0 °F | +33.2 °F | 0.9 °F | No |
| Convection | 350 °F | −43.3 °F | −27.6 °F | 2.0 °F | No |

What to set after adjusting, where the adjustment alone leaves the oven 5 °F (3 °C) or more out:

| Mode | For | Set the oven to |
| --- | --- | --- |
| Bake | 350 °F | 317 °F |
| Convection | 350 °F | 378 °F |

[Reading the results and adjusting the oven](https://github.com/TGoodhew/OvenTracker/blob/main/docs/adjusting-the-oven.md) explains how to enter the adjustment.

## Preheat signal

| Mode | Set | Signalled after | Oven was at | Against setting |
| --- | --- | --- | --- | --- |
| Bake | 350 °F | 14 min | 314.0 °F | −36.0 °F |
| Convection | 350 °F | 0 min | 362.9 °F | +12.9 °F |

## Bake and convection

| Set | Bake | Convection | Convection − Bake | Real difference? | Swing bake / conv | To temp bake / conv |
| --- | --- | --- | --- | --- | --- | --- |
| 350 °F | 370.0 °F | 306.7 °F | −63.3 °F | Yes | 21.9 °F / 10.9 °F | 17 min / 1 min |

## How long each setpoint needed

- The first setpoint took 109 min (49 min to settle, then 59 min measuring).
- The next setpoint took 56 min, since the oven was already hot.
- Each result needed 4–12 full thermostat cycles to pin the mean to ±2.0 °F; the app counts these as it goes, so the time adapts to your oven.

| Mode | Set | Settling | Measuring | Total | Ended |
| --- | --- | --- | --- | --- | --- |
| Bake | 350 °F | 49 min | 59 min | 109 min | settled and measured |
| Convection | 350 °F | 30 min | 26 min | 56 min | settled and measured |

## How far to trust it

- The ±95 % column is the statistical uncertainty only. The probe itself adds its own: the ThermoWorks THS-113-041 crocodile clip oven probe is good to ±2.7 °F, ±2.7 °F at 350 °F, and the meter's own accuracy (in its data sheet) adds to that. An offset smaller than these may be the probe, not the oven.
- The probe measures the air where you put it. Ovens are hotter near the elements and walls, so keep it in the centre for every run if you want to compare runs.
- If your oven converts convection temperatures down automatically (often by 25 °F / 15 °C), the convection setting entered here should be the one the oven actually targets.

Settings: precision ±2.0 °F, at least 4 cycles, up to 180 min per setpoint. Oven's thermostat adjustment during the run: 0 °F. Raw data: `readings.csv`.
