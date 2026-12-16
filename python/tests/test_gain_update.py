"""The end of a run: whether the oven's saved gains should change, from this run and the earlier ones (the C# app's
GainUpdateTests)."""

from __future__ import annotations

import io
import os
from dataclasses import replace

import pytest

import conftest  # noqa: F401  (puts python/src on the path)

pytest.importorskip("rich")

from oventracker import ovens  # noqa: E402
from oventracker.analysis import gain_update  # noqa: E402
from oventracker.analysis.adjustment_advisor import AdjustmentOptions  # noqa: E402
from oventracker.analysis.session_summary import PointResult, TestPoint  # noqa: E402
from oventracker.analysis.setpoint_analyzer import AnalysisOptions, CompletionReason, PointMetrics, UnitKind  # noqa: E402
from oventracker.commands.run import offer_gain_update  # noqa: E402
from oventracker.jsonio import DateTimeOffset  # noqa: E402
from oventracker.probes import Sensor  # noqa: E402
from oventracker.session.recording import SessionInfo, results_json  # noqa: E402
from oventracker.session.report import Report  # noqa: E402
from oventracker.ui import console as ui  # noqa: E402
from oventracker.ui import console_report, prompts  # noqa: E402
from oventracker.units import OvenMode, TempUnit  # noqa: E402

BAKE, CONV = OvenMode.Bake, OvenMode.Convection
OLD = DateTimeOffset.parse("2026-11-24T14:32:40-08:00")
GE = replace(ovens.GE_PHS925, gains={BAKE: ovens.MeasuredGain(0.53, 0.04, OLD), CONV: ovens.MeasuredGain(0.63, 0.06, OLD)})


def T(f: float) -> float:
    return (f - 32) / 1.8


def point(index, mode, set_f, offset_f, conversion_c=0.0, reason=CompletionReason.Converged) -> PointResult:
    mean = T(set_f + offset_f)
    m = PointMetrics(
        setpoint_c=T(set_f), reason=reason, kind=UnitKind.Cycle, units=4, discarded_units=0, mean_c=mean, half_width_c=1 / 1.8,
        std_dev_c=1.0, drift_c_per_hour=0.0, swing_c=15 / 1.8, min_c=mean - 4, max_c=mean + 4, cycle_minutes=10.0, start_c=21.0,
        time_to_setpoint_minutes=20.0, overshoot_c=3.0, settle_minutes=30.0, measure_minutes=60.0, total_minutes=90.0,
        preheat_signal_minutes=None, preheat_signal_c=None, precision_target_c=2 / 1.8,
    )  # fmt: skip
    return PointResult(TestPoint(index, mode, T(set_f), conversion_c=conversion_c if mode == CONV else None), m)


def info(adj_f, day, results, driver="121gw", probe="THS", oven=GE) -> SessionInfo:
    return SessionInfo(
        "t", DateTimeOffset.parse(f"2026-12-{day:02}T09:00:00+00:00"), "EEVblog 121GW", "ble", TempUnit.Fahrenheit, 15 / 1.8,
        AnalysisOptions(precision_c=2 / 1.8), [r.point for r in results], driver=driver, sensor=Sensor(probe, 1.5, 0.0),
        adjustment_c=None if adj_f is None else adj_f / 1.8, oven=oven,
    )  # fmt: skip


# The PHS925 as measured on 14 and 15 December 2026.
AT_ZERO = [point(1, BAKE, 350, 20), point(2, CONV, 350, -20.5), point(3, BAKE, 400, 17), point(4, CONV, 400, -17.1, None), point(5, BAKE, 450, 19.2)]
AT_MINUS_35 = [point(1, BAKE, 350, -16.1), point(2, CONV, 350, -54.4), point(3, BAKE, 400, -20.1), point(4, CONV, 400, -51.5), point(5, BAKE, 450, -17.5)]
# November's characterisation: 450 °F moved by 31.5 for +29, and 350 °F by −46.6.
ODD_BEFORE = [point(1, BAKE, 350, 14.3), point(2, BAKE, 450, 21.9)]
ODD_AFTER = [point(1, BAKE, 350, -32.3), point(2, BAKE, 450, 53.4)]


def save(root, i: SessionInfo, results) -> str:
    folder = root / "runs" / f"{i.started.wall():%Y-%m-%d} {len(os.listdir(root / 'runs'))}"
    folder.mkdir()
    (folder / "results.json").write_text(results_json(i, results), encoding="utf-8")
    return str(folder)


@pytest.fixture
def root(tmp_path):
    (tmp_path / "runs").mkdir()
    return tmp_path


def review(root, i, results):
    runs = gain_update.earlier_runs(str(root / "runs"), str(root / "runs" / "this"), i)
    return gain_update.review(gain_update.usable(i, results), runs, AdjustmentOptions.for_oven(i.oven, i.unit), i.oven.gains)


def test_two_runs_at_different_adjustments_measure_the_gain(root):
    save(root, info(0, 14, AT_ZERO), AT_ZERO)
    r = review(root, info(-35, 15, AT_MINUS_35), AT_MINUS_35)
    bake, conv = r.modes
    assert (round(bake.gain, 2), bake.saved, len(bake.setpoints)) == (1.05, 0.53, 3)
    # 400 °F convection isn't used: whether the conversion was on for it isn't known.
    assert (round(conv.gain, 2), len(conv.setpoints)) == (0.97, 1)
    assert r.changes and not r.suspect


def test_a_third_run_is_pooled_with_the_others(root):
    save(root, info(0, 14, AT_ZERO), AT_ZERO)
    save(root, info(-35, 15, AT_MINUS_35), AT_MINUS_35)
    third = [point(1, BAKE, 350, 4)]
    (bake,) = review(root, info(-18, 16, third), third).modes
    assert 1.0 <= bake.gain <= 1.05


def test_only_runs_that_can_be_compared_are_used(root):
    save(root, info(0, 1, AT_ZERO, probe="Fluke 80BK-A"), AT_ZERO)
    save(root, info(0, 2, AT_ZERO, driver="u1253b"), AT_ZERO)
    save(root, info(0, 3, AT_ZERO, driver="simulated"), AT_ZERO)
    save(root, info(None, 4, AT_ZERO), AT_ZERO)
    save(root, info(-35, 5, AT_MINUS_35), AT_MINUS_35)
    save(root, info(0, 6, AT_ZERO, oven=ovens.GENERIC), AT_ZERO)
    cut_short = [point(1, BAKE, 350, 20, reason=CompletionReason.Aborted)]
    save(root, info(0, 7, cut_short), cut_short)
    bad = save(root, info(0, 8, AT_ZERO), AT_ZERO)
    with open(os.path.join(bad, "results.json"), "w") as fh:
        fh.write("{ not json")
    assert review(root, info(-35, 15, AT_MINUS_35), AT_MINUS_35) is None


def test_adjustments_too_close_together_arent_offered(root):
    save(root, info(0, 14, AT_ZERO), AT_ZERO)
    near = [point(1, BAKE, 350, 17)]
    assert review(root, info(-3, 15, near), near) is None


def test_setpoints_that_disagree_make_the_gain_suspect(root):
    save(root, info(0, 14, ODD_BEFORE), ODD_BEFORE)
    r = review(root, info(29, 15, ODD_AFTER), ODD_AFTER)
    assert r.suspect and len(r.modes[0].odd) == 2


def offer(root, monkeypatch, adj_f, results, answer):
    """answer: True or False, or None to take the default."""
    asked = []

    def confirm(prompt, default=True, token=None):
        asked.append((prompt, default))
        return default if answer is None else answer

    monkeypatch.setattr(prompts, "confirm", confirm)
    out = io.StringIO()
    before = ui.use(ui.make(file=out, width=120, color_system=None))
    try:
        updated = offer_gain_update(info(adj_f, 15, results), results, str(root / "runs" / "this"), str(root / "runs"), str(root / "ovens"))
        if updated is not None:
            console_report.full(Report(updated, results))
    finally:
        ui.use(before)
    return updated, out.getvalue(), asked


def test_yes_saves_the_gains_and_the_report_uses_them(root, monkeypatch):
    save(root, info(0, 14, AT_ZERO), AT_ZERO)
    updated, out, asked = offer(root, monkeypatch, -35, AT_MINUS_35, None)
    assert asked == [("Update the gain saved for the GE Profile PHS925ST1SS?", True)]
    assert "2026-12-14 09:00, adjustment 0 °F" in out
    assert "350 °F: 1.03, 400 °F: 1.06, 450 °F: 1.05" in out
    assert round(ovens.find("ge-phs925", str(root / "ovens")).gains[BAKE].gain, 2) == 1.05
    (advice,) = Report(updated, AT_MINUS_35).advice()
    assert advice.gain_from_profile and round(advice.gain, 2) == 1.01
    assert "Bake runs 17.9 °F cold on average over 3 setpoints (worst 20.1 °F)." in out
    assert "hasn't been measured" not in out
    # Once saved, the same runs have nothing new to say.
    assert offer(root, monkeypatch, -35, AT_MINUS_35, None)[2] == []


def test_no_leaves_the_profile_alone(root, monkeypatch):
    save(root, info(0, 14, AT_ZERO), AT_ZERO)
    updated, out, _ = offer(root, monkeypatch, -35, AT_MINUS_35, False)
    assert updated is None and "left as it was" in out
    assert not (root / "ovens").exists()


def test_a_suspect_gain_isnt_saved_by_default(root, monkeypatch):
    save(root, info(0, 14, ODD_BEFORE), ODD_BEFORE)
    updated, out, asked = offer(root, monkeypatch, 29, ODD_AFTER, None)
    assert updated is None and asked[0][1] is False
    assert "Bake's setpoints disagree about the gain" in out
