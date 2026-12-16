"""The screen before a run, and what the colours mean (the C# app's StartScreenTests). Both check testdata/screens."""

from __future__ import annotations

import io
import os

import pytest

import conftest  # noqa: F401  (puts python/src on the path)

pytest.importorskip("rich")

from oventracker import ovens  # noqa: E402
from oventracker.analysis.session_summary import TestPoint  # noqa: E402
from oventracker.analysis.setpoint_analyzer import AnalysisOptions  # noqa: E402
from oventracker.ui import console as ui  # noqa: E402
from oventracker.ui import start_screen, theme  # noqa: E402
from oventracker.units import OvenMode, TempUnit, UnitFormatter  # noqa: E402

F = UnitFormatter(TempUnit.Fahrenheit)
SCREENS = os.path.join(os.path.dirname(__file__), "..", "..", "testdata", "screens")


def T(f: float) -> float:
    return (f - 32) / 1.8


def show(width: int, write) -> str:
    buffer = io.StringIO()
    before = ui.use(ui.make(file=buffer, width=width, color_system=None))
    try:
        write()
    finally:
        ui.use(before)
    return "\n".join(line.rstrip() for line in buffer.getvalue().split("\n")).rstrip() + "\n"


def screen(conversion: bool | None, status: str | None = None) -> None:
    start_screen.write(
        F,
        [(TestPoint(1, OvenMode.Bake, T(350)), status), (TestPoint(2, OvenMode.Convection, T(350)), None if status is None else "to do")],
        carrying_on=None if status is None else "a run: 1 of 2 setpoints done.",
        alternates=True,
        adjustment="−18 °F",
        priority=OvenMode.Bake,
        options=AnalysisOptions(precision_c=2 / 1.8),
        hottest_c=T(350),
        conversion=start_screen.conversion_note(ovens.GE_PHS925, conversion, F),
    )


@pytest.mark.parametrize(("file", "width"), [("start-80.txt", 80), ("start-120.txt", 120)])
def test_the_start_screen_is_as_expected(file, width):
    def write():
        screen(None)
        start_screen.warm(F, T(128), T(80), None, T(70))

    with open(os.path.join(SCREENS, file), encoding="utf-8") as expected:
        assert show(width, write) == expected.read()


def test_it_doesnt_say_how_to_turn_off_a_conversion_that_is_off():
    off = show(100, lambda: screen(False))
    assert "Off (--conversion off)" in off
    assert "CON OFF" not in off
    assert "25 °F below each setting" in show(100, lambda: screen(True))
    assert "(often by 25 °F)" in start_screen.conversion_note(ovens.DEFAULT, None, F)[0]


def test_resuming_shows_what_is_done():
    shown = show(100, lambda: screen(False, "[green]done[/]"))
    assert "Carrying on a run: 1 of 2 setpoints done." in shown
    assert "done" in shown and "to do" in shown


def test_the_colours_mean_the_same_everywhere():
    assert theme.mode_text(OvenMode.Bake) == "[bake]Bake[/]"
    assert theme.mode_style("Convection") == "convection" and theme.mode_style("Other") == "bold"
    assert theme.verdicts("Bake 350 °F is done: +20.0 °F, Out of tolerance.") == "Bake 350 °F is done: +20.0 °F, [red]Out of tolerance[/]."
