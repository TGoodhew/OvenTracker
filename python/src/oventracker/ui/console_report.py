"""The results on the console (Ui/ConsoleReport.cs): one setpoint's summary, and the whole report's tables."""

from __future__ import annotations

from typing import Iterable, Sequence

from rich import box
from rich.text import Text

from ..analysis.adjustment_advisor import AdjustmentAdvice
from ..analysis.gain_update import GainReview
from ..analysis.session_summary import PointResult, Verdict, judge
from ..analysis.setpoint_analyzer import CompletionReason
from ..netfmt import fixed
from ..ovens import OvenProfile
from ..session.report import (
    CHANGE_IT_BY,
    COMPARISON_COLUMNS,
    DIAL_COLUMNS,
    POINT_COLUMNS,
    RESIDUAL_COLUMNS,
    SET_IT_TO,
    Report,
    aims_at,
    minutes,
    verdict_text,
)
from ..units import OvenMode, mode_name
from . import console as ui
from .dashboard import offset_markup
from .theme import color_of, mode_style, mode_text, pair_grid
from .widgets import Panel, Rule, cell, grid, table


def verdict_color(v: Verdict) -> str:
    return {Verdict.Accurate: "green", Verdict.Borderline: "yellow", Verdict.OutOfTolerance: "red"}.get(v, "grey")


def point_summary(report: Report, r: PointResult) -> None:
    c = ui.get()
    f = report.f
    m = r.metrics
    v = judge(m, report.info.tolerance_c)
    g = grid()
    if m.mean_c is not None:
        g.add_row(
            Text.from_markup("[grey]Result[/]"),
            Text.from_markup(
                f"[bold]{f.T(m.mean_c)}[/] ±{f.span(m.half_width_c if m.half_width_c is not None else 0)}  "
                f"{offset_markup(m.offset_c, report.info.tolerance_c, f)}  [{verdict_color(v)}]{verdict_text(v)}[/]"
            ),
        )
    else:
        g.add_row(Text.from_markup("[grey]Result[/]"), Text.from_markup("[grey]not enough steady data for a result[/]"))
    if m.swing_c is not None:
        g.add_row(
            Text.from_markup("[grey]Swing[/]"),
            Text(f"{f.span(m.swing_c)} peak to peak" + (f", {fixed(m.cycle_minutes, 1)} min cycle" if m.cycle_minutes is not None else "")),
        )
    g.add_row(Text.from_markup("[grey]Time[/]"), Text(f"{minutes(m.total_minutes)} ({report.reason_text(m)})"))
    if m.reason == CompletionReason.TimedOut and not m.met_precision:
        g.add_row("", Text.from_markup("[yellow]The mean did not settle within the time limit; treat this one with care.[/]"))
    c.print(
        Panel(
            g,
            header=mode_text(r.point.mode, f"{mode_name(r.point.mode)} {f.setpoint(r.point.setpoint_c)}{aims_at(r.point, f)}"),
            border=box.ROUNDED,
            border_style=verdict_color(v),
        )
    )


def full(report: Report) -> None:
    """The whole report, for reading at the end of a run: the tables first, then what they mean, then what to set, so
    the answer is what's left on the screen. report.md has the same with the explanations in full."""
    c = ui.get()
    c.print(Rule("[orange1]Results[/]"))
    # The full row is too wide for most windows, so the console shows it as two tables, each mode's setpoints together.
    # How many cycles each used, and how the modes' swings and times compare, are in report.md.
    accuracy = [0, 1, 2, 3, 4, 5]
    behaviour = [0, 1, 6, 7, 8, 9, 10, 11]
    point_rows = sorted(report.point_rows(), key=lambda r: r[0].point.mode)
    _heading("How accurate it is")
    _by_mode(
        [POINT_COLUMNS[i] for i in accuracy],
        [[(cells[i], verdict_color(v) if i in (3, 5) else "") for i in accuracy] for _, v, cells in point_rows],
        no_wrap=True,
    )
    _heading("How it behaved")
    _by_mode([POINT_COLUMNS[i] for i in behaviour], [[(cells[i], "") for i in behaviour] for _, _, cells in point_rows], no_wrap=True)

    comparison = list(report.comparison_rows())
    if comparison:
        _heading("Bake against convection")
        shown = 5  # the rest is in the table above
        ct = table(COMPARISON_COLUMNS[:shown])
        for r in comparison:
            styles = ["", color_of(OvenMode.Bake), color_of(OvenMode.Convection), "bold", ""]
            ct.add_row(*(Text(x, style=style) for x, style in zip(r[:shown], styles)))
        c.print(ct)

    modes = list(report.mode_findings())
    if modes:
        c.print()
        c.print(Rule("[orange1]What it means[/]"))
        for m in modes:
            c.print()
            c.print(f"{mode_text(m.mode)} [{'green' if m.within else 'red'}]{ui.escape(m.average)}[/]")
            _bullets(x for x in (m.shape, m.swing) if x is not None)
    conversion = report.conversion_finding()
    if conversion is not None:
        c.print()
        c.print(Panel(Text(conversion), header="[yellow]Convection conversion[/]", border=box.ROUNDED, border_style="yellow"))

    advice = report.advice()
    if not advice:
        return
    c.print()
    c.print(Rule("[orange1]Best adjustment[/]"))
    for a in advice:
        _adjustment(report, a)
    steps = report.how_to_adjust()
    if steps is not None and any(report.changes_anything(a) for a in advice):
        _heading(f"To set it on the {report.info.oven.name}")  # type: ignore[union-attr]
        _pairs((f"[orange1]{i + 1}.[/]", step) for i, step in enumerate(steps))


def _adjustment(report: Report, a: AdjustmentAdvice) -> None:
    """One recommendation: what to set, in a panel; what to know about it; and what it does at each setpoint."""
    c = ui.get()
    residuals = report.residual_rows(a)
    good = all(r[-1] != "No" or (a.first is not None and r[0] != mode_name(a.first)) for r in residuals)
    what = grid()
    for label, value in report.advice_summary(a):
        shown = f"[bold][green]{ui.escape(value)}[/][/]" if label in (SET_IT_TO, CHANGE_IT_BY) else ui.escape(value)
        what.add_row(Text.from_markup(f"[grey]{ui.escape(label)}[/]"), Text.from_markup(shown))
    _heading(report.scope(a))
    c.print(Panel(what, border=box.ROUNDED, border_style="green" if good else "yellow"))
    c.print()
    _bullets(report.advice_details(a, steps=False))

    # The setting that makes up for what's left goes on the same row, where any setpoint needs one.
    _heading("After adjusting" if report.changes_anything(a) else "As it is")
    dial = {(r[0], r[1]): r[2] for r in report.dial_rows(a)}
    rows = []
    for r in residuals:
        color = {"Yes": "green", "No": "red"}.get(r[-1], "yellow")
        row = [(x, color if i in (3, len(r) - 1) else "") for i, x in enumerate(r)]
        if dial:
            needed = dial.get((r[0], r[1]))
            row.append((needed, "bold") if needed is not None else (r[1], "grey"))
        rows.append(row)
    _by_mode([*RESIDUAL_COLUMNS, DIAL_COLUMNS[2]] if dial else RESIDUAL_COLUMNS, rows)


def gains(report: Report, review: GainReview, oven: OvenProfile) -> None:
    """The gains this run and the earlier ones measure, beside the saved ones, before asking whether to update them."""
    c = ui.get()
    f = report.f
    c.print(Rule("[orange1]How far the adjustment moves your oven[/]"))
    c.print()
    runs = "the earlier run" if len(review.runs) == 1 else f"the {len(review.runs)} earlier runs"
    c.print(f"The gain is how many degrees the oven moves for each degree of adjustment. This run and {runs} at other settings measure it:")
    for r in review.runs:
        at = " and ".join(dict.fromkeys(report.adjustment(p.adjustment_c) for p in r.points))
        c.print(f"  [grey]{r.started.wall():%Y-%m-%d %H:%M}, adjustment {ui.escape(at)}[/]")
    c.print()
    t = table(["Mode", "Saved", "Measured", "±95 %", "At each setpoint"])
    for m in review.modes:
        t.add_row(
            Text(mode_name(m.mode), style=mode_style(mode_name(m.mode))),
            Text(fixed(m.saved, 2) if m.saved is not None else "none"),
            Text.from_markup(f"[bold][{'yellow' if m.suspect else 'green'}]{fixed(m.gain, 2)}[/][/]"),
            Text(fixed(m.half_width, 2)),
            Text(", ".join(f"{f.setpoint(sp)}: {fixed(g, 2)}" for sp, g in m.setpoints)),
        )
    c.print(t)
    for m in review.modes:
        if m.suspect:
            why = "setpoints disagree about the gain" if m.odd else "gain should be near 1"
            c.print(f"[yellow]{mode_name(m.mode)}'s {why}, so one of the measurements may be bad. It's safer not to save it.[/]")
    c.print()


def _heading(text: str) -> None:
    """A table's heading, with a blank line above it."""
    c = ui.get()
    c.print()
    c.print(f"[bold]{ui.escape(text)}[/]")


def _by_mode(headers: Sequence[str], rows: Sequence[Sequence[tuple[str, str]]], no_wrap: bool = False) -> None:
    """A table whose rows start with the mode: it's named once, and a blank row parts it from the next. Each cell is
    its text and its style."""
    t = table(headers, no_wrap=no_wrap)
    mode: str | None = None
    for r in rows:
        if mode is not None and r[0][0] != mode:
            t.add_row(*("" for _ in r))
        first = cell("" if r[0][0] == mode else r[0][0], style=mode_style(r[0][0]), fold=no_wrap)
        t.add_row(first, *(cell(x, style=style, fold=no_wrap) for x, style in r[1:]))
        mode = r[0][0]
    ui.get().print(t)


def _bullets(lines: Iterable[str]) -> None:
    _pairs(("[grey]•[/]", line) for line in lines)


def _pairs(lines: Iterable[tuple[str, str]]) -> None:
    """Lines with a mark in front, wrapped text lining up under the text rather than the mark."""
    ui.get().print(pair_grid((mark, ui.escape(text)) for mark, text in lines))
