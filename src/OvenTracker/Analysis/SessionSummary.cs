namespace OvenTracker.Analysis;

/// <param name="AdjustmentC">
/// The oven's thermostat adjustment while this point was measured, when it differs from the session's
/// (points from several runs analysed together). Null means the session's.
/// </param>
/// <param name="ConversionC">
/// For a convection point, the oven's own convection conversion while it was measured: how far the oven lowered the
/// setting by itself (0 when it was confirmed off). Null when no one said, as in runs made before the app asked.
/// </param>
public sealed record TestPoint(int Index, OvenMode Mode, double SetpointC, double? AdjustmentC = null, double? ConversionC = null)
{
    /// <summary>
    /// The temperature the oven was really aiming at: the setting, less any convection conversion that was on. The
    /// analysis measures the point against this.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double TargetC => SetpointC - (ConversionC ?? 0);

    /// <summary>Whether the oven's convection conversion was on for this point, so it aimed below the setting.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ConversionOn => ConversionC is > 0;
}

/// <param name="AfterReset">
/// Measured after a break (a resumed session, or a wait for the oven to cool), not straight after the
/// setpoint before it, so its time to temperature and first peak aren't comparable with the others.
/// </param>
/// <param name="StartedWarm">
/// The first setpoint, started with the oven still warm rather than from cold, so its time to temperature
/// and first peak aren't from cold.
/// </param>
public sealed record PointResult(TestPoint Point, PointMetrics Metrics, bool AfterReset = false, bool StartedWarm = false);

public enum Verdict { Accurate, Borderline, OutOfTolerance, Inconclusive }

public sealed record ModeSummary(
    OvenMode Mode,
    int Points,
    double MeanOffsetC,
    double MaxAbsOffsetC,
    double? GainPerDegree,
    double? MeanSwingC,
    double? MeanCycleMinutes,
    double SuggestedCalibrationC);

public sealed record ModeComparison(double SetpointC, PointMetrics Bake, PointMetrics Convection)
{
    /// <summary>Convection mean minus bake mean.</summary>
    public double DeltaMeanC => Convection.MeanC!.Value - Bake.MeanC!.Value;
    public double? DeltaSwingC => Convection.SwingC - Bake.SwingC;
    public double? DeltaTimeToSetpointMinutes => Convection.TimeToSetpointMinutes - Bake.TimeToSetpointMinutes;

    /// <summary>Whether the two means differ by more than their combined 95 % uncertainty.</summary>
    public bool Significant
    {
        get
        {
            var a = Bake.HalfWidthC ?? double.PositiveInfinity;
            var b = Convection.HalfWidthC ?? double.PositiveInfinity;
            return Math.Abs(DeltaMeanC) > Math.Sqrt(a * a + b * b);
        }
    }
}

public static class SessionSummary
{
    public static Verdict Judge(PointMetrics m, double toleranceC) =>
        m.OffsetC is { } off ? Judge(off, m.HalfWidthC, toleranceC) : Verdict.Inconclusive;

    /// <summary>
    /// An error against the tolerance, given its ±95 % half-width. Without a half-width the uncertainty is
    /// unknown, so an error within tolerance is only Borderline. The verdicts and the report's "Within tolerance?"
    /// column both use this.
    /// </summary>
    public static Verdict Judge(double offsetC, double? halfWidthC, double toleranceC)
    {
        if (halfWidthC is not { } hw) return Math.Abs(offsetC) <= toleranceC ? Verdict.Borderline : Verdict.OutOfTolerance;
        if (Math.Abs(offsetC) + hw <= toleranceC) return Verdict.Accurate;
        if (Math.Abs(offsetC) - hw > toleranceC) return Verdict.OutOfTolerance;
        return Verdict.Borderline;
    }

    public static IReadOnlyList<PointResult> Usable(IEnumerable<PointResult> results) =>
        results.Where(r => r.Metrics.MeanC is not null).ToList();

    public static IReadOnlyList<ModeSummary> ByMode(IEnumerable<PointResult> results)
    {
        var list = new List<ModeSummary>();
        foreach (var g in Usable(results).GroupBy(r => r.Point.Mode).OrderBy(g => g.Key))
        {
            // Against what the oven was aiming at (the setting, less any convection conversion that was on).
            var pts = g.OrderBy(r => r.Point.TargetC).ToList();
            var offsets = pts.Select(r => r.Metrics.OffsetC!.Value).ToList();
            double? gain = null;
            if (pts.Select(p => p.Point.TargetC).Distinct().Count() >= 2)
                gain = Stats.Fit(pts.Select(p => p.Point.TargetC).ToList(), pts.Select(p => p.Metrics.MeanC!.Value).ToList())?.Slope;
            var swings = pts.Where(p => p.Metrics.SwingC is not null).Select(p => p.Metrics.SwingC!.Value).ToList();
            var cycles = pts.Where(p => p.Metrics.CycleMinutes is not null).Select(p => p.Metrics.CycleMinutes!.Value).ToList();
            var meanOffset = offsets.Average();
            list.Add(new ModeSummary(
                g.Key, pts.Count, meanOffset, offsets.Max(Math.Abs), gain,
                swings.Count > 0 ? swings.Average() : null,
                cycles.Count > 0 ? cycles.Average() : null,
                -meanOffset));
        }
        return list;
    }

    public static IReadOnlyList<ModeComparison> Compare(IEnumerable<PointResult> results)
    {
        var usable = Usable(results);
        var list = new List<ModeComparison>();
        foreach (var g in usable.GroupBy(r => AdjustmentAdvisor.SetpointKey(r.Point.SetpointC)).OrderBy(g => g.Key))
        {
            var bake = g.LastOrDefault(r => r.Point.Mode == OvenMode.Bake);
            var conv = g.LastOrDefault(r => r.Point.Mode == OvenMode.Convection);
            if (bake is not null && conv is not null)
                list.Add(new ModeComparison(g.First().Point.SetpointC, bake.Metrics, conv.Metrics));
        }
        return list;
    }
}
