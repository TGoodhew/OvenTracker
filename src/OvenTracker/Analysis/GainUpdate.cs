using System.Text.Json;
using OvenTracker.Meter;
using OvenTracker.Session;

namespace OvenTracker.Analysis;

/// <summary>A run's setpoints that can measure the gain, and when it was.</summary>
public sealed record GainRun(DateTimeOffset Started, IReadOnlyList<AdjustPoint> Points);

/// <summary>A mode's gain as this run and the earlier ones measure it, beside the one saved in the oven's profile.</summary>
/// <param name="Setpoints">Each setpoint measured at different adjustments, with the gain it gives on its own.</param>
/// <param name="Odd">Those whose own gain is too far from the rest's to be the measurement's uncertainty.</param>
public sealed record GainProposal(OvenMode Mode, double Gain, double HalfWidth, double? Saved,
    IReadOnlyList<(double SetpointC, double Gain)> Setpoints, IReadOnlyList<(double SetpointC, double Gain)> Odd)
{
    /// <summary>The setpoints disagree, or the gain isn't one an oven's adjustment should have: a measurement may be bad.</summary>
    public bool Suspect => Odd.Count > 0 || Gain is < GainUpdate.LeastLikely or > GainUpdate.MostLikely;

    /// <summary>Whether it differs from the saved gain as shown, to two decimals.</summary>
    public bool Changes => Saved is not { } s || Math.Round(s, 2) != Math.Round(Gain, 2);
}

/// <summary>What the runs so far say the oven's gains are.</summary>
/// <param name="Runs">The earlier runs used, oldest first.</param>
public sealed record GainReview(IReadOnlyList<GainProposal> Modes, IReadOnlyList<GainRun> Runs)
{
    public bool Changes => Modes.Any(m => m.Changes);
    public bool Suspect => Modes.Any(m => m.Suspect);
}

/// <summary>
/// After a run, whether the oven's saved gains should change. One run at one adjustment can't measure a gain, so it's
/// taken together with every earlier run of the same oven, with the same meter and probe, as analyze takes several
/// runs. Each run at another adjustment adds to the evidence. See spec/analysis.md, Updating the gains.
/// </summary>
public static class GainUpdate
{
    /// <summary>A gain known less closely than this (±95 %) isn't offered: the adjustments were too close together.</summary>
    public const double WorstHalfWidth = 0.2;

    /// <summary>How far a setpoint's own gain may be from the mode's, beyond its uncertainty, before it's called odd.</summary>
    public const double OddBy = 0.25;

    /// <summary>Gains outside this range are suspect: an adjustment should move the oven about 1:1.</summary>
    public const double LeastLikely = 0.5, MostLikely = 1.5;

    /// <summary>
    /// The setpoints that can measure a gain: settled and precise, at a known adjustment, and for convection with the
    /// oven's conversion known to be off or on, since not knowing it could be 25 °F out.
    /// </summary>
    public static IReadOnlyList<AdjustPoint> Usable(SessionInfo info, IReadOnlyList<PointResult> results) =>
    [
        .. from r in results
           where r.Metrics is { Reason: CompletionReason.Converged, MetPrecision: true, OffsetC: not null }
           where r.Point.Mode != OvenMode.Convection || r.Point.ConversionC is not null || Report.ConversionFor(info.Oven) is null
           let adjustment = r.Point.AdjustmentC ?? info.AdjustmentC
           where adjustment is not null
           select new AdjustPoint(r.Point.Mode, r.Point.TargetC, r.Metrics.OffsetC!.Value, r.Metrics.HalfWidthC, adjustment.Value),
    ];

    /// <summary>The same real oven, read by the same kind of meter with the same probe, so their offsets can be compared.</summary>
    public static bool Comparable(SessionInfo a, SessionInfo b) =>
        a.Driver is not null && a.Driver != SimulatedDriver.DriverName && a.Driver == b.Driver
        && a.Oven is { IsGeneric: false } oven && oven.Key == b.Oven?.Key
        && a.Sensor is { } sensor && sensor.Name == b.Sensor?.Name;

    sealed record SavedResults(SessionInfo Session, IReadOnlyList<PointResult> Results);

    /// <summary>The earlier runs in <paramref name="runsFolder"/> that can be compared with this one, oldest first. Files that can't be read are skipped.</summary>
    public static IReadOnlyList<GainRun> EarlierRuns(string runsFolder, string thisRun, SessionInfo info)
    {
        var runs = new List<GainRun>();
        if (!Directory.Exists(runsFolder)) return runs;
        foreach (var folder in Directory.EnumerateDirectories(runsFolder))
        {
            var file = Path.Combine(folder, "results.json");
            if (!File.Exists(file) || Path.GetFullPath(folder) == Path.GetFullPath(thisRun)) continue;
            try
            {
                if (JsonSerializer.Deserialize<SavedResults>(File.ReadAllText(file), Json.Options) is not { Session: { } session, Results: { } results }
                    || !Comparable(info, session)) continue;
                if (Usable(session, results) is { Count: > 0 } points) runs.Add(new GainRun(session.Started, points));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        }
        return [.. runs.OrderBy(r => r.Started)];
    }

    /// <summary>The gains this run and the earlier ones measure together, for the modes this run adds to; null when it adds to none.</summary>
    /// <param name="saved">The gains in the oven's profile now.</param>
    public static GainReview? Review(IReadOnlyList<AdjustPoint> current, IReadOnlyList<GainRun> earlier, AdjustmentOptions options,
        IReadOnlyDictionary<OvenMode, Ovens.MeasuredGain>? saved)
    {
        options = options with { KnownGains = null };
        var all = earlier.SelectMany(r => r.Points).Concat(current).ToList();
        var modes = new List<GainProposal>();
        foreach (var mode in all.Select(p => p.Mode).Distinct().Order())
        {
            var points = all.Where(p => p.Mode == mode).ToList();
            // This run has to add something: one of its setpoints, measured at another adjustment too.
            if (!current.Any(c => c.Mode == mode && points.Any(p => SameSetpoint(p, c) && Differs(p, c, options)))) continue;
            if (Measure(points, options) is not { HalfWidth: { } halfWidth } gain || halfWidth > WorstHalfWidth) continue;
            var each = points.GroupBy(p => AdjustmentAdvisor.SetpointKey(p.SetpointC)).OrderBy(g => g.Key)
                .Select(g => (SetpointC: g.First().SetpointC, Gain: Measure([.. g], options)))
                .Where(g => g.Gain is not null).ToList();
            modes.Add(new GainProposal(mode, gain.Gain, halfWidth, saved is not null && saved.TryGetValue(mode, out var s) ? s.Gain : null,
                [.. each.Select(g => (g.SetpointC, g.Gain!.Gain))],
                [.. each.Where(g => Math.Abs(g.Gain!.Gain - gain.Gain) > OddBy + (g.Gain.HalfWidth ?? 0)).Select(g => (g.SetpointC, g.Gain!.Gain))]));
        }
        if (modes.Count == 0) return null;
        return new GainReview(modes, [.. earlier.Where(r => r.Points.Any(p => modes.Any(m => m.Mode == p.Mode)))]);
    }

    static bool SameSetpoint(AdjustPoint a, AdjustPoint b) => AdjustmentAdvisor.SetpointKey(a.SetpointC) == AdjustmentAdvisor.SetpointKey(b.SetpointC);

    static bool Differs(AdjustPoint a, AdjustPoint b, AdjustmentOptions options) => Math.Abs(a.AdjustmentC - b.AdjustmentC) >= 2 * options.StepC - 1e-9;

    static ModeGain? Measure(IReadOnlyList<AdjustPoint> points, AdjustmentOptions options) =>
        AdjustmentAdvisor.Gains(points, options).Values.Single() is { Source: GainSource.Measured } g ? g : null;
}
