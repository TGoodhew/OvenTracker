"""What ``run`` shows before it starts: the plan, what to do first, and what to do while it runs (Ui/StartScreen.cs)."""

from __future__ import annotations

import re
from typing import Iterable, Sequence

from rich import box

from ..analysis.session_summary import TestPoint
from ..analysis.setpoint_analyzer import AnalysisOptions
from ..ovens import OvenProfile
from ..session.report import TYPICAL_CONVERSION_C
from ..units import OvenMode, UnitFormatter, mode_name
from . import console as ui
from .theme import StepList, key, mode_text, pair_grid
from .widgets import Panel, Rule, markup, rows, table


def write(
    f: UnitFormatter,
    plan: Sequence[tuple[TestPoint, str | None]],
    *,
    carrying_on: str | None,
    alternates: bool,
    adjustment: str | None,
    priority: OvenMode | None,
    options: AnalysisOptions,
    hottest_c: float | None,
    conversion: tuple[str, StepList | None] | None,
) -> None:
    """``plan``: each setpoint and, when resuming, whether it's done, to do or to be measured again (markup).
    ``carrying_on``: when resuming, the folder and how much is done. ``adjustment``: the oven's now, None when not
    known. ``priority``: the mode the best adjustment puts first. ``hottest_c``: the highest setpoint still to measure.
    ``conversion``: ``conversion_note``, or None for nothing."""
    c = ui.get()
    _section("This run")
    if carrying_on is not None:
        c.print(f"[bold]Carrying on[/] {ui.escape(carrying_on)}")
    resuming = any(status is not None for _, status in plan)
    t = table(["#", "Mode", "Setting"] + ([""] if resuming else []))
    for p, status in plan:
        row = [f"[grey]{p.index}[/]", mode_text(p.mode), f"[bold]{ui.escape(f.setpoint(p.setpoint_c))}[/]"] + ([status or ""] if resuming else [])
        t.add_row(*(markup(x) for x in row))
    c.print(t)
    about: list[tuple[str, str]] = []
    if alternates:
        about.append(
            ("Order", f"{mode_text(OvenMode.Bake)} and {mode_text(OvenMode.Convection, 'convection')} in turn, so they're compared like for like.")
        )
    now = "Not known" if adjustment is None else f"[bold]{ui.escape(adjustment)}[/] now"
    best = "." if priority is None else f". The best will put {mode_text(priority, mode_name(priority).lower())} first [grey]([cyan]--priority[/] changes it)[/]."
    about.append(("Adjustment", now + best))
    about.append(
        (
            "Measuring",
            f"At least [bold]{options.min_cycles}[/] thermostat cycles, until the mean is known to [bold]±{ui.escape(f.span(options.precision_c))}[/].",
        )
    )
    about.append(("Time", "About an hour for the first from cold, then 20–45 min each."))
    _labelled(about)

    _section("Before you start")
    before = [
        ("Probe", "[bold]Centre of the middle shelf[/], tip hanging clear of racks and walls."),
        ("Lead", "Clip to a rack, then out under the door seal. Meter stays outside."),
    ]
    if hottest_c is not None:
        before.append(("Insulation", f"The probe's must be rated for [bold]{ui.escape(f.setpoint(hottest_c))}[/], the highest setpoint."))
    if conversion is not None:
        before.append(("Conversion", re.sub("--conversion (on|off)", r"[cyan]\g<0>[/]", ui.escape(conversion[0]))))
    _labelled(before)
    if conversion is not None and conversion[1] is not None:
        c.print()
        c.print(conversion[1].render())

    _section("While it runs")
    c.print(
        pair_grid(
            [
                ("[grey]Door[/]", "Keep it shut while a setpoint is being measured."),
                (key("R R"), "If the door gets opened: restarts the setpoint."),
                (key("P"), "When the oven says it's preheated: the report shows how true that was."),
            ]
        )
    )
    c.print()


def conversion_note(oven: OvenProfile, given: bool | None, f: UnitFormatter) -> tuple[str, StepList | None]:
    """What to say about the oven's convection conversion before measuring convection, when it isn't asked about: what
    ``--conversion`` said (``given``), or else to turn it off, with the steps if the profile has them."""
    amount = f.span(oven.convection_conversion_c if oven.convection_conversion_c is not None else TYPICAL_CONVERSION_C, 0)
    if given is True:
        return f"On (--conversion on), so convection is measured against {amount} below each setting.", None
    if given is False:
        return "Off (--conversion off), so convection is measured against the setting itself.", None
    if oven.convection_conversion_c is None:
        return f"If your oven lowers convection settings by itself (often by {amount}), turn that off, or give --conversion on.", None
    return (
        f"The {oven.name} lowers convection settings by about {amount} by itself. Turn that off, or give --conversion on.",
        StepList.of(oven, oven.how_to_turn_off_conversion, "To turn the conversion off"),
    )


def warm(f: UnitFormatter, oven_c: float, cold_c: float, ambient_c: float | None, assumed_c: float) -> None:
    """The oven is warm, and the first setpoint is meant to start from cold: what can be done, and what it costs."""
    room = (
        f"[grey]Room temperature: {ui.escape(f.T(ambient_c, 0))}.[/]"
        if ambient_c is not None
        else f"[grey]Room temperature is taken as {ui.escape(f.T(assumed_c, 0))}. If it isn't, give it with [cyan]--ambient[/].[/]"
    )
    choices = pair_grid(
        [
            ("[bold]Let it cool[/]", f"Press {key('W')} on the next screen. The app predicts how long it takes."),
            ("[bold]Start now[/]", "Changes the first setpoint's warm-up figures, not its mean."),
        ]
    )
    ui.get().print(
        Panel(
            rows(
                markup(f"The oven is at [bold][yellow]{ui.escape(f.T(oven_c, 0))}[/][/]. A cold start is below [bold]{ui.escape(f.T(cold_c, 0))}[/]."),
                markup(""),
                choices,
                markup(""),
                markup(room),
            ),
            header="[yellow]Warm oven[/]",
            border=box.ROUNDED,
            border_style="yellow",
        )
    )


def _section(title: str) -> None:
    c = ui.get()
    c.print()
    c.print(Rule(f"[orange1]{title}[/]"))


def _labelled(lines: Iterable[tuple[str, str]]) -> None:
    ui.get().print(pair_grid((f"[grey]{label}[/]", text) for label, text in lines))
