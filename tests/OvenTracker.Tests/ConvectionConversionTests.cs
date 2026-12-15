using System.Text.Json;
using OvenTracker.Analysis;
using OvenTracker.Commands;
using OvenTracker.Meter;
using OvenTracker.Ovens;
using OvenTracker.Session;
using Spectre.Console.Testing;

namespace OvenTracker.Tests;

/// <summary>
/// The oven's own convection conversion (#72): recorded for each convection setpoint, allowed for in the analysis, and
/// flagged in the report when no one confirmed it off.
/// </summary>
public class ConvectionConversionTests
{
    static readonly double Conversion25F = 25 / 1.8;
    static readonly double F350 = (350 - 32) / 1.8;
    static readonly double F400 = (400 - 32) / 1.8;

    [Fact]
    public void AConvectionPointWithTheConversionOnAimsBelowItsSetting()
    {
        var on = new TestPoint(2, OvenMode.Convection, F350, ConversionC: Conversion25F);
        Assert.True(on.ConversionOn);
        Assert.Equal(F350 - Conversion25F, on.TargetC, 9);

        var off = on with { ConversionC = 0 };
        Assert.False(off.ConversionOn);
        Assert.Equal(F350, off.TargetC);

        var unknown = on with { ConversionC = null };
        Assert.False(unknown.ConversionOn);
        Assert.Equal(F350, unknown.TargetC);
    }

    [Fact]
    public void TheConversionIsSavedWithThePlanButTheTargetIsNot()
    {
        var json = JsonSerializer.Serialize(new TestPoint(2, OvenMode.Convection, F350, ConversionC: Conversion25F), Json.Options);
        Assert.Contains("\"conversionC\"", json);
        Assert.DoesNotContain("targetC", json);
        Assert.DoesNotContain("conversionOn", json, StringComparison.OrdinalIgnoreCase);
        var back = JsonSerializer.Deserialize<TestPoint>(json, Json.Options)!;
        Assert.Equal(Conversion25F, back.ConversionC!.Value, 12);

        // A point without one, as every run made before #72 has, leaves it out.
        Assert.DoesNotContain("conversion", JsonSerializer.Serialize(new TestPoint(1, OvenMode.Bake, F350), Json.Options), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("on", true)]
    [InlineData("ON", true)]
    [InlineData("yes", true)]
    [InlineData("off", false)]
    [InlineData(" Off ", false)]
    [InlineData("no", false)]
    public void TheConversionOptionIsReadAsOnOrOff(string text, bool expected) => Assert.Equal(expected, RunCommand.ParseOnOff(text));

    [Theory]
    [InlineData("")]
    [InlineData("maybe")]
    [InlineData("25")]
    public void AnythingElseIsntAConversionSetting(string text) => Assert.Null(RunCommand.ParseOnOff(text));

    [Fact]
    public void TheAmountIsTheOvensOwnOrTheUsualOne()
    {
        Assert.Equal(25 / 1.8, Report.ConversionFor(OvenProfiles.Find("ge-phs925"))!.Value, 9);
        Assert.Equal(Report.TypicalConversionC, Report.ConversionFor(OvenProfiles.Default));
        Assert.Equal(Report.TypicalConversionC, Report.ConversionFor(null));
        // An oven described without one: it has none.
        Assert.Null(Report.ConversionFor(OvenProfiles.Default with { Key = "my-oven", Name = "My oven", ConvectionConversionC = null }));
    }

    static string TempDir() => Path.Combine(Path.GetTempPath(), "OvenTrackerConversion-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Records bake 350 °F and then convection 350 °F on a simulated oven whose convection conversion is on, as the app
    /// does: the simulated oven aims 25 °F low in convection. Returns the run's folder, with a plan that records no
    /// conversion (as a run made before the app asked).
    /// </summary>
    static string RecordWithConversionOn()
    {
        var dir = TempDir();
        var plan = RunCommand.BuildPlan([OvenMode.Bake, OvenMode.Convection], [F350], false);
        var info = new SessionInfo("test", DateTimeOffset.Now, "sim", "simulator", TempUnit.Fahrenheit, 15 / 1.8, new AnalysisOptions { PrecisionC = 2 / 1.8 },
            plan, AmbientC: 22, Oven: OvenProfiles.Find("ge-phs925"));
        var meter = new SimulatedMeter(new SimulatedOven(7), 1);
        using var rec = new RunRecorder(dir, info);
        foreach (var point in plan)
        {
            var aimC = point.Mode == OvenMode.Convection ? point.SetpointC - Conversion25F : point.SetpointC;
            meter.Oven.Set(point.Mode, aimC);
            var a = new SetpointAnalyzer(aimC, info.Options);
            DateTimeOffset? start = null;
            MeterReading r = null!;
            while (a.Phase != PointPhase.Complete)
            {
                r = meter.Read();
                start ??= r.Time;
                var el = (r.Time - start.Value).TotalSeconds;
                if (el == 0) rec.Event(r.Time, point, 0, "start");
                rec.Reading(r, point, el);
                a.Add(el, r.Celsius!.Value);
            }
            rec.Event(r.Time, point, a.Now, $"end:{a.Reason}");
        }
        return dir;
    }

    [Fact]
    public void AReplayMeasuresAConvectionPointAgainstWhatTheOvenAimedAt()
    {
        var dir = RecordWithConversionOn();
        try
        {
            var run = AnalyzeCommand.Load(dir)!;
            var asRecorded = Replay.Analyze(run.Csv, run.Info.Options, run.Info.Plan);
            var (plan, error) = AnalyzeCommand.WithConversion(run.Info.Plan, [2], Conversion25F);
            Assert.Null(error);
            var allowedFor = Replay.Analyze(run.Csv, run.Info.Options, plan);

            var before = asRecorded.Single(r => r.Point.Index == 2);
            var after = allowedFor.Single(r => r.Point.Index == 2);
            // The same readings, the same mean; the offset is against 325 °F, not 350 °F.
            Assert.Equal(before.Metrics.MeanC!.Value, after.Metrics.MeanC!.Value, 6);
            Assert.Equal(before.Metrics.OffsetC!.Value + Conversion25F, after.Metrics.OffsetC!.Value, 6);
            Assert.Equal(F350 - Conversion25F, after.Metrics.SetpointC, 9);
            Assert.Equal(Conversion25F, after.Point.ConversionC!.Value, 9);
            // Bake isn't touched.
            Assert.Equal(asRecorded.Single(r => r.Point.Index == 1).Metrics.OffsetC, allowedFor.Single(r => r.Point.Index == 1).Metrics.OffsetC);
            Assert.Null(allowedFor.Single(r => r.Point.Index == 1).Point.ConversionC);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheReportFlagsAColdConvectionThatNoOneConfirmedWasntTheConversion()
    {
        var dir = RecordWithConversionOn();
        try
        {
            var run = AnalyzeCommand.Load(dir)!;
            var results = Replay.Analyze(run.Csv, run.Info.Options, run.Info.Plan);
            var report = new Report(run.Info, results);
            var finding = report.ConversionFinding();
            Assert.NotNull(finding);
            Assert.Contains("no one confirmed the GE Profile PHS925ST1SS's convection conversion was off", finding);
            Assert.Contains("--conversion-was-on", finding);
            Assert.Contains(finding, report.Findings());
            Assert.Contains(finding, report.Markdown());

            // Confirmed off: then the cold convection is the oven's, and there's nothing to say.
            var off = run.Info.Plan.Select(p => p.Mode == OvenMode.Convection ? p with { ConversionC = 0 } : p).ToList();
            var confirmed = new Report(run.Info with { Plan = off }, Replay.Analyze(run.Csv, run.Info.Options, off));
            Assert.Null(confirmed.ConversionFinding());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheReportSaysWhichSetpointsWereMeasuredWithTheConversionOn()
    {
        var dir = RecordWithConversionOn();
        try
        {
            var run = AnalyzeCommand.Load(dir)!;
            var (plan, _) = AnalyzeCommand.WithConversion(run.Info.Plan, [], Conversion25F);
            var info = run.Info with { Plan = plan };
            var report = new Report(info, Replay.Analyze(run.Csv, info.Options, plan)
                .Select(r => r with { Point = plan.First(p => p.Index == r.Point.Index) }).ToList());
            Assert.Equal("Convection 350 °F (aiming at 325 °F) was measured with the GE Profile PHS925ST1SS's convection conversion on, so its offset is " +
                         "against what the oven was aiming at, not the setting. For a characterisation, turn the conversion off and measure it again.",
                report.ConversionFinding());
            var row = report.PointRows().Single(r => r.R.Point.Index == 2).Cells[1];
            Assert.Equal("350 °F (conversion on: aims at 325 °F)", row);
            Assert.Equal("350 °F", report.PointRows().Single(r => r.R.Point.Index == 1).Cells[1]);
            // The advice works from what the oven aimed at.
            Assert.Equal(F350 - Conversion25F, report.AdjustPoints().Single(p => p.Mode == OvenMode.Convection).SetpointC, 9);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ANamedSetpointMustBeAConvectionOne()
    {
        var plan = RunCommand.BuildPlan([OvenMode.Bake, OvenMode.Convection], [F350, F400], false);
        var (_, bake) = AnalyzeCommand.WithConversion(plan, [1, 2], Conversion25F);
        Assert.Equal("the run has no convection setpoint 1 (its convection setpoints are 2, 4)", bake);
        var (_, missing) = AnalyzeCommand.WithConversion(plan, [9], Conversion25F);
        Assert.Contains("no convection setpoint 9", missing);

        var (all, none) = AnalyzeCommand.WithConversion(plan, [], Conversion25F);
        Assert.Null(none);
        Assert.Equal([null, Conversion25F, null, Conversion25F], all.Select(p => p.ConversionC));
        var (some, _) = AnalyzeCommand.WithConversion(plan, [4], 0);
        Assert.Equal([null, null, null, 0.0], some.Select(p => p.ConversionC));

        Assert.NotNull(AnalyzeCommand.WithConversion([], [], Conversion25F).Error);
    }

    [Theory]
    [InlineData("all", new int[0])]
    [InlineData("ALL", new int[0])]
    [InlineData("2,4", new[] { 2, 4 })]
    [InlineData("2-4", new[] { 2, 3, 4 })]
    public void SetpointsForTheConversionAreAllOrNumbers(string text, int[] expected) => Assert.Equal(expected, AnalyzeCommand.ParsePoints(text));

    [Fact]
    public void AConvectionPromptRemindsToCheckTheConversion()
    {
        var f = new UnitFormatter(TempUnit.Fahrenheit);
        var ge = OvenProfiles.Find("ge-phs925")!;
        var point = new TestPoint(2, OvenMode.Convection, F400);
        Assert.Equal("Check the GE Profile PHS925ST1SS's convection conversion is off. To turn it off: 1. Touch BAKE and BROIL HI/LO at the same time " +
                     "until the display shows SF. 2. Touch CONVECTION COOK until the display shows CON OFF. 3. Touch START.",
            RunCommand.ConversionReminder(ge, 0, point, f));
        Assert.Equal("Check the GE Profile PHS925ST1SS's convection conversion is off. To turn it off: 1. Touch BAKE and BROIL HI/LO at the same time " +
                     "until the display shows SF. 2. Touch CONVECTION COOK until the display shows CON OFF. 3. Touch START.",
            RunCommand.ConversionReminder(ge, null, point, f));
        Assert.Equal("Convection conversion on: the oven aims at 375 °F, and the app allows for it.", RunCommand.ConversionReminder(ge, Conversion25F, point, f));
        Assert.Equal("Check the oven's convection conversion is off.", RunCommand.ConversionReminder(OvenProfiles.Default, 0, point, f));
        Assert.Null(RunCommand.ConversionReminder(OvenProfiles.Default with { Key = "my-oven", Name = "My oven", ConvectionConversionC = null }, 0, point, f));
    }

    [Fact]
    public void TheResetWaitCoolsToWhatTheOvenAimedAtBefore()
    {
        var plan = new List<TestPoint>
        {
            new(1, OvenMode.Convection, F400, ConversionC: Conversion25F),
            new(2, OvenMode.Bake, F350),
        };
        Assert.Equal(F400 - Conversion25F + ResetWaiter.Margin, ResetWaiter.TargetFor(plan, plan[1], 22), 9);
    }
}

/// <summary>The question before a run with convection, answered on a test console.</summary>
[Collection(nameof(ConsoleCollection))]
public class ConvectionConversionQuestionTests
{
    static readonly double Conversion25F = 25 / 1.8;

    static (double? Answer, string Output) Ask(Ovens.OvenProfile oven, params ConsoleKey[] keys)
    {
        var console = new Spectre.Console.Testing.TestConsole().Interactive();
        console.Profile.Width = 200;
        foreach (var key in keys) console.Input.PushKey(key);
        var before = Spectre.Console.AnsiConsole.Console;
        Spectre.Console.AnsiConsole.Console = console;
        try
        {
            var answer = RunCommand.AskConversionAsync(oven, Conversion25F, new UnitFormatter(TempUnit.Fahrenheit), CancellationToken.None).GetAwaiter().GetResult();
            return (answer, console.Output);
        }
        finally { Spectre.Console.AnsiConsole.Console = before; }
    }

    static readonly Ovens.OvenProfile Ge = Ovens.OvenProfiles.Find("ge-phs925")!;

    [Fact]
    public void OffIsTheFirstAnswer()
    {
        var (answer, output) = Ask(Ge, ConsoleKey.Enter);
        Assert.Equal(0, answer);
        Assert.Contains("The GE Profile PHS925ST1SS lowers convection settings by about 25 °F by itself", output);
        Assert.Contains("Touch CONVECTION COOK until the display shows CON OFF.", output);
        Assert.Contains("Convection conversion: off.", output);
    }

    [Fact]
    public void OnIsAllowedFor()
    {
        var (answer, output) = Ask(Ge, ConsoleKey.DownArrow, ConsoleKey.Enter);
        Assert.Equal(Conversion25F, answer!.Value, 9);
        Assert.Contains("Convection conversion: on.", output);
    }

    [Fact]
    public void NotSureShowsTheStepsAndAsksAgain()
    {
        var (answer, output) = Ask(Ge, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Enter, ConsoleKey.Enter);
        Assert.Equal(0, answer);
        Assert.Contains("To check it: To turn it off on the GE Profile PHS925ST1SS:", output);
    }

    [Fact]
    public void NotSureAboutAnOvenTheAppDoesntKnowLeavesItUnknown()
    {
        var (answer, output) = Ask(Ovens.OvenProfiles.Default, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Enter);
        Assert.Null(answer);
        Assert.Contains("Many ovens lower convection settings by themselves", output);
        Assert.Contains("Convection conversion: not known.", output);
    }
}
