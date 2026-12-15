using System.ComponentModel;
using System.Text.Json;
using OvenTracker.Analysis;
using OvenTracker.Ovens;
using OvenTracker.Session;
using OvenTracker.Ui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace OvenTracker.Commands;

public sealed class AnalyzeSettings : SharedSettings
{
    [CommandArgument(0, "<FOLDERS>")]
    [Description("One or more runs' folders (each with readings.csv and session.json), or readings.csv files. Several runs are analysed together: runs of the same setpoints at different thermostat adjustments measure how far the adjustment moves the oven.")]
    public string[] Paths { get; set; } = [];

    [CommandOption("--precision <DEG>")]
    [Description("Re-run with a different precision target, in the oven's unit.")]
    public double? Precision { get; set; }

    [CommandOption("--tolerance <DEG>")]
    [Description("Judge against a different tolerance, in the oven's unit.")]
    public double? Tolerance { get; set; }

    [CommandOption("--min-cycles <N>")]
    public int? MinCycles { get; set; }

    [CommandOption("-o|--out <DIR>")]
    [Description("Folder for the report and results. Default: the (latest) run's own folder.")]
    public string? Out { get; set; }

    [CommandOption("--conversion-was-on <LIST>")]
    [Description("The oven's convection conversion was on for these convection setpoints (their numbers in the run's plan, e.g. 2,4, or all): measure them against what the oven was aiming at, the setting less the conversion (the oven profile's, or 25 °F).")]
    public string? ConversionWasOn { get; set; }

    [CommandOption("--conversion-was-off <LIST>")]
    [Description("The oven's convection conversion was off for these convection setpoints (numbers, or all), whatever the run recorded.")]
    public string? ConversionWasOff { get; set; }

    [CommandOption("--save-gains")]
    [Description("Save the gains measured by these runs (the same setpoints at different adjustments) to the oven's profile (--oven), so later runs use them.")]
    public bool SaveGains { get; set; }

    public override ValidationResult Validate()
    {
        if (base.Validate() is { Successful: false } adjustment) return adjustment;
        if (Paths.Length == 0) return ValidationResult.Error("Give at least one run's folder.");
        foreach (var p in Paths)
            if (!File.Exists(p) && !Directory.Exists(p)) return ValidationResult.Error($"No such file or folder: {p}");
        foreach (var (name, list) in new[] { ("--conversion-was-on", ConversionWasOn), ("--conversion-was-off", ConversionWasOff) })
        {
            if (list is null) continue;
            if (AnalyzeCommand.ParsePoints(list) is not { } points) return ValidationResult.Error($"{name} must be all, or setpoint numbers or ranges, e.g. 2,4.");
            if (points.Count > 0 && Paths.Length > 1) return ValidationResult.Error($"{name} with several runs can only be all: the setpoint numbers are each run's own.");
        }
        if (ConversionWasOn is not null && ConversionWasOff is not null
            && (AnalyzeCommand.ParsePoints(ConversionWasOn)!.Count == 0 || AnalyzeCommand.ParsePoints(ConversionWasOff)!.Count == 0
                || AnalyzeCommand.ParsePoints(ConversionWasOn)!.Intersect(AnalyzeCommand.ParsePoints(ConversionWasOff)!).Any()))
            return ValidationResult.Error("--conversion-was-on and --conversion-was-off can't both name the same setpoints.");
        return ValidationResult.Success();
    }
}

/// <summary>
/// Re-runs the analysis over saved runs, for example with a different precision or tolerance, or
/// several runs together.
/// </summary>
public sealed class AnalyzeCommand : Command<AnalyzeSettings>
{
    /// <summary>One saved run: its folder, its session and its readings.</summary>
    public sealed record SavedRun(string Folder, string Csv, SessionInfo Info);

    public static SavedRun? Load(string path)
    {
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path))!;
        var csv = Directory.Exists(path) ? Path.Combine(path, "readings.csv") : path;
        if (!File.Exists(csv)) return null;
        var sessionPath = Path.Combine(dir, "session.json");
        var info = File.Exists(sessionPath)
            ? JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(sessionPath), Json.Options)!
            // No session.json: take it as a °F oven with run's defaults for one (2 °F precision, 15 °F tolerance).
            : new SessionInfo(RunCommand.Version, File.GetCreationTime(csv), "unknown meter", "?", TempUnit.Fahrenheit, 15 / 1.8, new AnalysisOptions { PrecisionC = 2 / 1.8 }, []);
        return new SavedRun(dir, csv, info);
    }

    /// <summary>
    /// The runs' results, together. With several runs, each point carries its run's adjustment, and the
    /// latest run's session (and adjustment) stands for the whole.
    /// </summary>
    /// <param name="adjustmentC">
    /// From --adjustment: for a single run, the adjustment it had (over what it recorded); for several, the
    /// adjustment of those that recorded none.
    /// </param>
    public static (SessionInfo Info, IReadOnlyList<PointResult> Results) Combine(IReadOnlyList<SavedRun> runs, Func<SessionInfo, AnalysisOptions> options, double? adjustmentC)
    {
        if (runs.Count == 1)
        {
            var only = runs[0].Info with { AdjustmentC = adjustmentC ?? runs[0].Info.AdjustmentC };
            // Points keep the plan's adjustment (a characterise run has two), in the plan's order, as `run` writes them.
            var replayed = Replay.Analyze(runs[0].Csv, options(only), only.Plan)
                .Select(r => r with { Point = only.Plan.FirstOrDefault(p => p.Index == r.Point.Index) ?? r.Point })
                .OrderBy(r => r.Point.Index).ToList();
            return (only, replayed);
        }

        var ordered = runs.OrderBy(r => r.Info.Started).ToList();
        var results = new List<PointResult>();
        foreach (var run in ordered)
        {
            var adj = run.Info.AdjustmentC ?? adjustmentC ?? 0;
            foreach (var r in Replay.Analyze(run.Csv, options(run.Info), run.Info.Plan).OrderBy(r => r.Point.Index))
            {
                // A point keeps the adjustment its plan gave it (a characterisation has two); otherwise the run's.
                var planned = run.Info.Plan.FirstOrDefault(p => p.Index == r.Point.Index)?.AdjustmentC;
                results.Add(r with { Point = r.Point with { Index = results.Count + 1, AdjustmentC = planned ?? adj } });
            }
        }
        var latest = ordered[^1].Info;
        // The current adjustment is the latest run's, or --adjustment's. Unknown stays unknown (the report then says
        // "change it by" rather than "set it to"), as for a single run.
        return (latest with { AdjustmentC = latest.AdjustmentC ?? adjustmentC, Plan = results.Select(r => r.Point).ToList() }, results);
    }

    /// <summary><c>all</c> (an empty list: every convection setpoint), or setpoint numbers and ranges. Null if neither.</summary>
    public static IReadOnlyList<int>? ParsePoints(string text) =>
        text.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) ? [] : RunCommand.ParseIndexes(text);

    /// <summary>
    /// The plan with the convection conversion set to <paramref name="conversionC"/> for the convection setpoints in
    /// <paramref name="points"/> (all of them when empty). The error names any that aren't the plan's convection setpoints.
    /// </summary>
    public static (IReadOnlyList<TestPoint> Plan, string? Error) WithConversion(IReadOnlyList<TestPoint> plan, IReadOnlyList<int> points, double conversionC)
    {
        if (plan.Count == 0) return (plan, "the run has no session.json, so its setpoints aren't known");
        var notConvection = points.Where(i => plan.All(p => p.Index != i || p.Mode != OvenMode.Convection)).ToList();
        if (notConvection.Count > 0)
            return (plan, $"the run has no convection setpoint {string.Join(", ", notConvection)} (its convection setpoints are " +
                          $"{string.Join(", ", plan.Where(p => p.Mode == OvenMode.Convection).Select(p => p.Index))})");
        return ([.. plan.Select(p => p.Mode == OvenMode.Convection && (points.Count == 0 || points.Contains(p.Index)) ? p with { ConversionC = conversionC } : p)], null);
    }

    public override int Execute(CommandContext context, AnalyzeSettings s, CancellationToken cancellationToken)
    {
        var runs = new List<SavedRun>();
        foreach (var p in s.Paths)
        {
            if (Load(p) is not { } run)
            {
                AnsiConsole.MarkupLine($"[red]No readings.csv in {Markup.Escape(p)}.[/]");
                return 1;
            }
            runs.Add(run);
        }

        // A convection conversion the run didn't record (or recorded wrongly), as given.
        foreach (var (list, on) in new[] { (s.ConversionWasOn, true), (s.ConversionWasOff, false) })
        {
            if (list is null) continue;
            var points = ParsePoints(list)!;
            for (var i = 0; i < runs.Count; i++)
            {
                var amountC = on ? Report.ConversionFor(OvenProfiles.Find(s.Oven) ?? runs[i].Info.Oven) ?? Report.TypicalConversionC : 0;
                var (plan, error) = WithConversion(runs[i].Info.Plan, points, amountC);
                if (error is not null)
                {
                    AnsiConsole.MarkupLine($"[red]{(on ? "--conversion-was-on" : "--conversion-was-off")}: {Markup.Escape(error)}.[/]");
                    return 1;
                }
                runs[i] = runs[i] with { Info = runs[i].Info with { Plan = plan } };
            }
        }

        var unit = runs.OrderBy(r => r.Info.Started).Last().Info.Unit;
        var f = new UnitFormatter(unit);
        AnalysisOptions Options(SessionInfo info)
        {
            var o = info.Options;
            if (s.Precision is { } p) o = o with { PrecisionC = f.DeltaFromDisplay(p) };
            if (s.MinCycles is { } mc) o = o with { MinCycles = mc };
            return o;
        }

        var (info, results) = Combine(runs, Options, s.AdjustmentC(unit));
        info = info with
        {
            Options = Options(info),
            ToleranceC = s.Tolerance is { } t ? f.DeltaFromDisplay(t) : info.ToleranceC,
            Oven = OvenProfiles.Find(s.Oven) ?? info.Oven,
            Adjust = s.BuildOptions(unit, info.Adjust, OvenProfiles.Find(s.Oven) ?? info.Oven),
            Sensor = s.ResolveSensor(info.Sensor, unit), // e.g. --probe 80bk-a on a run made without it
        };

        var report = new Report(info, results);
        ConsoleReport.Full(report);
        var latest = runs.OrderBy(r => r.Info.Started).Last().Folder;
        var folder = s.Out ?? latest;
        Directory.CreateDirectory(folder);
        var suffix = runs.Count == 1 ? "reanalysed" : "combined";
        var output = Path.Combine(folder, $"report-{suffix}.md");
        File.WriteAllText(output, report.Markdown());
        // The same shape as a run's results.json, so the two (and the Python port's) can be compared.
        var json = Path.Combine(folder, $"results-{suffix}.json");
        File.WriteAllText(json, RunRecorder.ResultsJson(info, results));
        AnsiConsole.MarkupLine($"\nWrote {Markup.Escape(output)} and {Markup.Escape(Path.GetFileName(json))}.");

        if (s.SaveGains || info.Characterise is { ChangedToC: not null })
        {
            var oven = info.Oven ?? OvenProfiles.Default;
            // A simulation's gains are made up, so they're never saved; a real run's only when asked.
            var simulated = info.Driver == Meter.SimulatedDriver.DriverName;
            if (s.SaveGains && oven.IsGeneric && !simulated)
            {
                AnsiConsole.MarkupLine("[red]--save-gains needs the oven: give --oven <key> (docs/adding-an-oven.md).[/]");
                return 1;
            }
            RunCommand.SaveCharacterisation(info, results, folder, oven, save: s.SaveGains && !simulated,
                notSavedBecause: simulated ? RunCommand.SimulationNotSaved
                    : "The gains aren't saved to the oven's profile. To save them, run analyze again with --save-gains" + (oven.IsGeneric ? " and --oven <yours> (docs/adding-an-oven.md)." : "."));
        }
        return 0;
    }
}
