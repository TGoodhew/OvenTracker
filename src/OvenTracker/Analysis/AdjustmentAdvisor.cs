namespace OvenTracker.Analysis;

/// <summary>What the recommended adjustment should make as small as it can.</summary>
public enum AdjustObjective
{
    /// <summary>The overall error: least squares across the measured setpoints.</summary>
    Balanced,

    /// <summary>The worst setpoint's error.</summary>
    Minimax,
}

/// <summary>How the oven's thermostat adjustment is assumed to act, when the runs don't show it.</summary>
public enum AdjustModel
{
    /// <summary>An adjustment of k moves the oven by k at every setting.</summary>
    Shift,

    /// <summary>An adjustment of k moves the oven by b·k, where b is the slope of measured against set.</summary>
    Gain,
}

/// <param name="StepC">The oven's adjustment step (1 °F on the GE PHS925).</param>
/// <param name="RangeC">How far the adjustment goes either way (±35 °F on the PHS925).</param>
/// <param name="FavourC">Make the oven right at this temperature, rather than across all of them.</param>
/// <param name="SharedAcrossModes">One adjustment for bake and convection, as on most ovens.</param>
/// <param name="KnownGains">Gains measured on this oven before (its profile's, from characterise), used when the runs don't measure one.</param>
/// <param name="PriorityMode">With one adjustment for both modes, the mode to get right; null weighs them equally.</param>
public sealed record AdjustmentOptions(
    double StepC,
    double RangeC,
    AdjustObjective Objective = AdjustObjective.Balanced,
    double? FavourC = null,
    AdjustModel Model = AdjustModel.Shift,
    bool SharedAcrossModes = true,
    IReadOnlyDictionary<OvenMode, double>? KnownGains = null,
    OvenMode? PriorityMode = null)
{
    /// <summary>The defaults for an oven that works in this unit: 1° steps, up to ±35 °F (±19 °C).</summary>
    public static AdjustmentOptions For(TempUnit unit) =>
        unit == TempUnit.Fahrenheit ? new(1 / 1.8, 35 / 1.8) : new(1, 19);

    /// <summary>
    /// The defaults for a known oven: its step, range and sharing, and any gains measured on it. The generic
    /// profile gives the unit's defaults, so a °C oven gets 1 °C steps.
    /// </summary>
    public static AdjustmentOptions For(Ovens.OvenProfile oven, TempUnit unit) => oven.IsGeneric
        ? For(unit) with { KnownGains = Gains(oven), PriorityMode = oven.PriorityMode }
        : new(oven.AdjustStepC, oven.AdjustRangeC, SharedAcrossModes: oven.SharedAdjustment, KnownGains: Gains(oven), PriorityMode: oven.PriorityMode);

    static IReadOnlyDictionary<OvenMode, double>? Gains(Ovens.OvenProfile oven) =>
        oven.Gains is { Count: > 0 } g ? g.ToDictionary(kv => kv.Key, kv => kv.Value.Gain) : null;
}

/// <summary>One measured setpoint, and the adjustment the oven had while it was measured.</summary>
/// <param name="AdjustmentC">The oven's thermostat adjustment during the run; 0 when the run didn't record one.</param>
public sealed record AdjustPoint(OvenMode Mode, double SetpointC, double OffsetC, double? HalfWidthC, double AdjustmentC);

/// <summary>A setpoint's error now and after the recommended adjustment.</summary>
public sealed record Residual(OvenMode Mode, double SetpointC, double NowC, double AfterC, double? HalfWidthC);

/// <summary>After adjusting, what to set to get a temperature, where the adjustment leaves it out.</summary>
public sealed record DialCorrection(OvenMode Mode, double WantC, double SetC);

/// <summary>Where a mode's gain came from.</summary>
public enum GainSource
{
    /// <summary>Measured by these runs: the same setpoints at different adjustments.</summary>
    Measured,

    /// <summary>From the oven's profile, measured before by characterise.</summary>
    Profile,

    /// <summary>Assumed (1:1, or the oven's own error slope with --adjust-model gain).</summary>
    Assumed,
}

/// <summary>How far one degree of adjustment moves the oven in one mode, and how that's known.</summary>
public sealed record ModeGain(double Gain, GainSource Source, double? HalfWidth);

/// <param name="ChangeC">How much to change the adjustment by.</param>
/// <param name="CurrentC">The adjustment the oven has now, if the run recorded it.</param>
/// <param name="NewSettingC">What to set the adjustment to, when the current one is known.</param>
/// <param name="Clamped">The adjustment wanted was beyond the oven's range, so this is the limit.</param>
/// <param name="Gain">How far the oven moves per degree of adjustment.</param>
/// <param name="GainMeasured">Whether <see cref="Gain"/> was measured (runs at different adjustments) or assumed.</param>
/// <param name="GainFromProfile">Whether <see cref="Gain"/> came from the oven's profile (measured before by characterise).</param>
/// <param name="GainHalfWidthC">The measured gain's uncertainty, roughly, per degree.</param>
/// <param name="Mode">The mode this advice is for, or null for one adjustment across both.</param>
/// <param name="AddSetpointsC">Setpoints worth adding to tell a fixed offset from one that changes with temperature.</param>
/// <param name="TooFewSetpoints">Why the setpoints can't show the error's shape, when they can't.</param>
/// <param name="Curved">The error bends with temperature, more than a straight line explains.</param>
/// <param name="Gains">Each mode's gain and where it came from. <see cref="Gain"/> is their mean.</param>
public sealed record AdjustmentAdvice(
    double ChangeC,
    double? CurrentC,
    double? NewSettingC,
    bool Clamped,
    double Gain,
    bool GainMeasured,
    double? GainHalfWidthC,
    AdjustmentOptions Options,
    OvenMode? Mode,
    IReadOnlyList<Residual> Residuals,
    IReadOnlyList<DialCorrection> DialCorrections,
    IReadOnlyList<double> AddSetpointsC,
    string? TooFewSetpoints,
    bool Curved,
    bool GainFromProfile = false,
    IReadOnlyDictionary<OvenMode, ModeGain>? Gains = null)
{
    public double WorstAfterC => Residuals.Count == 0 ? 0 : Residuals.Max(r => Math.Abs(r.AfterC));

    /// <summary>The mode this puts first, when it's for both modes and was worked out from that one alone; otherwise null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public OvenMode? First => Mode is null && Options.PriorityMode is { } first && Residuals.Any(r => r.Mode == first) ? first : null;

    /// <summary>The worst error left in one mode.</summary>
    public double WorstAfterIn(OvenMode mode) => Residuals.Where(r => r.Mode == mode).Select(r => Math.Abs(r.AfterC)).DefaultIfEmpty(0).Max();
}

/// <summary>
/// Works out the thermostat adjustment that fits the oven best across its setpoints. It models the
/// error at each setpoint, how far the oven's adjustment really moves it, and what the adjustment
/// leaves behind. See docs/oven-control-model.md.
/// </summary>
public static class AdjustmentAdvisor
{
    /// <summary>An error below this isn't worth correcting: about the probe's own accuracy (5 °F).</summary>
    public const double WorthC = 5 / 1.8;

    /// <summary>Setpoints closer together than this (50 °F) can't show how the error changes with temperature.</summary>
    public const double ShapeSpanC = 50 / 1.8;

    /// <summary>Setpoints in the same 0.05 °C step count as the same (runs in °F store 176.667 and 176.67).</summary>
    const double SameSetpointC = 0.05;

    /// <summary>
    /// Which setpoints are "the same": everything that groups setpoints (repeats here, and bake against
    /// convection in <see cref="SessionSummary"/>) uses this key.
    /// </summary>
    public static double SetpointKey(double setpointC) => Math.Round(setpointC / SameSetpointC);

    /// <param name="currentC">The oven's adjustment now (the latest run's), if known.</param>
    public static IReadOnlyList<AdjustmentAdvice> Advise(IReadOnlyList<AdjustPoint> points, AdjustmentOptions options, double? currentC)
    {
        if (points.Count == 0) return [];
        var modes = points.Select(p => p.Mode).Distinct().ToList();
        List<(OvenMode? Mode, IReadOnlyList<AdjustPoint> Points)> groups = options.SharedAcrossModes
            // With only one mode measured, "shared" advice is that mode's advice.
            ? [(modes.Count == 1 ? modes[0] : null, points)]
            : points.GroupBy(p => p.Mode).OrderBy(g => g.Key).Select(g => ((OvenMode?)g.Key, (IReadOnlyList<AdjustPoint>)g.ToList())).ToList();
        return groups.Select(g => AdviseGroup(g.Points, options, currentC, g.Mode)).ToList();
    }

    static AdjustmentAdvice AdviseGroup(IReadOnlyList<AdjustPoint> points, AdjustmentOptions options, double? currentC, OvenMode? mode)
    {
        var reference = currentC ?? points[^1].AdjustmentC;
        var gains = Gains(points, options);
        double G(OvenMode m) => gains[m].Gain;

        // Every setpoint's error as it would be at the reference adjustment, repeats averaged.
        var now = points
            .Select(p => p with { OffsetC = p.OffsetC + G(p.Mode) * (reference - p.AdjustmentC), AdjustmentC = reference })
            .GroupBy(p => (p.Mode, Key: SetpointKey(p.SetpointC)))
            .Select(g => new AdjustPoint(g.Key.Mode, g.Average(p => p.SetpointC), g.Average(p => p.OffsetC),
                g.All(p => p.HalfWidthC is not null) ? Math.Sqrt(g.Sum(p => p.HalfWidthC!.Value * p.HalfWidthC.Value)) / g.Count() : null, reference))
            .OrderBy(p => p.Mode).ThenBy(p => p.SetpointC)
            .ToList();

        // The changes that keep the setting within its range. Without the current setting, only the changes possible
        // from any setting in the range are certain: up to twice the range either way.
        var lo = currentC is { } now0 ? -options.RangeC - now0 : -2 * options.RangeC;
        var hi = currentC is { } now1 ? options.RangeC - now1 : 2 * options.RangeC;
        // A mode put first is the only one fitted; the other moves with it.
        var fitted = options.PriorityMode is { } first && now.Any(p => p.Mode == first) ? now.Where(p => p.Mode == first).ToList() : now;
        var (change, clamped) = Best(fitted, options, G, lo, hi);

        var residuals = now.Select(p => new Residual(p.Mode, p.SetpointC, p.OffsetC, p.OffsetC + G(p.Mode) * change, p.HalfWidthC)).ToList();
        var used = gains.Values.ToList();
        var measured = used.All(g => g.Source == GainSource.Measured);
        var hw = used.Count == 1 ? used[0].HalfWidth
            : used.All(g => g.HalfWidth is not null) ? Math.Sqrt(used.Sum(g => g.HalfWidth!.Value * g.HalfWidth.Value)) / used.Count : null;
        return new AdjustmentAdvice(
            change, currentC, currentC is { } c ? c + change : null, clamped, used.Average(g => g.Gain), measured, measured ? hw : null, options, mode,
            residuals, DialCorrections(residuals), AddSetpoints(now, out var why), why, IsCurved(now),
            !measured && used.Any(g => g.Source == GainSource.Profile), gains);
    }

    /// <summary>
    /// How far the oven moves per degree of adjustment, for each mode: measured, from the same setpoint run
    /// at different adjustments, when there are such pairs; otherwise the oven profile's measured gain;
    /// otherwise assumed from the model.
    /// </summary>
    public static IReadOnlyDictionary<OvenMode, ModeGain> Gains(IReadOnlyList<AdjustPoint> points, AdjustmentOptions options)
    {
        var result = new Dictionary<OvenMode, ModeGain>();
        foreach (var modeGroup in points.GroupBy(p => p.Mode))
        {
            double num = 0, den = 0, variance = 0;
            var everyHalfWidth = true; // a point without one leaves the gain's uncertainty unknown
            foreach (var g in modeGroup.GroupBy(p => SetpointKey(p.SetpointC)))
            {
                var list = g.ToList();
                for (var i = 0; i < list.Count; i++)
                    for (var j = i + 1; j < list.Count; j++)
                    {
                        var dk = list[j].AdjustmentC - list[i].AdjustmentC;
                        if (Math.Abs(dk) < 2 * options.StepC - 1e-9) continue; // too small a change to measure anything
                        num += (list[j].OffsetC - list[i].OffsetC) * dk;
                        den += dk * dk;
                        if (list[i].HalfWidthC is { } hi && list[j].HalfWidthC is { } hj) variance += (hi * hi + hj * hj) * dk * dk;
                        else everyHalfWidth = false;
                    }
            }
            if (den > 0)
            {
                result[modeGroup.Key] = new ModeGain(num / den, GainSource.Measured, everyHalfWidth ? Math.Sqrt(variance) / den : null);
                continue;
            }
            if (options.KnownGains is { } known && known.TryGetValue(modeGroup.Key, out var k))
            {
                result[modeGroup.Key] = new ModeGain(k, GainSource.Profile, null);
                continue;
            }
            var assumed = 1.0;
            if (options.Model == AdjustModel.Gain)
            {
                var list = modeGroup.ToList();
                var fit = Stats.Fit(list.Select(p => p.SetpointC).ToList(), list.Select(p => p.SetpointC + p.OffsetC).ToList());
                if (fit is { Slope: > 0.5 and < 1.5 }) assumed = fit.Slope;
            }
            result[modeGroup.Key] = new ModeGain(assumed, GainSource.Assumed, null);
        }
        return result;
    }

    /// <summary>
    /// The change that best meets the objective, on the oven's steps and within its range, and whether the
    /// range cut it short. Each setpoint moves by its own mode's gain, so a shared adjustment weighs the
    /// modes by how much each one moves. The steps are searched outright: few enough, and exact for either objective.
    /// </summary>
    static (double Change, bool Clamped) Best(IReadOnlyList<AdjustPoint> now, AdjustmentOptions options, Func<OvenMode, double> gain, double lo, double hi)
    {
        if (now.All(p => gain(p.Mode) <= 0.05)) return (0, false); // the adjustment doesn't move the oven: nothing to recommend
        var step = options.StepC;
        if (options.FavourC is { } favour)
        {
            // Right at one temperature: the change that makes each mode's error there (from its own straight line)
            // smallest, in least squares, each mode moving by its own gain. With one mode, simply −error / gain.
            double sgE = 0, sgg = 0;
            foreach (var m in now.GroupBy(p => p.Mode))
            {
                var g = gain(m.Key);
                sgE += g * ErrorAt(m.ToList(), favour);
                sgg += g * g;
            }
            var wanted = Snap(-sgE / sgg, step);
            var allowed = Math.Clamp(wanted, SnapUp(lo, step), SnapDown(hi, step));
            return (allowed, Math.Abs(allowed - wanted) > 1e-9);
        }

        double Cost(double change) => options.Objective == AdjustObjective.Minimax
            ? now.Max(p => Math.Abs(p.OffsetC + gain(p.Mode) * change))
            : now.Sum(p => Math.Pow(p.OffsetC + gain(p.Mode) * change, 2));

        // The best step anywhere (well beyond the range, to see whether the range cuts it short), then within it.
        double BestIn(double from, double to)
        {
            var best = 0.0;
            var bestCost = double.PositiveInfinity;
            for (var k = (long)Math.Ceiling(from / step - 1e-9); k <= (long)Math.Floor(to / step + 1e-9); k++)
            {
                var change = k * step;
                var cost = Cost(change);
                // On a tie, the smaller change.
                if (cost < bestCost - 1e-9 || (Math.Abs(cost - bestCost) <= 1e-9 && Math.Abs(change) < Math.Abs(best)))
                    (best, bestCost) = (change, cost);
            }
            return best;
        }
        var reach = 4 * options.RangeC + now.Max(p => Math.Abs(p.OffsetC)) / Math.Max(0.05, now.Min(p => gain(p.Mode)));
        var anywhere = BestIn(-reach, reach);
        var inRange = BestIn(lo, hi);
        return (inRange, anywhere < lo - 1e-9 || anywhere > hi + 1e-9);
    }

    /// <summary>The error at a temperature: from a straight line through the setpoints, or their mean with only one.</summary>
    static double ErrorAt(IReadOnlyList<AdjustPoint> now, double c)
    {
        var fit = Stats.Fit(now.Select(p => p.SetpointC).ToList(), now.Select(p => p.OffsetC).ToList());
        return fit is null ? now.Average(p => p.OffsetC) : fit.Intercept + fit.Slope * c;
    }

    static IReadOnlyList<DialCorrection> DialCorrections(IReadOnlyList<Residual> residuals)
    {
        if (residuals.All(r => Math.Abs(r.AfterC) < WorthC)) return [];
        // Where the oven still runs hot by r at a setting, set that much lower to get the temperature wanted.
        return residuals.Where(r => Math.Abs(r.AfterC) >= WorthC)
            .Select(r => new DialCorrection(r.Mode, r.SetpointC, r.SetpointC - r.AfterC))
            .ToList();
    }

    /// <summary>Setpoints to add when the ones measured can't show whether the error changes with temperature.</summary>
    static IReadOnlyList<double> AddSetpoints(IReadOnlyList<AdjustPoint> now, out string? why)
    {
        var reasons = new List<(OvenMode Mode, string Why)>();
        var add = new List<double>();
        foreach (var g in now.GroupBy(p => p.Mode))
        {
            var sps = g.Select(p => p.SetpointC).Distinct().Order().ToList();
            var span = sps[^1] - sps[0];
            string reason;
            if (sps.Count == 1)
                reason = "With one setpoint per mode, the app can't tell an error that's the same at every setting from one that grows with temperature.";
            else if (span < ShapeSpanC)
                reason = "The setpoints are too close together to show how the error changes with temperature.";
            else if (sps.Count == 2 && Math.Abs(g.Last().OffsetC - g.First().OffsetC) >= WorthC)
                reason = "The error changes between the two setpoints. A third, in between, would show whether it changes in a straight line.";
            else continue;
            reasons.Add((g.Key, reason));

            if (sps.Count == 2 && span >= ShapeSpanC) add.Add((sps[0] + sps[1]) / 2);
            else
            {
                add.Add(sps[0] - ShapeSpanC);
                add.Add(sps[^1] + ShapeSpanC);
            }
        }
        // One reason when every mode that needs setpoints needs them for the same reason; otherwise each mode's.
        why = reasons.Select(r => r.Why).Distinct().Count() switch
        {
            0 => null,
            1 => reasons[0].Why,
            _ => string.Join(" ", reasons.Select(r => $"{r.Mode}: {r.Why}")),
        };
        // Keep to ordinary baking temperatures (250–500 °F).
        return add.Select(c => Math.Clamp(c, 121, 260)).Distinct().Order().ToList();
    }

    /// <summary>With three or more setpoints in a mode, whether the error bends more than a straight line and the uncertainty explain.</summary>
    static bool IsCurved(IReadOnlyList<AdjustPoint> now)
    {
        foreach (var g in now.GroupBy(p => p.Mode))
        {
            var list = g.ToList();
            if (list.Count < 3) continue;
            var fit = Stats.Fit(list.Select(p => p.SetpointC).ToList(), list.Select(p => p.OffsetC).ToList());
            if (fit is null) continue;
            var worst = list.Max(p => Math.Abs(p.OffsetC - (fit.Intercept + fit.Slope * p.SetpointC)) - (p.HalfWidthC ?? 0));
            if (worst > Math.Max(1.0, WorthC / 2)) return true;
        }
        return false;
    }

    static double Snap(double c, double step) => Math.Round(c / step, MidpointRounding.AwayFromZero) * step;
    static double SnapDown(double c, double step) => Math.Floor(c / step + 1e-9) * step;
    static double SnapUp(double c, double step) => Math.Ceiling(c / step - 1e-9) * step;
}
