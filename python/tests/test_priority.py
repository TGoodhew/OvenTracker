"""--priority: the mode to get right when bake and convection share one adjustment (the C# app's PriorityTests)."""

from __future__ import annotations

from dataclasses import replace

import pytest

import conftest  # noqa: F401  (puts python/src on the path)

pytest.importorskip("rich")

from oventracker import ovens  # noqa: E402
from oventracker.analysis.adjustment_advisor import AdjustmentOptions, AdjustPoint, advise  # noqa: E402
from oventracker.commands.run import RunSettings, save_priority  # noqa: E402
from oventracker.jsonio import DateTimeOffset  # noqa: E402
from oventracker.units import OvenMode, TempUnit  # noqa: E402

BAKE, CONV, F = OvenMode.Bake, OvenMode.Convection, TempUnit.Fahrenheit
WHEN = DateTimeOffset.parse("2026-12-15T12:00:00-08:00")
GE = replace(ovens.GE_PHS925, gains={BAKE: ovens.MeasuredGain(1.05, 0.02, WHEN), CONV: ovens.MeasuredGain(0.97, 0.04, WHEN)})


def p(mode, set_f, offset_f):
    return AdjustPoint(mode, (set_f - 32) / 1.8, offset_f / 1.8, 1 / 1.8, -35 / 1.8)


# The PHS925 as measured on 15 December 2026, at -35 °F.
BAKES = [p(BAKE, 350, -16.1), p(BAKE, 400, -20.1), p(BAKE, 450, -17.5)]
CONVS = [p(CONV, 350, -54.4), p(CONV, 400, -51.5), p(CONV, 450, -51.5)]


def options(first, **changes):
    return replace(AdjustmentOptions.for_oven(replace(GE, priority_mode=first), F), **changes)


@pytest.mark.parametrize(("first", "want_f"), [(None, -1), (BAKE, -18), (CONV, 19)])
def test_the_adjustment_fits_the_mode_put_first(first, want_f):
    (a,) = advise(BAKES + CONVS, options(first), -35 / 1.8)
    assert a.new_setting_c * 1.8 == pytest.approx(want_f)
    assert a.first == first
    assert len(a.residuals) == 6  # the other mode is still shown


def test_a_priority_that_wasnt_measured_changes_nothing():
    (a,) = advise(CONVS, options(BAKE), -35 / 1.8)
    (balanced,) = advise(CONVS, options(None), -35 / 1.8)
    assert a.first is None
    assert a.change_c == balanced.change_c


def test_separate_adjustments_ignore_it():
    advice = advise(BAKES + CONVS, options(BAKE, shared_across_modes=False), -35 / 1.8)
    assert [round(a.new_setting_c * 1.8) for a in advice] == [-18, 19]
    assert all(a.first is None for a in advice)


def test_the_option_overrides_the_oven():
    bake_first = replace(GE, priority_mode=BAKE)
    assert RunSettings().build_options(F, None, bake_first).priority_mode == BAKE
    assert RunSettings(priority="both").build_options(F, None, bake_first).priority_mode is None
    assert RunSettings(priority="Convection").build_options(F, None, bake_first).priority_mode == CONV
    # Saved options keep their own, unless an oven is chosen again.
    saved = AdjustmentOptions.for_oven(GE, F)
    assert RunSettings().build_options(F, saved, bake_first).priority_mode is None
    assert RunSettings(oven="ge-phs925").build_options(F, saved, bake_first).priority_mode == BAKE
    assert "--priority" in RunSettings(priority="broil").validate()


def test_it_is_saved_with_the_options():
    assert AdjustmentOptions.from_json(options(BAKE).to_json()).priority_mode == BAKE
    assert AdjustmentOptions.from_json(options(None).to_json()).priority_mode is None


def test_run_remembers_it_without_losing_what_else_is_saved(tmp_path):
    folder = str(tmp_path)
    ovens.save(GE, folder)
    older = replace(GE, gains=None)  # a resumed run's copy
    assert "puts [bake]bake[/] first" in save_priority(older, BAKE, folder)
    now = ovens.find("ge-phs925", folder)
    assert now.priority_mode == BAKE
    assert now.gains[BAKE].gain == 1.05
    assert save_priority(older, BAKE, folder) is None  # nothing changed
    assert "equally" in save_priority(older, None, folder)
    assert ovens.find("ge-phs925", folder).priority_mode is None
    assert "generic" in save_priority(ovens.find("generic", folder), BAKE, folder)
