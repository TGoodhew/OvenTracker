using System.Globalization;
using System.Text.RegularExpressions;
using OvenTracker.Analysis;
using OvenTracker.Ovens;
using OvenTracker.Session;
using Spectre.Console;

namespace OvenTracker.Ui;

/// <summary>What <c>run</c> shows before it starts: the plan, what to do first, and what to do while it runs, in a few words each.</summary>
/// <param name="Plan">Each setpoint and, when resuming, whether it's done, to do or to be measured again (markup).</param>
/// <param name="CarryingOn">When resuming, the folder and how much is done; otherwise null.</param>
/// <param name="Alternates">The modes alternate at each setpoint.</param>
/// <param name="Adjustment">The oven's thermostat adjustment now, e.g. "−18 °F"; null when not known.</param>
/// <param name="Priority">The mode the best adjustment puts first, if any.</param>
/// <param name="HottestC">The highest setpoint still to measure.</param>
/// <param name="Conversion">What to say about the oven's convection conversion (<see cref="ConversionNote"/>); null for nothing.</param>
public sealed record StartScreen(
    UnitFormatter Format,
    IReadOnlyList<(TestPoint Point, string? Status)> Plan,
    string? CarryingOn,
    bool Alternates,
    string? Adjustment,
    OvenMode? Priority,
    AnalysisOptions Options,
    double? HottestC,
    (string Text, StepList? Steps)? Conversion)
{
    public void Write()
    {
        var f = Format;
        Section("This run");
        if (CarryingOn is not null) AnsiConsole.MarkupLine($"[bold]Carrying on[/] {Markup.Escape(CarryingOn)}");
        var resuming = Plan.Any(r => r.Status is not null);
        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey35).AddColumn("#").AddColumn("Mode").AddColumn("Setting");
        if (resuming) table.AddColumn("");
        foreach (var (p, status) in Plan)
        {
            var row = new List<string> { $"[grey]{p.Index.ToString(CultureInfo.InvariantCulture)}[/]", Theme.Mode(p.Mode), $"[bold]{Markup.Escape(f.Setpoint(p.SetpointC))}[/]" };
            if (resuming) row.Add(status ?? "");
            table.AddRow(row.ToArray());
        }
        AnsiConsole.Write(table);
        var about = new List<(string, string)>();
        if (Alternates) about.Add(("Order", $"{Theme.Mode(OvenMode.Bake)} and {Theme.Mode(OvenMode.Convection, "convection")} in turn, so they're compared like for like."));
        about.Add(("Adjustment", (Adjustment is null ? "Not known" : $"[bold]{Markup.Escape(Adjustment)}[/] now") +
                                 (Priority is { } first ? $". The best will put {Theme.Mode(first, Temp.ModeName(first).ToLowerInvariant())} first [grey]([cyan]--priority[/] changes it)[/]." : ".")));
        about.Add(("Measuring", $"At least [bold]{Options.MinCycles}[/] thermostat cycles, until the mean is known to [bold]±{Markup.Escape(f.Span(Options.PrecisionC))}[/]."));
        about.Add(("Time", "About an hour for the first from cold, then 20–45 min each."));
        Labelled(about);

        Section("Before you start");
        var before = new List<(string, string)>
        {
            ("Probe", "[bold]Centre of the middle shelf[/], tip hanging clear of racks and walls."),
            ("Lead", "Clip to a rack, then out under the door seal. Meter stays outside."),
        };
        if (HottestC is { } hottest) before.Add(("Insulation", $"The probe's must be rated for [bold]{Markup.Escape(f.Setpoint(hottest))}[/], the highest setpoint."));
        if (Conversion is { } c) before.Add(("Conversion", Regex.Replace(Markup.Escape(c.Text), "--conversion (on|off)", "[cyan]$0[/]")));
        Labelled(before);
        if (Conversion?.Steps is { } steps)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(steps.Render());
        }

        Section("While it runs");
        AnsiConsole.Write(ConsoleReport.PairGrid(
        [
            ("[grey]Door[/]", "Keep it shut while a setpoint is being measured."),
            (Theme.Key("R R"), "If the door gets opened: restarts the setpoint."),
            (Theme.Key("P"), "When the oven says it's preheated: the report shows how true that was."),
        ]));
        AnsiConsole.WriteLine();
    }

    /// <summary>
    /// What to say about the oven's convection conversion before measuring convection, when it isn't asked about: what
    /// <c>--conversion</c> said (<paramref name="given"/>), or else to turn it off, with the steps if the profile has them.
    /// </summary>
    public static (string Text, StepList? Steps) ConversionNote(OvenProfile oven, bool? given, UnitFormatter f)
    {
        var amount = f.Span(oven.ConvectionConversionC ?? Report.TypicalConversionC, 0);
        if (given == true) return ($"On (--conversion on), so convection is measured against {amount} below each setting.", null);
        if (given == false) return ("Off (--conversion off), so convection is measured against the setting itself.", null);
        return oven.ConvectionConversionC is null
            ? ($"If your oven lowers convection settings by itself (often by {amount}), turn that off, or give --conversion on.", null)
            : ($"The {oven.Name} lowers convection settings by about {amount} by itself. Turn that off, or give --conversion on.",
               StepList.For(oven, oven.HowToTurnOffConversion, "To turn the conversion off"));
    }

    /// <summary>The oven is warm, and the first setpoint is meant to start from cold: what can be done, and what it costs.</summary>
    public static void Warm(UnitFormatter f, double ovenC, double coldC, double? ambientC, double assumedC)
    {
        var choices = ConsoleReport.PairGrid(
        [
            ("[bold]Let it cool[/]", $"Press {Theme.Key("W")} on the next screen. The app predicts how long it takes."),
            ("[bold]Start now[/]", "Changes the first setpoint's warm-up figures, not its mean."),
        ]);
        var room = ambientC is { } a
            ? $"[grey]Room temperature: {Markup.Escape(f.T(a, 0))}.[/]"
            : $"[grey]Room temperature is taken as {Markup.Escape(f.T(assumedC, 0))}. If it isn't, give it with [cyan]--ambient[/].[/]";
        AnsiConsole.Write(new Panel(new Rows(
                new Markup($"The oven is at [bold yellow]{Markup.Escape(f.T(ovenC, 0))}[/]. A cold start is below [bold]{Markup.Escape(f.T(coldC, 0))}[/]."),
                new Text(""), choices, new Text(""), new Markup(room)))
            .Header("[yellow]Warm oven[/]").Border(BoxBorder.Rounded).BorderColor(Color.Yellow));
    }

    static void Section(string title)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule($"[orange1]{title}[/]").LeftJustified().RuleStyle("grey35"));
    }

    static void Labelled(IEnumerable<(string Label, string Text)> lines) =>
        AnsiConsole.Write(ConsoleReport.PairGrid(lines.Select(l => ($"[grey]{l.Label}[/]", l.Text))));
}
