"""The oven's own convection conversion (#72): recorded for each convection setpoint, allowed for in the analysis,
and flagged in the report when no one confirmed it off (the C# app's ConvectionConversionTests)."""

from __future__ import annotations

import json
from dataclasses import replace
from pathlib import Path

import pytest

from oventracker import ovens
from oventracker.analysis.session_summary import TestPoint
from oventracker.commands import run as run_command
from oventracker.commands.analyze import load, parse_points, with_conversion
from oventracker.commands.run import build_plan, conversion_reminder, parse_on_off
from oventracker.jsonio import dumps
from oventracker.session.recording import replay
from oventracker.session.report import TYPICAL_CONVERSION_C, Report, conversion_for
from oventracker.session.reset_waiter import MARGIN, target_for
from oventracker.units import OvenMode, TempUnit, UnitFormatter

CONVERSION_25F = 25 / 1.8
F350 = (350 - 32) / 1.8
F400 = (400 - 32) / 1.8
REAL_RUN = Path(__file__).resolve().parents[2] / "testdata" / "runs" / "real-2026-12-14-conversion"


def test_a_convection_point_with_the_conversion_on_aims_below_its_setting():
    on = TestPoint(2, OvenMode.Convection, F350, conversion_c=CONVERSION_25F)
    assert on.conversion_on
    assert on.target_c == pytest.approx(F350 - CONVERSION_25F, abs=1e-9)
    off = replace(on, conversion_c=0.0)
    assert not off.conversion_on and off.target_c == F350
    unknown = replace(on, conversion_c=None)
    assert not unknown.conversion_on and unknown.target_c == F350


def test_the_conversion_is_saved_with_the_plan_but_the_target_is_not():
    text = dumps(TestPoint(2, OvenMode.Convection, F350, conversion_c=CONVERSION_25F).to_json())
    assert '"conversionC"' in text
    assert "target" not in text
    back = TestPoint.from_json(json.loads(text))
    assert back.conversion_c == pytest.approx(CONVERSION_25F, abs=1e-12)
    # A point without one, as every run made before #72 has, leaves it out.
    assert "conversion" not in dumps(TestPoint(1, OvenMode.Bake, F350).to_json())


@pytest.mark.parametrize("text, expected", [("on", True), ("ON", True), ("yes", True), ("off", False), (" Off ", False), ("no", False)])
def test_the_conversion_option_is_read_as_on_or_off(text: str, expected: bool):
    assert parse_on_off(text) is expected


@pytest.mark.parametrize("text", ["", "maybe", "25"])
def test_anything_else_isnt_a_conversion_setting(text: str):
    assert parse_on_off(text) is None


def test_the_amount_is_the_ovens_own_or_the_usual_one():
    assert conversion_for(ovens.find("ge-phs925")) == pytest.approx(25 / 1.8, abs=1e-9)
    assert conversion_for(ovens.DEFAULT) == TYPICAL_CONVERSION_C
    assert conversion_for(None) == TYPICAL_CONVERSION_C
    # An oven described without one: it has none.
    assert conversion_for(replace(ovens.DEFAULT, key="my-oven", name="My oven", convection_conversion_c=None)) is None


def test_a_replay_measures_a_convection_point_against_what_the_oven_aimed_at():
    run = load(str(REAL_RUN))
    assert run is not None
    as_recorded = replay(run.csv, run.info.options, run.info.plan)
    plan, error = with_conversion(run.info.plan, [2], CONVERSION_25F)
    assert error is None
    allowed_for = replay(run.csv, run.info.options, plan)

    before = next(r for r in as_recorded if r.point.index == 2)
    after = next(r for r in allowed_for if r.point.index == 2)
    # The same readings, the same mean; the offset is against 325 °F, not 350 °F.
    assert after.metrics.mean_c == pytest.approx(before.metrics.mean_c, abs=1e-6)
    assert after.metrics.offset_c == pytest.approx(before.metrics.offset_c + CONVERSION_25F, abs=1e-6)
    assert after.metrics.setpoint_c == pytest.approx(F350 - CONVERSION_25F, abs=1e-9)
    assert after.point.conversion_c == pytest.approx(CONVERSION_25F, abs=1e-9)
    # Bake isn't touched.
    bake_before = next(r for r in as_recorded if r.point.index == 1)
    bake_after = next(r for r in allowed_for if r.point.index == 1)
    assert bake_after.metrics.offset_c == bake_before.metrics.offset_c
    assert bake_after.point.conversion_c is None


def test_the_report_flags_a_cold_convection_that_no_one_confirmed_wasnt_the_conversion():
    run = load(str(REAL_RUN))
    assert run is not None
    report = Report(run.info, replay(run.csv, run.info.options, run.info.plan))
    finding = report.conversion_finding()
    assert finding is not None
    assert "no one confirmed the GE Profile PHS925ST1SS's convection conversion was off" in finding
    assert "--conversion-was-on" in finding
    assert finding in list(report.findings())

    # Confirmed off: then the cold convection is the oven's, and there's nothing to say.
    off = [replace(p, conversion_c=0.0) if p.mode == OvenMode.Convection else p for p in run.info.plan]
    confirmed = Report(replace(run.info, plan=off), replay(run.csv, run.info.options, off))
    assert confirmed.conversion_finding() is None

    # Nor for a simulated oven, which has no conversion.
    simulated = Report(replace(run.info, driver="simulated"), replay(run.csv, run.info.options, run.info.plan))
    assert simulated.conversion_finding() is None


def test_the_report_says_which_setpoints_were_measured_with_the_conversion_on():
    run = load(str(REAL_RUN))
    assert run is not None
    plan, _ = with_conversion(run.info.plan, [], CONVERSION_25F)
    info = replace(run.info, plan=plan)
    results = [replace(r, point=next(p for p in plan if p.index == r.point.index)) for r in replay(run.csv, info.options, plan)]
    report = Report(info, results)
    assert report.conversion_finding() == (
        "Convection 350 °F (aiming at 325 °F) was measured with the GE Profile PHS925ST1SS's convection conversion on, so its offset is "
        "against what the oven was aiming at, not the setting. For a characterisation, turn the conversion off and measure it again."
    )
    rows = {r.point.index: cells for r, _, cells in report.point_rows()}
    assert rows[2][1] == "350 °F (conversion on: aims at 325 °F)"
    assert rows[1][1] == "350 °F"
    # The advice works from what the oven aimed at.
    conv = [p for p in report.adjust_points() if p.mode == OvenMode.Convection]
    assert conv[0].setpoint_c == pytest.approx(F350 - CONVERSION_25F, abs=1e-9)


def test_a_named_setpoint_must_be_a_convection_one():
    plan = build_plan([OvenMode.Bake, OvenMode.Convection], [F350, F400], False)
    _, bake = with_conversion(plan, [1, 2], CONVERSION_25F)
    assert bake == "the run has no convection setpoint 1 (its convection setpoints are 2, 4)"
    _, missing = with_conversion(plan, [9], CONVERSION_25F)
    assert "no convection setpoint 9" in missing  # type: ignore[operator]

    every, none = with_conversion(plan, [], CONVERSION_25F)
    assert none is None
    assert [p.conversion_c for p in every] == [None, CONVERSION_25F, None, CONVERSION_25F]
    some, _ = with_conversion(plan, [4], 0.0)
    assert [p.conversion_c for p in some] == [None, None, None, 0.0]

    assert with_conversion([], [], CONVERSION_25F)[1] is not None


@pytest.mark.parametrize("text, expected", [("all", []), ("ALL", []), ("2,4", [2, 4]), ("2-4", [2, 3, 4])])
def test_setpoints_for_the_conversion_are_all_or_numbers(text: str, expected: list[int]):
    assert parse_points(text) == expected


def test_a_convection_prompt_reminds_to_check_the_conversion():
    f = UnitFormatter(TempUnit.Fahrenheit)
    ge = ovens.find("ge-phs925")
    assert ge is not None
    point = TestPoint(2, OvenMode.Convection, F400)
    steps = (
        "Check the GE Profile PHS925ST1SS's convection conversion is off. To turn it off: 1. Touch BAKE and BROIL HI/LO at the same time "
        "until the display shows SF. 2. Touch CONVECTION COOK until the display shows CON OFF. 3. Touch START."
    )
    assert conversion_reminder(ge, 0.0, point, f) == steps
    assert conversion_reminder(ge, None, point, f) == steps
    assert conversion_reminder(ge, CONVERSION_25F, point, f) == "Convection conversion on: the oven aims at 375 °F, and the app allows for it."
    assert conversion_reminder(ovens.DEFAULT, 0.0, point, f) == "Check the oven's convection conversion is off."
    assert conversion_reminder(replace(ovens.DEFAULT, key="my-oven", name="My oven", convection_conversion_c=None), 0.0, point, f) is None


def test_the_reset_wait_cools_to_what_the_oven_aimed_at_before():
    plan = [TestPoint(1, OvenMode.Convection, F400, conversion_c=CONVERSION_25F), TestPoint(2, OvenMode.Bake, F350)]
    assert target_for(plan, plan[1], 22) == pytest.approx(F400 - CONVERSION_25F + MARGIN, abs=1e-9)


def _ask(monkeypatch, oven, answers: list[str]):
    """ask_conversion, answering the questions in turn; returns the answer and what was shown."""
    from oventracker.ui import console as ui
    from oventracker.ui import prompts

    given = iter(answers)
    monkeypatch.setattr(prompts, "selection", lambda title, choices, converter=str, token=None: next(given))
    shown: list[str] = []
    console = ui.get()
    monkeypatch.setattr(console, "print", lambda *a, **k: shown.append(" ".join(str(getattr(x, "plain", x)) for x in a)))
    answer = run_command.ask_conversion(oven, CONVERSION_25F, UnitFormatter(TempUnit.Fahrenheit))
    return answer, "\n".join(shown)


def test_off_on_and_not_sure_are_the_answers(monkeypatch):
    ge = ovens.find("ge-phs925")
    assert _ask(monkeypatch, ge, ["off"])[0] == 0.0
    assert _ask(monkeypatch, ge, ["on"])[0] == pytest.approx(CONVERSION_25F)
    # Not sure: the steps again, and the question again.
    answer, shown = _ask(monkeypatch, ge, ["not sure", "off"])
    assert answer == 0.0
    assert "To check it: To turn it off on the GE Profile PHS925ST1SS:" in shown
    # For an oven the app doesn't know, not sure leaves it unknown.
    answer, shown = _ask(monkeypatch, ovens.DEFAULT, ["not sure"])
    assert answer is None
    assert "Convection conversion: not known." in shown
