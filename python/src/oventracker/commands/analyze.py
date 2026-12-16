"""analyze: re-runs the analysis over saved runs, alone or together (Commands/AnalyzeCommand.cs)."""

from __future__ import annotations

import json
import os
import sys
from dataclasses import dataclass, field, replace
from typing import Callable, TextIO

from .. import __version__, ovens
from ..analysis.characterisation import Characterisation
from ..analysis.session_summary import PointResult, TestPoint, judge
from ..analysis.setpoint_analyzer import AnalysisOptions
from ..jsonio import DateTimeOffset, dumps
from ..meter.simulated import DRIVER_NAME as SIMULATED
from ..ovens import OvenProfile
from ..session.recording import SessionInfo, replay, results_json
from ..session.report import TYPICAL_CONVERSION_C, Report, conversion_for, verdict_text
from ..units import OvenMode, TempUnit, UnitFormatter, mode_name
from .shared import SharedSettings


@dataclass
class AnalyzeSettings(SharedSettings):
    paths: list[str] = field(default_factory=list)
    precision: float | None = None
    tolerance: float | None = None
    min_cycles: int | None = None
    out: str | None = None
    save_gains: bool = False
    conversion_was_on: str | None = None
    conversion_was_off: str | None = None

    def validate(self) -> str | None:
        error = super().validate()
        if error is not None:
            return error
        if not self.paths:
            return "Give at least one run's folder."
        for p in self.paths:
            if not os.path.isfile(p) and not os.path.isdir(p):
                return f"No such file or folder: {p}"
        for name, text in (("--conversion-was-on", self.conversion_was_on), ("--conversion-was-off", self.conversion_was_off)):
            if text is None:
                continue
            points = parse_points(text)
            if points is None:
                return f"{name} must be all, or setpoint numbers or ranges, e.g. 2,4."
            if points and len(self.paths) > 1:
                return f"{name} with several runs can only be all: the setpoint numbers are each run's own."
        if self.conversion_was_on is not None and self.conversion_was_off is not None:
            on, off = parse_points(self.conversion_was_on), parse_points(self.conversion_was_off)
            if not on or not off or set(on) & set(off):
                return "--conversion-was-on and --conversion-was-off can't both name the same setpoints."
        return None


def parse_points(text: str) -> list[int] | None:
    """``all`` (an empty list: every convection setpoint), or setpoint numbers and ranges. None if neither."""
    from .run import parse_indexes

    return [] if text.strip().lower() == "all" else parse_indexes(text)


def with_conversion(plan: list[TestPoint], points: list[int], conversion_c: float) -> tuple[list[TestPoint], str | None]:
    """The plan with the convection conversion set to ``conversion_c`` for the convection setpoints in ``points``
    (all of them when empty). The error names any that aren't the plan's convection setpoints."""
    if not plan:
        return plan, "the run has no session.json, so its setpoints aren't known"
    not_convection = [i for i in points if all(p.index != i or p.mode != OvenMode.Convection for p in plan)]
    if not_convection:
        conv = ", ".join(str(p.index) for p in plan if p.mode == OvenMode.Convection)
        return plan, f"the run has no convection setpoint {', '.join(str(i) for i in not_convection)} (its convection setpoints are {conv})"
    return [
        replace(p, conversion_c=conversion_c) if p.mode == OvenMode.Convection and (not points or p.index in points) else p for p in plan
    ], None


def apply_conversion(runs: list[SavedRun], s: AnalyzeSettings) -> str | None:
    """A convection conversion the runs didn't record (or recorded wrongly), as --conversion-was-on/-off give it, put
    into each run's plan. The error, if any, to show."""
    for text, on in ((s.conversion_was_on, True), (s.conversion_was_off, False)):
        if text is None:
            continue
        points = parse_points(text)
        assert points is not None
        for i, run in enumerate(runs):
            if on:
                chosen = ovens.find(s.oven)
                amount = conversion_for(chosen if chosen is not None else run.info.oven)
                amount_c = amount if amount is not None else TYPICAL_CONVERSION_C
            else:
                amount_c = 0.0
            plan, error = with_conversion(run.info.plan, points, amount_c)
            if error is not None:
                return f"{'--conversion-was-on' if on else '--conversion-was-off'}: {error}."
            runs[i] = replace(run, info=replace(run.info, plan=plan))
    return None


@dataclass(frozen=True)
class SavedRun:
    """One saved run: its folder, its readings and its session."""

    folder: str
    csv: str
    info: SessionInfo


def _write_text(path: str, text: str) -> None:
    """File.WriteAllText: UTF-8 without a BOM, the text as it is."""
    with open(path, "w", encoding="utf-8", newline="") as fh:
        fh.write(text)


def _creation_time(path: str) -> DateTimeOffset:
    st = os.stat(path)
    ts = getattr(st, "st_birthtime", None)
    if ts is None:
        ts = st.st_ctime if sys.platform == "win32" else st.st_mtime
    return DateTimeOffset.from_timestamp_local(ts)


def load(path: str) -> SavedRun | None:
    is_dir = os.path.isdir(path)
    directory = path if is_dir else os.path.dirname(os.path.abspath(path))
    csv = os.path.join(path, "readings.csv") if is_dir else path
    if not os.path.isfile(csv):
        return None
    session_path = os.path.join(directory, "session.json")
    if os.path.isfile(session_path):
        with open(session_path, encoding="utf-8-sig") as fh:
            info = SessionInfo.from_json(json.load(fh))
    else:
        # No session.json: take it as a °F oven with run's defaults for one (2 °F precision, 15 °F tolerance).
        info = SessionInfo(
            __version__,
            _creation_time(csv),
            "unknown meter",
            "?",
            TempUnit.Fahrenheit,
            15 / 1.8,
            AnalysisOptions(precision_c=2 / 1.8),
            [],
        )
    return SavedRun(directory, csv, info)


def _latest(runs: list[SavedRun]) -> SavedRun:
    """runs.OrderBy(r => r.Info.Started).Last(): the latest, the last given of any tie."""
    return sorted(runs, key=lambda r: r.info.started.utc_ticks)[-1]


def combine(
    runs: list[SavedRun], options: Callable[[SessionInfo], AnalysisOptions], adjustment_c: float | None
) -> tuple[SessionInfo, list[PointResult]]:
    """The runs' results, together. With several runs, each point carries its run's adjustment, and the latest
    run's session (and adjustment) stands for the whole. ``adjustment_c`` (--adjustment): for a single run, the
    adjustment it had (over what it recorded); for several, the adjustment of those that recorded none."""
    if len(runs) == 1:
        first = runs[0].info
        only = replace(first, adjustment_c=adjustment_c if adjustment_c is not None else first.adjustment_c)
        # Points keep the plan's adjustment (a characterise run has two), in the plan's order, as `run` writes them.
        replayed = []
        for r in replay(runs[0].csv, options(only), only.plan):
            planned = next((p for p in only.plan if p.index == r.point.index), None)
            replayed.append(replace(r, point=planned if planned is not None else r.point))
        replayed.sort(key=lambda r: r.point.index)
        return only, replayed

    ordered = sorted(runs, key=lambda r: r.info.started.utc_ticks)
    results: list[PointResult] = []
    for run in ordered:
        if run.info.adjustment_c is not None:
            adj = run.info.adjustment_c
        else:
            adj = adjustment_c if adjustment_c is not None else 0.0
        for r in sorted(replay(run.csv, options(run.info), run.info.plan), key=lambda r: r.point.index):
            # A point keeps the adjustment its plan gave it (a characterisation has two); otherwise the run's.
            plan = next((p for p in run.info.plan if p.index == r.point.index), None)
            planned = None if plan is None else plan.adjustment_c
            point: TestPoint = replace(r.point, index=len(results) + 1, adjustment_c=planned if planned is not None else adj)
            results.append(replace(r, point=point))
    latest = ordered[-1].info
    # The current adjustment is the latest run's, or --adjustment's. Unknown stays unknown (the report then says
    # "change it by" rather than "set it to"), as for a single run.
    adj_latest = latest.adjustment_c if latest.adjustment_c is not None else adjustment_c
    return replace(latest, adjustment_c=adj_latest, plan=[r.point for r in results]), results


#: Why a simulation's gains aren't saved (RunCommand.SimulationNotSaved).
SIMULATION_NOT_SAVED = "A simulation: the gains aren't saved to any oven's profile."


def _gains_decision(info: SessionInfo, oven: OvenProfile, save_gains: bool) -> tuple[bool, str]:
    """Whether analyze saves a characterisation's gains, and why not when it doesn't: a simulation's gains are made
    up, so they're never saved; a real run's only when asked (--save-gains)."""
    simulated = info.driver == SIMULATED
    because = (
        SIMULATION_NOT_SAVED
        if simulated
        else "The gains aren't saved to the oven's profile. To save them, run analyze again with --save-gains"
        + (" and --oven <yours> (docs/adding-an-oven.md)." if oven.is_generic else ".")
    )
    return save_gains and not simulated, because


def save_characterisation(
    info: SessionInfo, results: list[PointResult], folder: str, oven: OvenProfile, save: bool, out: TextIO, not_saved_because: str | None = None
) -> Characterisation:
    """Writes characterisation.md and .json beside the report (RunCommand.SaveCharacterisation). Saving the
    measured gains to the oven's profile (--save-gains) isn't supported by the Python port yet."""
    ch = Characterisation.from_results(info, results)
    md = ch.markdown(info)
    md_path = os.path.join(folder, "characterisation.md")
    json_path = os.path.join(folder, "characterisation.json")
    _write_text(md_path, md)
    _write_text(json_path, dumps(ch))
    print(f"Wrote {md_path} and {os.path.basename(json_path)}.", file=out)
    if not ch.measured_any:
        print("No gain could be measured: no setpoint was finished at both adjustments.", file=out)
    elif not save:
        print(not_saved_because if not_saved_because is not None else SIMULATION_NOT_SAVED, file=out)
    else:
        print(
            "--save-gains isn't supported by the Python port yet: the gains weren't saved to the oven's profile. "
            "Use the C# app (oventracker analyze ... --save-gains) to save them.",
            file=out,
        )
    return ch


def save_characterisation_rich(
    info: SessionInfo,
    results: list[PointResult],
    folder: str,
    oven: OvenProfile,
    save: bool,
    oven_folder: str | None = None,
    not_saved_because: str | None = None,
) -> Characterisation:
    """RunCommand.SaveCharacterisation: writes characterisation.md and .json beside the run, shows them, and saves
    the measured gains to the oven's profile: not for the generic profile (it stands for every oven), and not for
    a simulation. ``save``: save the gains to the oven's profile. ``oven_folder``: where oven profiles are saved
    (the usual folder when None). ``not_saved_because``: when not saving, why, for the message (a simulation's
    reason if not given)."""
    from ..ui import console as ui
    from ..ui.widgets import Rule, plain_print
    from .names import APP_NAME

    c = ui.get()
    ch = Characterisation.from_results(info, results)
    md = ch.markdown(info)
    _write_text(os.path.join(folder, "characterisation.md"), md)
    _write_text(os.path.join(folder, "characterisation.json"), dumps(ch))
    c.print()
    c.print(Rule("[orange1]Characterisation[/]"))
    plain_print(c, md)
    if not ch.measured_any:
        c.print("[yellow]No gain could be measured: no setpoint was finished at both adjustments.[/]")
    elif not save:
        c.print(f"[grey]{ui.escape(not_saved_because if not_saved_because is not None else SIMULATION_NOT_SAVED)}[/]")
    elif oven.is_generic:
        c.print(
            "[yellow]The gains aren't saved: the generic profile stands for every oven. Describe yours (docs/adding-an-oven.md), "
            f'then save them with [bold]{APP_NAME} analyze "{ui.escape(folder)}" --oven <yours> --save-gains[/].[/]'
        )
    else:
        import time

        oven = ovens.find(oven.key, oven_folder) or oven  # as it's saved now: the run's copy may be older
        gains = dict(oven.gains or {})
        for mode, g in ch.measured_gains(DateTimeOffset.from_timestamp_local(time.time())).items():
            gains[mode] = g
        path = ovens.save(replace(oven, gains=gains), oven_folder)
        c.print(f"[green]Saved the measured gains to the {ui.escape(oven.name)}'s profile[/]: {ui.escape(path)}. Later runs use them.")
    return ch


def _rich_available() -> bool:
    try:
        import rich  # noqa: F401
    except ImportError:
        return False
    return True


def _execute_rich(s: AnalyzeSettings) -> int:
    """As the C# app's analyze: the whole report on the console, then what was written."""
    from ..ui import console as ui
    from ..ui import console_report

    c = ui.get()
    error = s.validate()
    if error is not None:
        c.print(f"[red]Error:[/] {ui.escape(error)}")
        return -1
    runs: list[SavedRun] = []
    for p in s.paths:
        run = load(p)
        if run is None:
            c.print(f"[red]No readings.csv in {ui.escape(p)}.[/]")
            return 1
        runs.append(run)
    conversion_error = apply_conversion(runs, s)
    if conversion_error is not None:
        c.print(f"[red]{ui.escape(conversion_error)}[/]")
        return 1

    unit = _latest(runs).info.unit
    f = UnitFormatter(unit)

    def options(info: SessionInfo) -> AnalysisOptions:
        o = info.options
        if s.precision is not None:
            o = replace(o, precision_c=f.delta_from_display(s.precision))
        if s.min_cycles is not None:
            o = replace(o, min_cycles=s.min_cycles)
        return o

    info, results = combine(runs, options, s.adjustment_c(unit))
    chosen = ovens.find(s.oven)
    info = replace(
        info,
        options=options(info),
        tolerance_c=f.delta_from_display(s.tolerance) if s.tolerance is not None else info.tolerance_c,
        oven=chosen if chosen is not None else info.oven,
        adjust=s.build_options(unit, info.adjust, chosen if chosen is not None else info.oven),
        sensor=s.resolve_sensor(info.sensor, unit),
    )
    report = Report(info, results)
    console_report.full(report)
    folder = s.out if s.out is not None else _latest(runs).folder
    os.makedirs(folder, exist_ok=True)
    suffix = "reanalysed" if len(runs) == 1 else "combined"
    output = os.path.join(folder, f"report-{suffix}.md")
    _write_text(output, report.markdown())
    json_path = os.path.join(folder, f"results-{suffix}.json")
    _write_text(json_path, results_json(info, results))
    c.print(f"\nWrote {ui.escape(output)} and {ui.escape(os.path.basename(json_path))}.")

    if s.save_gains or (info.characterise is not None and info.characterise.changed_to_c is not None):
        oven = info.oven if info.oven is not None else ovens.DEFAULT
        # A simulation's gains are never saved, so it needs no oven to save them to (AnalyzeCommand).
        if s.save_gains and oven.is_generic and info.driver != SIMULATED:
            c.print("[red]--save-gains needs the oven: give --oven <key> (docs/adding-an-oven.md).[/]")
            return 1
        save, because = _gains_decision(info, oven, s.save_gains)
        save_characterisation_rich(info, results, folder, oven, save, not_saved_because=because)
    return 0


def _summary(report: Report, out: TextIO) -> None:
    """A short summary for the console: each setpoint's result, and the recommendation."""
    info = report.info
    f = UnitFormatter(info.unit)
    for r in report.results:
        m = r.metrics
        verdict = verdict_text(judge(m, info.tolerance_c))
        mean = f.T(m.mean_c) if m.mean_c is not None else "—"
        off = f.D(m.offset_c) if m.offset_c is not None else "—"
        hw = f"±{f.span(m.half_width_c)}" if m.half_width_c is not None else ""
        print(f"  {mode_name(r.point.mode)} {f.setpoint(r.point.setpoint_c)}: {mean} ({off} {hw}) {verdict}".rstrip(), file=out)
    for a in report.advice():
        print(f"  {report.advice_headline(a)}", file=out)


def execute(s: AnalyzeSettings, out: TextIO | None = None, err: TextIO | None = None) -> int:
    """With Rich (a dependency of the whole app), the C# app's console output; without it (the analysis needs
    only the standard library), a short summary."""
    if out is None and err is None and _rich_available():
        return _execute_rich(s)
    out = out if out is not None else sys.stdout
    err = err if err is not None else sys.stderr
    error = s.validate()
    if error is not None:
        print(f"Error: {error}", file=err)
        return 1

    runs: list[SavedRun] = []
    for p in s.paths:
        run = load(p)
        if run is None:
            print(f"No readings.csv in {p}.", file=err)
            return 1
        runs.append(run)
    conversion_error = apply_conversion(runs, s)
    if conversion_error is not None:
        print(conversion_error, file=err)
        return 1

    unit = _latest(runs).info.unit
    f = UnitFormatter(unit)

    def options(info: SessionInfo) -> AnalysisOptions:
        o = info.options
        if s.precision is not None:
            o = replace(o, precision_c=f.delta_from_display(s.precision))
        if s.min_cycles is not None:
            o = replace(o, min_cycles=s.min_cycles)
        return o

    info, results = combine(runs, options, s.adjustment_c(unit))
    chosen = ovens.find(s.oven)
    info = replace(
        info,
        options=options(info),
        tolerance_c=f.delta_from_display(s.tolerance) if s.tolerance is not None else info.tolerance_c,
        oven=chosen if chosen is not None else info.oven,
        adjust=s.build_options(unit, info.adjust, chosen if chosen is not None else info.oven),
        sensor=s.resolve_sensor(info.sensor, unit),  # e.g. --probe 80bk-a on a run made without it
    )

    report = Report(info, results)
    _summary(report, out)
    latest = _latest(runs).folder
    folder = s.out if s.out is not None else latest
    os.makedirs(folder, exist_ok=True)
    suffix = "reanalysed" if len(runs) == 1 else "combined"
    output = os.path.join(folder, f"report-{suffix}.md")
    _write_text(output, report.markdown())
    # The same shape as a run's results.json, so the two (and the C# app's) can be compared.
    json_path = os.path.join(folder, f"results-{suffix}.json")
    _write_text(json_path, results_json(info, results))
    print(f"\nWrote {output} and {os.path.basename(json_path)}.", file=out)

    if s.save_gains or (info.characterise is not None and info.characterise.changed_to_c is not None):
        oven = info.oven if info.oven is not None else ovens.DEFAULT
        # A simulation's gains are never saved, so it needs no oven to save them to (AnalyzeCommand).
        if s.save_gains and oven.is_generic and info.driver != SIMULATED:
            print("--save-gains needs the oven: give --oven <key> (docs/adding-an-oven.md).", file=err)
            return 1
        save, because = _gains_decision(info, oven, s.save_gains)
        save_characterisation(info, results, folder, oven, save, out, because)
    return 0
