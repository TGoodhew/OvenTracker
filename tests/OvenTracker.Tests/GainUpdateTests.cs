using OvenTracker.Analysis;
using OvenTracker.Commands;
using OvenTracker.Meter;
using OvenTracker.Ovens;
using OvenTracker.Session;
using OvenTracker.Ui;
using Spectre.Console;
using Spectre.Console.Testing;

namespace OvenTracker.Tests;

/// <summary>The end of a run: whether the oven's saved gains should change, from this run and the earlier ones, and the results screen.</summary>
[Collection(nameof(ConsoleCollection))]
public sealed class GainUpdateTests : IDisposable
{
    static double T(double f) => (f - 32) / 1.8;
    static double D(double f) => f / 1.8;

    readonly string folder = Path.Combine(Path.GetTempPath(), "OvenTrackerGainUpdate-" + Guid.NewGuid().ToString("N"));
    string Runs => Path.Combine(folder, "runs");
    string Ovens => Path.Combine(folder, "ovens");

    public GainUpdateTests() => Directory.CreateDirectory(Runs);
    public void Dispose() => Directory.Delete(folder, true);

    static readonly OvenProfile Ge = OvenProfiles.Find("ge-phs925", Path.Combine(Path.GetTempPath(), "none"))! with
    {
        Gains = new Dictionary<OvenMode, MeasuredGain> { [OvenMode.Bake] = new(0.53, 0.04, DateTimeOffset.UnixEpoch), [OvenMode.Convection] = new(0.63, 0.06, DateTimeOffset.UnixEpoch) },
    };

    static PointResult Point(int index, OvenMode mode, double setF, double offsetF, double? conversionC = 0, CompletionReason reason = CompletionReason.Converged) =>
        new(new TestPoint(index, mode, T(setF), ConversionC: mode == OvenMode.Convection ? conversionC : null),
            new PointMetrics(T(setF), reason, UnitKind.Cycle, 4, 0, T(setF + offsetF), D(1), 1, 0, D(15), T(setF + offsetF - 8), T(setF + offsetF + 8), 10, T(70), 20, D(5), 30, 60, 90, null, null, D(2)));

    static SessionInfo Info(double? adjF, int day, IReadOnlyList<PointResult> results, string driver = "121gw", string probe = "THS", OvenProfile? oven = null) =>
        new("t", new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.Zero), "EEVblog 121GW", "ble", TempUnit.Fahrenheit, D(15), new AnalysisOptions { PrecisionC = D(2) },
            results.Select(r => r.Point).ToList(), Driver: driver, Sensor: new Sensor(probe, 1.5, 0), AdjustmentC: adjF is { } a ? D(a) : null, Oven: oven ?? Ge);

    string Save(SessionInfo info, IReadOnlyList<PointResult> results)
    {
        var dir = Path.Combine(Runs, info.Started.ToString("yyyy-MM-dd HHmm") + " " + Guid.NewGuid().ToString("N")[..4]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "results.json"), RunRecorder.ResultsJson(info, results));
        return dir;
    }

    // The PHS925 as measured on 14 and 15 December 2026.
    static readonly PointResult[] AtZero =
    [
        Point(1, OvenMode.Bake, 350, 20), Point(2, OvenMode.Convection, 350, -20.5), Point(3, OvenMode.Bake, 400, 17),
        Point(4, OvenMode.Convection, 400, -17.1, conversionC: null), Point(5, OvenMode.Bake, 450, 19.2),
    ];
    static readonly PointResult[] AtMinus35 =
    [
        Point(1, OvenMode.Bake, 350, -16.1), Point(2, OvenMode.Convection, 350, -54.4), Point(3, OvenMode.Bake, 400, -20.1),
        Point(4, OvenMode.Convection, 400, -51.5), Point(5, OvenMode.Bake, 450, -17.5),
    ];

    GainReview? ReviewOf(SessionInfo info, IReadOnlyList<PointResult> results) =>
        GainUpdate.Review(GainUpdate.Usable(info, results), GainUpdate.EarlierRuns(Runs, Path.Combine(Runs, "this"), info), AdjustmentOptions.For(info.Oven!, info.Unit), info.Oven!.Gains);

    [Fact]
    public void TwoRunsAtDifferentAdjustmentsMeasureTheGain()
    {
        Save(Info(0, 14, AtZero), AtZero);
        var review = ReviewOf(Info(-35, 15, AtMinus35), AtMinus35)!;

        Assert.Equal([OvenMode.Bake, OvenMode.Convection], review.Modes.Select(m => m.Mode));
        Assert.Equal(1.05, review.Modes[0].Gain, 2);
        Assert.Equal(0.53, review.Modes[0].Saved);
        Assert.Equal(3, review.Modes[0].Setpoints.Count);
        // 400 °F convection isn't used: whether the conversion was on for it isn't known.
        Assert.Equal(350, Assert.Single(review.Modes[1].Setpoints).SetpointC * 1.8 + 32, 6);
        Assert.Equal(0.97, review.Modes[1].Gain, 2);
        Assert.True(review.Changes);
        Assert.False(review.Suspect);
    }

    [Fact]
    public void AThirdRunIsPooledWithTheOthersNotTakenAlone()
    {
        Save(Info(0, 14, AtZero), AtZero);
        Save(Info(-35, 15, AtMinus35), AtMinus35);
        PointResult[] third = [Point(1, OvenMode.Bake, 350, 4)]; // on its own against 0 °F: −16 for −18, 0.89
        var bake = Assert.Single(ReviewOf(Info(-18, 16, third), third)!.Modes, m => m.Mode == OvenMode.Bake);
        Assert.InRange(bake.Gain, 1.0, 1.05);
    }

    [Fact]
    public void OnlyRunsThatCanBeComparedAreUsed()
    {
        Save(Info(0, 1, AtZero, probe: "Fluke 80BK-A"), AtZero);
        Save(Info(0, 2, AtZero, driver: "u1253b"), AtZero);
        Save(Info(0, 3, AtZero, driver: SimulatedDriver.DriverName), AtZero);
        Save(Info(null, 4, AtZero), AtZero); // its adjustment wasn't recorded
        Save(Info(-35, 5, AtMinus35), AtMinus35); // at the same adjustment
        Save(Info(0, 6, AtZero, oven: OvenProfiles.Default), AtZero);
        PointResult[] cutShort = [Point(1, OvenMode.Bake, 350, 20, reason: CompletionReason.Aborted)];
        Save(Info(0, 7, cutShort), cutShort);
        File.WriteAllText(Path.Combine(Save(Info(0, 8, AtZero), AtZero), "results.json"), "{ not json");
        Assert.Null(ReviewOf(Info(-35, 15, AtMinus35), AtMinus35));
    }

    [Fact]
    public void AdjustmentsTooCloseTogetherArentOffered()
    {
        Save(Info(0, 14, AtZero), AtZero);
        PointResult[] near = [Point(1, OvenMode.Bake, 350, 17)];
        Assert.Null(ReviewOf(Info(-3, 15, near), near)); // ±1 °F on each, over 3 °F: ±0.47
    }

    [Fact]
    public void SetpointsThatDisagreeMakeTheGainSuspect()
    {
        // November's characterisation: 450 °F moved by 31.5 for +29, and 350 °F by −46.6.
        PointResult[] before = [Point(1, OvenMode.Bake, 350, 14.3), Point(2, OvenMode.Bake, 450, 21.9)], after = [Point(1, OvenMode.Bake, 350, -32.3), Point(2, OvenMode.Bake, 450, 53.4)];
        Save(Info(0, 14, before), before);
        var review = ReviewOf(Info(29, 15, after), after)!;
        Assert.True(review.Suspect);
        Assert.Equal(2, review.Modes[0].Odd.Count);
    }

    (SessionInfo? Updated, string Output) Offer(double adjF, PointResult[] results, params ConsoleKey[] keys)
    {
        var console = new TestConsole().Interactive();
        console.Profile.Width = 120;
        foreach (var key in keys) { console.Input.PushKey(key); if (key != ConsoleKey.Enter) console.Input.PushKey(ConsoleKey.Enter); }
        var before = AnsiConsole.Console;
        AnsiConsole.Console = console;
        try
        {
            var updated = RunCommand.OfferGainUpdateAsync(Info(adjF, 15, results), results, Path.Combine(Runs, "this"), Runs, Ovens, CancellationToken.None).GetAwaiter().GetResult();
            return (updated, console.Output);
        }
        finally { AnsiConsole.Console = before; }
    }

    [Fact]
    public void YesSavesTheGainsAndTheReportUsesThem()
    {
        Save(Info(0, 14, AtZero), AtZero);
        var (updated, output) = Offer(-35, AtMinus35, ConsoleKey.Enter); // yes is the default
        Assert.Contains("2026-12-14 09:00, adjustment 0 °F", output);
        Assert.Contains("350 °F: 1.03, 400 °F: 1.06, 450 °F: 1.05", output);
        Assert.Equal(1.05, OvenProfiles.Find("ge-phs925", Ovens)!.Gains![OvenMode.Bake].Gain, 2);
        var advice = Assert.Single(new Report(updated!, AtMinus35).Advice());
        Assert.True(advice.GainFromProfile);
        Assert.Equal(1.01, advice.Gain, 2);

        // Once saved, the same runs have nothing new to say.
        Assert.DoesNotContain("Update the gain", Offer(-35, AtMinus35).Output);
    }

    [Fact]
    public void NoLeavesTheProfileAlone()
    {
        Save(Info(0, 14, AtZero), AtZero);
        var (updated, output) = Offer(-35, AtMinus35, ConsoleKey.N);
        Assert.Null(updated);
        Assert.Contains("left as it was", output);
        Assert.False(File.Exists(Path.Combine(Ovens, "ge-phs925.json")));
    }

    [Fact]
    public void ASuspectGainIsntSavedByDefault()
    {
        PointResult[] before = [Point(1, OvenMode.Bake, 350, 14.3), Point(2, OvenMode.Bake, 450, 21.9)], after = [Point(1, OvenMode.Bake, 350, -32.3), Point(2, OvenMode.Bake, 450, 53.4)];
        Save(Info(0, 14, before), before);
        var (updated, output) = Offer(29, after, ConsoleKey.Enter);
        Assert.Null(updated);
        Assert.Contains("Bake's setpoints disagree about the gain", output);
    }

    [Fact]
    public void TheResultsScreenSaysEachThingOnceAndListsTheSteps()
    {
        var console = new TestConsole();
        console.Profile.Width = 120;
        var before = AnsiConsole.Console;
        AnsiConsole.Console = console;
        try { ConsoleReport.Full(new Report(Info(-35, 15, AtMinus35), AtMinus35)); }
        finally { AnsiConsole.Console = before; }
        var lines = console.Output.Split('\n').Select(l => l.TrimEnd()).ToList();
        if (Environment.GetEnvironmentVariable("OVENTRACKER_SHOW") is { } show) File.WriteAllText(show, console.Output);
        Assert.Contains("Bake runs 17.9 °F cold on average over 3 setpoints (worst 20.1 °F).", lines);
        Assert.Contains("1.  Touch BROIL HI/LO and BAKE at the same time until the display shows SF.", lines);
        Assert.Contains("5.  Check the display shows the right sign, then touch START.", lines);
        Assert.DoesNotContain("To set it on the GE Profile PHS925ST1SS: 1.", console.Output);
        Assert.DoesNotContain("hasn't been measured", console.Output); // it's using the saved gain
        Assert.Equal(1, lines.Count(l => l.Contains("Set it to")));
        Assert.All(lines, l => Assert.True(l.Length <= 120));
    }
}
