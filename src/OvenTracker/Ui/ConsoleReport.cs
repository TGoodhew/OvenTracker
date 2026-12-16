using OvenTracker.Analysis;
using OvenTracker.Session;
using Spectre.Console;

namespace OvenTracker.Ui;

public static class ConsoleReport
{
    static string VerdictColor(Verdict v) => v switch
    {
        Verdict.Accurate => "green",
        Verdict.Borderline => "yellow",
        Verdict.OutOfTolerance => "red",
        _ => "grey",
    };

    public static void PointSummary(Report report, PointResult r)
    {
        var f = report.Format;
        var m = r.Metrics;
        var v = SessionSummary.Judge(m, report.Info.ToleranceC);
        var grid = new Grid().AddColumn().AddColumn();
        grid.AddRow("[grey]Result[/]", m.MeanC is { } mean
            ? $"[bold]{f.T(mean)}[/] ±{f.Span(m.HalfWidthC ?? 0)}  {Dashboard.OffsetMarkup(m.OffsetC!.Value, report.Info.ToleranceC, f)}  [{VerdictColor(v)}]{Report.VerdictText(v)}[/]"
            : "[grey]not enough steady data for a result[/]");
        if (m.SwingC is { } sw) grid.AddRow("[grey]Swing[/]", $"{f.Span(sw)} peak to peak" + (m.CycleMinutes is { } cm ? $", {cm:F1} min cycle" : ""));
        grid.AddRow("[grey]Time[/]", $"{Report.Minutes(m.TotalMinutes)} ({Markup.Escape(report.ReasonText(m))})");
        if (m.Reason == CompletionReason.TimedOut && !m.MetPrecision)
            grid.AddRow("", "[yellow]The mean did not settle within the time limit; treat this one with care.[/]");
        AnsiConsole.Write(new Panel(grid)
            .Header(Theme.Mode(r.Point.Mode, $"{Temp.ModeName(r.Point.Mode)} {f.Setpoint(r.Point.SetpointC)}{Report.AimsAt(r.Point, f)}"))
            .Border(BoxBorder.Rounded).BorderColor(v switch { Verdict.Accurate => Color.Green, Verdict.Borderline => Color.Yellow, Verdict.OutOfTolerance => Color.Red, _ => Color.Grey }));
    }

    /// <summary>
    /// The whole report, for reading at the end of a run: the tables first, then what they mean, then what to set, so
    /// the answer is what's left on the screen. report.md has the same with the explanations in full.
    /// </summary>
    public static void Full(Report report)
    {
        AnsiConsole.Write(new Rule("[orange1]Results[/]").LeftJustified().RuleStyle("grey35"));
        // The full row is too wide for most windows, so the console shows it as two tables, each mode's setpoints together.
        // How many cycles each used, and how the modes' swings and times compare, are in report.md.
        int[] accuracy = [0, 1, 2, 3, 4, 5], behaviour = [0, 1, 6, 7, 8, 9, 10, 11];
        var rows = report.PointRows().OrderBy(r => r.R.Point.Mode).ToList();
        Heading("How accurate it is");
        ByMode(accuracy.Select(i => Report.PointColumns[i]), rows.Select(r =>
        {
            var row = accuracy.Select(i => Markup.Escape(r.Cells[i])).ToArray();
            row[3] = $"[{VerdictColor(r.V)}]{row[3]}[/]";
            row[5] = $"[{VerdictColor(r.V)}]{row[5]}[/]";
            return row;
        }), noWrap: true);
        Heading("How it behaved");
        ByMode(behaviour.Select(i => Report.PointColumns[i]), rows.Select(r => behaviour.Select(i => Markup.Escape(r.Cells[i])).ToArray()), noWrap: true);

        var comparison = report.ComparisonRows().ToList();
        if (comparison.Count > 0)
        {
            Heading("Bake against convection");
            const int shown = 5; // the rest is in the table above
            var t = NewTable(Report.ComparisonColumns.Take(shown));
            foreach (var r in comparison) t.AddRow(r.Take(shown).Select((c, i) => i switch
            {
                1 => $"[{Theme.ColorOf(OvenMode.Bake)}]{Markup.Escape(c)}[/]",
                2 => $"[{Theme.ColorOf(OvenMode.Convection)}]{Markup.Escape(c)}[/]",
                3 => $"[bold]{Markup.Escape(c)}[/]",
                _ => Markup.Escape(c),
            }).ToArray());
            AnsiConsole.Write(t);
        }

        var modes = report.ModeFindings().ToList();
        if (modes.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(new Rule("[orange1]What it means[/]").LeftJustified().RuleStyle("grey35"));
            foreach (var m in modes)
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"{Theme.Mode(m.Mode)} [{(m.Within ? "green" : "red")}]{Markup.Escape(m.Average)}[/]");
                Bullets(new[] { m.Shape, m.Swing }.OfType<string>());
            }
        }
        if (report.ConversionFinding() is { } conversion)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(new Panel(new Markup(Markup.Escape(conversion))).Header("[yellow]Convection conversion[/]").Border(BoxBorder.Rounded).BorderColor(Color.Yellow));
        }

        var advice = report.Advice();
        if (advice.Count == 0) return;
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule("[orange1]Best adjustment[/]").LeftJustified().RuleStyle("grey35"));
        foreach (var a in advice) Adjustment(report, a);
        if (advice.Any(report.ChangesAnything) && report.HowToAdjust() is { } steps)
        {
            Heading($"To set it on the {report.Info.Oven!.Name}");
            Pairs(steps.Select((step, i) => ($"[orange1]{i + 1}.[/]", step)));
        }
    }

    /// <summary>One recommendation: what to set, in a panel; what to know about it; and what it does at each setpoint.</summary>
    static void Adjustment(Report report, AdjustmentAdvice a)
    {
        var residuals = report.ResidualRows(a).ToList();
        var good = residuals.All(r => r[^1] != "No" || (a.First is { } first && r[0] != Temp.ModeName(first)));
        var what = new Grid().AddColumn().AddColumn();
        foreach (var (label, value) in report.AdviceSummary(a))
            what.AddRow($"[grey]{Markup.Escape(label)}[/]", label == Report.SetItTo || label == Report.ChangeItBy ? $"[bold][green]{Markup.Escape(value)}[/][/]" : Markup.Escape(value));
        Heading(Report.Scope(a));
        AnsiConsole.Write(new Panel(what).Border(BoxBorder.Rounded).BorderColor(good ? Color.Green : Color.Yellow));
        AnsiConsole.WriteLine();
        Bullets(report.AdviceDetails(a, steps: false));

        // The setting that makes up for what's left goes on the same row, where any setpoint needs one.
        Heading(report.ChangesAnything(a) ? "After adjusting" : "As it is");
        var dial = report.DialRows(a).ToDictionary(r => (r[0], r[1]), r => r[2]);
        var columns = dial.Count > 0 ? [.. Report.ResidualColumns, Report.DialColumns[2]] : Report.ResidualColumns;
        ByMode(columns, residuals.Select(r =>
        {
            var color = r[^1] switch { "Yes" => "green", "No" => "red", _ => "yellow" };
            var row = r.Select(Markup.Escape).ToList();
            row[3] = $"[{color}]{row[3]}[/]";
            row[^1] = $"[{color}]{row[^1]}[/]";
            if (dial.Count > 0) row.Add(dial.TryGetValue((r[0], r[1]), out var set) ? $"[bold]{Markup.Escape(set)}[/]" : $"[grey]{row[1]}[/]");
            return row.ToArray();
        }));
    }

    /// <summary>The gains this run and the earlier ones measure, beside the saved ones, before asking whether to update them.</summary>
    public static void Gains(Report report, GainReview review, Ovens.OvenProfile oven)
    {
        var f = report.Format;
        static string Two(double g) => g.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        AnsiConsole.Write(new Rule("[orange1]How far the adjustment moves your oven[/]").LeftJustified().RuleStyle("grey35"));
        AnsiConsole.WriteLine();
        var runs = review.Runs.Count == 1 ? "the earlier run" : $"the {review.Runs.Count} earlier runs";
        AnsiConsole.MarkupLine($"The gain is how many degrees the oven moves for each degree of adjustment. This run and {runs} at other settings measure it:");
        foreach (var r in review.Runs)
            AnsiConsole.MarkupLine($"  [grey]{r.Started.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}, adjustment {Markup.Escape(string.Join(" and ", r.Points.Select(p => report.Adjustment(p.AdjustmentC)).Distinct()))}[/]");
        AnsiConsole.WriteLine();
        var t = NewTable(["Mode", "Saved", "Measured", "±95 %", "At each setpoint"]);
        foreach (var m in review.Modes)
            t.AddRow(Theme.Mode(m.Mode), m.Saved is { } s ? Two(s) : "none", $"[bold][{(m.Suspect ? "yellow" : "green")}]{Two(m.Gain)}[/][/]", Two(m.HalfWidth),
                Markup.Escape(string.Join(", ", m.Setpoints.Select(p => $"{f.Setpoint(p.SetpointC)}: {Two(p.Gain)}"))));
        AnsiConsole.Write(t);
        foreach (var m in review.Modes.Where(m => m.Suspect))
            AnsiConsole.MarkupLine("[yellow]" + Markup.Escape(m.Odd.Count > 0
                ? $"{Temp.ModeName(m.Mode)}'s setpoints disagree about the gain, so one of the measurements may be bad. It's safer not to save it."
                : $"{Temp.ModeName(m.Mode)}'s gain should be near 1, so one of the measurements may be bad. It's safer not to save it.") + "[/]");
        AnsiConsole.WriteLine();
    }

    /// <summary>A table's heading, with a blank line above it.</summary>
    static void Heading(string text)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(text)}[/]");
    }

    static Table NewTable(IEnumerable<string> columns, bool noWrap = false)
    {
        var t = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey35);
        foreach (var c in columns) t.AddColumn(noWrap ? new TableColumn(c).NoWrap() : new TableColumn(c));
        return t;
    }

    /// <summary>A table whose rows start with the mode: it's named once, and a blank row parts it from the next.</summary>
    static void ByMode(IEnumerable<string> columns, IEnumerable<string[]> rows, bool noWrap = false)
    {
        var t = NewTable(columns, noWrap);
        string? mode = null;
        foreach (var r in rows)
        {
            if (mode is not null && r[0] != mode) t.AddRow(r.Select(_ => "").ToArray());
            t.AddRow([r[0] == mode ? "" : Theme.ModeCell(r[0]), .. r[1..]]);
            mode = r[0];
        }
        AnsiConsole.Write(t);
    }

    static void Bullets(IEnumerable<string> lines) => Pairs(lines.Select(l => ("[grey]•[/]", l)));

    /// <summary>Lines with a mark in front, wrapped text lining up under the text rather than the mark.</summary>
    static void Pairs(IEnumerable<(string Mark, string Text)> lines) => AnsiConsole.Write(PairGrid(lines.Select(l => (l.Mark, Markup.Escape(l.Text)))));

    /// <summary>Two columns of markup: a label or mark, and its text, which wraps under itself.</summary>
    internal static Grid PairGrid(IEnumerable<(string Mark, string Text)> lines)
    {
        var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
        foreach (var (mark, text) in lines) grid.AddRow(mark, text);
        return grid;
    }
}
