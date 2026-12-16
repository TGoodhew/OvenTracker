using OvenTracker.Analysis;
using OvenTracker.Commands;
using OvenTracker.Ovens;
using OvenTracker.Session;

namespace OvenTracker.Tests;

/// <summary>--priority: the mode to get right when bake and convection share one adjustment.</summary>
public sealed class PriorityTests : IDisposable
{
    static double T(double f) => (f - 32) / 1.8;
    static double D(double f) => f / 1.8;

    readonly string ovens = Path.Combine(Path.GetTempPath(), "OvenTrackerPriority-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(ovens)) Directory.Delete(ovens, true); }

    static readonly OvenProfile Ge = OvenProfiles.Find("ge-phs925", Path.Combine(Path.GetTempPath(), "none"))! with
    {
        Gains = new Dictionary<OvenMode, MeasuredGain> { [OvenMode.Bake] = new(1.05, 0.02, DateTimeOffset.UnixEpoch), [OvenMode.Convection] = new(0.97, 0.04, DateTimeOffset.UnixEpoch) },
    };

    static AdjustPoint P(OvenMode mode, double setF, double offsetF) => new(mode, T(setF), D(offsetF), D(1), D(-35));

    // The PHS925 as measured on 15 December 2026, at -35 °F.
    static readonly AdjustPoint[] Bake = [P(OvenMode.Bake, 350, -16.1), P(OvenMode.Bake, 400, -20.1), P(OvenMode.Bake, 450, -17.5)];
    static readonly AdjustPoint[] Convection = [P(OvenMode.Convection, 350, -54.4), P(OvenMode.Convection, 400, -51.5), P(OvenMode.Convection, 450, -51.5)];

    static AdjustmentAdvice Advise(OvenMode? first, bool shared = true, params AdjustPoint[] points) =>
        AdjustmentAdvisor.Advise(points, AdjustmentOptions.For(Ge with { PriorityMode = first }, TempUnit.Fahrenheit) with { SharedAcrossModes = shared }, D(-35))[0];

    [Theory]
    [InlineData(null, -1)]
    [InlineData(OvenMode.Bake, -18)]
    [InlineData(OvenMode.Convection, 19)]
    public void TheAdjustmentFitsTheModePutFirst(OvenMode? first, double wantF)
    {
        var a = Advise(first, true, [.. Bake, .. Convection]);
        Assert.Equal(wantF, a.NewSettingC!.Value * 1.8, 6);
        Assert.Equal(first, a.First);
        Assert.Equal(6, a.Residuals.Count); // the other mode is still shown
    }

    [Fact]
    public void TheOtherModesErrorIsStillGiven()
    {
        var a = Advise(OvenMode.Bake, true, [.. Bake, .. Convection]);
        Assert.InRange(a.WorstAfterIn(OvenMode.Bake) * 1.8, 0, 3);
        Assert.InRange(a.WorstAfterIn(OvenMode.Convection) * 1.8, 35, 40);
    }

    [Fact]
    public void APriorityThatWasntMeasuredChangesNothing()
    {
        var a = Advise(OvenMode.Bake, true, Convection);
        Assert.Null(a.First);
        Assert.Equal(Advise(null, true, Convection).ChangeC, a.ChangeC);
    }

    [Fact]
    public void SeparateAdjustmentsIgnoreIt()
    {
        var options = AdjustmentOptions.For(Ge with { PriorityMode = OvenMode.Bake }, TempUnit.Fahrenheit) with { SharedAcrossModes = false };
        var advice = AdjustmentAdvisor.Advise([.. Bake, .. Convection], options, D(-35));
        Assert.Equal([-18, 19], advice.Select(a => Math.Round(a.NewSettingC!.Value * 1.8)));
        Assert.All(advice, a => Assert.Null(a.First));
    }

    [Fact]
    public void TheOptionOverridesTheOven()
    {
        var bakeFirst = Ge with { PriorityMode = OvenMode.Bake };
        Assert.Equal(OvenMode.Bake, new RunSettings().BuildOptions(TempUnit.Fahrenheit, null, bakeFirst).PriorityMode);
        Assert.Null(new RunSettings { Priority = "both" }.BuildOptions(TempUnit.Fahrenheit, null, bakeFirst).PriorityMode);
        Assert.Equal(OvenMode.Convection, new RunSettings { Priority = "Convection" }.BuildOptions(TempUnit.Fahrenheit, null, bakeFirst).PriorityMode);
        // Saved options keep their own, unless an oven is chosen again.
        var saved = AdjustmentOptions.For(Ge, TempUnit.Fahrenheit);
        Assert.Null(new RunSettings().BuildOptions(TempUnit.Fahrenheit, saved, bakeFirst).PriorityMode);
        Assert.Equal(OvenMode.Bake, new RunSettings { Oven = "ge-phs925" }.BuildOptions(TempUnit.Fahrenheit, saved, bakeFirst).PriorityMode);
        Assert.False(SharedSettings.ParsePriority("broil").Ok);
        Assert.False(new RunSettings { Priority = "broil" }.Validate().Successful);
    }

    [Fact]
    public void RunRemembersItWithoutLosingWhatElseIsSaved()
    {
        OvenProfiles.Save(Ge, ovens);
        var older = Ge with { Gains = null }; // a resumed run's copy
        Assert.Contains("puts [bold orange1]bake[/] first", RunCommand.SavePriority(older, OvenMode.Bake, ovens));
        var now = OvenProfiles.Find("ge-phs925", ovens)!;
        Assert.Equal(OvenMode.Bake, now.PriorityMode);
        Assert.Equal(1.05, now.Gains![OvenMode.Bake].Gain);
        Assert.Null(RunCommand.SavePriority(older, OvenMode.Bake, ovens)); // nothing changed
        Assert.Contains("equally", RunCommand.SavePriority(older, null, ovens));
        Assert.Null(OvenProfiles.Find("ge-phs925", ovens)!.PriorityMode);
        Assert.Contains("generic", RunCommand.SavePriority(OvenProfiles.Find("generic", ovens)!, OvenMode.Bake, ovens));
    }

    [Fact]
    public void SavingMeasuredGainsKeepsIt()
    {
        OvenProfiles.Save(Ge with { PriorityMode = OvenMode.Bake }, ovens);
        PointResult Point(int i, double adjF, double offF) => new(new TestPoint(i, OvenMode.Bake, T(350), AdjustmentC: D(adjF)),
            new PointMetrics(T(350), CompletionReason.Converged, UnitKind.Cycle, 4, 0, T(350 + offF), D(1), 1, 0, D(15), T(340), T(360), 10, T(70), 20, D(5), 30, 60, 90, null, null, D(2)));
        PointResult[] results = [Point(1, 0, 20), Point(2, -35, -16)];
        var info = new SessionInfo("t", DateTimeOffset.UnixEpoch, "m", "l", TempUnit.Fahrenheit, D(15), new AnalysisOptions { PrecisionC = D(2) }, results.Select(r => r.Point).ToList(), AdjustmentC: D(-35), Oven: Ge);
        Directory.CreateDirectory(Path.Combine(ovens, "run"));
        RunCommand.SaveCharacterisation(info, results, Path.Combine(ovens, "run"), Ge, save: true, ovenFolder: ovens);
        var now = OvenProfiles.Find("ge-phs925", ovens)!;
        Assert.Equal(OvenMode.Bake, now.PriorityMode);
        Assert.Equal(36 / 35.0, now.Gains![OvenMode.Bake].Gain, 3);
        Assert.Equal(0.97, now.Gains[OvenMode.Convection].Gain);
    }
}
