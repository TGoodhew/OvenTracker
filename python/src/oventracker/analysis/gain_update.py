"""After a run, whether the oven's saved gains should change (Analysis/GainUpdate.cs). One run at one adjustment can't
measure a gain, so it's taken together with every earlier run of the same oven, with the same meter and probe, as
analyze takes several runs. Each run at another adjustment adds to the evidence. See spec/analysis.md, Updating the
gains."""

from __future__ import annotations

import json
import os
from dataclasses import dataclass, replace
from typing import TYPE_CHECKING, Iterable, Mapping

from ..jsonio import DateTimeOffset, opt_float
from ..units import OvenMode
from .adjustment_advisor import AdjustmentOptions, AdjustPoint, GainSource, ModeGain, mode_gains, setpoint_key
from .session_summary import PointResult, TestPoint
from .setpoint_analyzer import CompletionReason

if TYPE_CHECKING:
    from ..ovens import MeasuredGain
    from ..session.recording import SessionInfo

WORST_HALF_WIDTH = 0.2
"""A gain known less closely than this (±95 %) isn't offered: the adjustments were too close together."""

ODD_BY = 0.25
"""How far a setpoint's own gain may be from the mode's, beyond its uncertainty, before it's called odd."""

LEAST_LIKELY, MOST_LIKELY = 0.5, 1.5
"""Gains outside this range are suspect: an adjustment should move the oven about 1:1."""


@dataclass(frozen=True)
class GainRun:
    """A run's setpoints that can measure the gain, and when it was."""

    started: DateTimeOffset
    points: list[AdjustPoint]


@dataclass(frozen=True)
class GainProposal:
    """A mode's gain as this run and the earlier ones measure it, beside the one saved in the oven's profile.
    ``setpoints``: each setpoint measured at different adjustments, with the gain it gives on its own; ``odd``: those
    whose own gain is too far from the rest's to be the measurement's uncertainty."""

    mode: OvenMode
    gain: float
    half_width: float
    saved: float | None
    setpoints: list[tuple[float, float]]
    odd: list[tuple[float, float]]

    @property
    def suspect(self) -> bool:
        return bool(self.odd) or self.gain < LEAST_LIKELY or self.gain > MOST_LIKELY

    @property
    def changes(self) -> bool:
        """Whether it differs from the saved gain as shown, to two decimals."""
        return self.saved is None or round(self.saved, 2) != round(self.gain, 2)


@dataclass(frozen=True)
class GainReview:
    """What the runs so far say the oven's gains are. ``runs``: the earlier runs used, oldest first."""

    modes: list[GainProposal]
    runs: list[GainRun]

    @property
    def changes(self) -> bool:
        return any(m.changes for m in self.modes)

    @property
    def suspect(self) -> bool:
        return any(m.suspect for m in self.modes)


def _points(
    info: "SessionInfo", rows: Iterable[tuple[TestPoint, CompletionReason, bool, float | None, float | None]]
) -> list[AdjustPoint]:
    from ..session.report import conversion_for

    out = []
    for point, reason, met_precision, offset_c, half_width_c in rows:
        if reason != CompletionReason.Converged or not met_precision or offset_c is None:
            continue
        # Convection only with the conversion known to be off or on: not knowing it could be 25 °F out.
        if point.mode == OvenMode.Convection and point.conversion_c is None and conversion_for(info.oven) is not None:
            continue
        adjustment = point.adjustment_c if point.adjustment_c is not None else info.adjustment_c
        if adjustment is not None:
            out.append(AdjustPoint(point.mode, point.target_c, offset_c, half_width_c, adjustment))
    return out


def usable(info: "SessionInfo", results: list[PointResult]) -> list[AdjustPoint]:
    """The setpoints that can measure a gain: settled and precise, at a known adjustment, and for convection with the
    oven's conversion known to be off or on."""
    return _points(info, ((r.point, r.metrics.reason, r.metrics.met_precision, r.metrics.offset_c, r.metrics.half_width_c) for r in results))


def comparable(a: "SessionInfo", b: "SessionInfo") -> bool:
    """The same real oven, read by the same kind of meter with the same probe, so their offsets can be compared."""
    return (
        a.driver is not None
        and a.driver != "simulated"  # meter.simulated.DRIVER_NAME
        and a.driver == b.driver
        and a.oven is not None
        and not a.oven.is_generic
        and b.oven is not None
        and a.oven.key == b.oven.key
        and a.sensor is not None
        and b.sensor is not None
        and a.sensor.name == b.sensor.name
    )


def earlier_runs(runs_folder: str, this_run: str, info: "SessionInfo") -> list[GainRun]:
    """The earlier runs in ``runs_folder`` that can be compared with this one, oldest first. Files that can't be read
    are skipped."""
    from ..jsonio import parse_enum
    from ..session.recording import SessionInfo

    runs: list[GainRun] = []
    if not os.path.isdir(runs_folder):
        return runs
    for name in sorted(os.listdir(runs_folder)):
        folder = os.path.join(runs_folder, name)
        file = os.path.join(folder, "results.json")
        if not os.path.isfile(file) or os.path.abspath(folder) == os.path.abspath(this_run):
            continue
        try:
            with open(file, encoding="utf-8-sig") as fh:
                saved = json.load(fh)
            session = SessionInfo.from_json(saved["session"])
            if not comparable(info, session):
                continue
            points = _points(
                session,
                [
                    (
                        TestPoint.from_json(r["point"]),
                        parse_enum(CompletionReason, r["metrics"]["reason"]),
                        bool(r["metrics"].get("metPrecision")),
                        opt_float(r["metrics"].get("offsetC")),
                        opt_float(r["metrics"].get("halfWidthC")),
                    )
                    for r in saved["results"]
                ],
            )
        except (OSError, ValueError, KeyError, TypeError, AttributeError):
            continue
        if points:
            runs.append(GainRun(session.started, points))
    return sorted(runs, key=lambda r: r.started.utc_ticks)


def review(
    current: list[AdjustPoint], earlier: list[GainRun], options: AdjustmentOptions, saved: "Mapping[OvenMode, MeasuredGain] | None"
) -> GainReview | None:
    """The gains this run and the earlier ones measure together, for the modes this run adds to; None when it adds to
    none. ``saved``: the gains in the oven's profile now."""
    options = replace(options, known_gains=None)
    every = [p for r in earlier for p in r.points] + current

    def measure(points: list[AdjustPoint]) -> ModeGain | None:
        (g,) = mode_gains(points, options).values()
        return g if g.source == GainSource.Measured else None

    modes: list[GainProposal] = []
    for mode in sorted({p.mode for p in every}):
        points = [p for p in every if p.mode == mode]
        # This run has to add something: one of its setpoints, measured at another adjustment too.
        if not any(
            setpoint_key(p.setpoint_c) == setpoint_key(q.setpoint_c) and abs(p.adjustment_c - q.adjustment_c) >= 2 * options.step_c - 1e-9
            for q in current
            if q.mode == mode
            for p in points
        ):
            continue
        gain = measure(points)
        if gain is None or gain.half_width is None or gain.half_width > WORST_HALF_WIDTH:
            continue
        each = []
        for key in sorted({setpoint_key(p.setpoint_c) for p in points}):
            group = [p for p in points if setpoint_key(p.setpoint_c) == key]
            own = measure(group)
            if own is not None:
                each.append((group[0].setpoint_c, own))
        known = saved.get(mode) if saved is not None else None
        modes.append(
            GainProposal(
                mode,
                gain.gain,
                gain.half_width,
                known.gain if known is not None else None,
                [(sp, g.gain) for sp, g in each],
                [(sp, g.gain) for sp, g in each if abs(g.gain - gain.gain) > ODD_BY + (g.half_width or 0)],
            )
        )
    if not modes:
        return None
    offered = {m.mode for m in modes}
    return GainReview(modes, [r for r in earlier if any(p.mode in offered for p in r.points)])
