using System.Globalization;
using System.Text;
using OvenTracker.Analysis;

namespace OvenTracker.Session;

/// <summary>The rows of the results tables, as text, shared by the console and the Markdown report.</summary>
public sealed class Report(SessionInfo info, IReadOnlyList<PointResult> results)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly UnitFormatter f = new(info.Unit);

    public SessionInfo Info => info;
    public IReadOnlyList<PointResult> Results => results;
    public UnitFormatter Format => f;

    public static string Minutes(double? m) => m is { } v ? $"{v.ToString("F0", Inv)} min" : "—";

    public static string VerdictText(Verdict v) => v switch
    {
        Verdict.Accurate => "Accurate",
        Verdict.Borderline => "Borderline",
        Verdict.OutOfTolerance => "Out of tolerance",
        _ => "Inconclusive",
    };

    public string ReasonText(PointMetrics m) => m.Reason switch
    {
        CompletionReason.Converged => "settled and measured",
        CompletionReason.TimedOut => $"stopped at the {info.Options.MaxPointMinutes:F0} min limit",
        CompletionReason.Manual => "finished early by you",
        CompletionReason.Aborted => "interrupted",
        CompletionReason.Skipped => "skipped",
        _ => "",
    };

    public static readonly string[] PointColumns =
        ["Mode", "Set", "Measured", "Offset", "±95 %", "Verdict", "Swing", "Range", "Cycle", "To temp", "First peak", "Time", "Used"];

    public IEnumerable<(PointResult R, Verdict V, string[] Cells)> PointRows()
    {
        foreach (var r in results)
        {
            var m = r.Metrics;
            var v = SessionSummary.Judge(m, info.ToleranceC);
            var used = m.Units == 0 ? "—" : $"{m.Units} {(m.Kind == UnitKind.Block ? "blocks" : "cycles")}";
            yield return (r, v,
            [
                Temp.ModeName(r.Point.Mode),
                f.Setpoint(r.Point.SetpointC) + AimsAt(r.Point, f) + (r.Point.AdjustmentC is { } adj && adj != (info.AdjustmentC ?? 0) ? $" (adj {Adjustment(adj)})" : "")
                    + (r.AfterReset ? " (after a reset)" : "") + (r.StartedWarm ? " (started warm)" : ""),
                m.MeanC is { } mean ? f.T(mean) : "—",
                m.OffsetC is { } off ? f.D(off) : "—",
                m.HalfWidthC is { } hw ? f.Span(hw) : "—",
                VerdictText(v),
                m.SwingC is { } sw ? f.Span(sw) : "—",
                m.MinC is { } lo && m.MaxC is { } hi ? $"{f.ToDisplay(lo).ToString("F0", Inv)}–{f.ToDisplay(hi).ToString("F0", Inv)}" : "—",
                m.Kind == UnitKind.Cycle && m.CycleMinutes is { } c ? $"{c.ToString("F1", Inv)} min" : "—",
                Minutes(m.TimeToSetpointMinutes),
                m.OvershootC is { } os ? f.D(os) : "—",
                Minutes(m.TotalMinutes),
                used,
            ]);
        }
    }

    /// <summary>
    /// After a setting, when the oven's convection conversion was on for it: what the oven really aimed at, e.g.
    /// " (conversion on: aims at 325 °F)". Empty otherwise.
    /// </summary>
    public static string AimsAt(TestPoint p, UnitFormatter f) => p.ConversionOn ? $" (conversion on: aims at {f.Setpoint(p.TargetC)})" : "";

    /// <summary>
    /// How far the oven's convection conversion lowers a setting: its profile's, or 25 °F (14 °C), the usual amount, when
    /// the profile doesn't say. Null when the profile says it has none.
    /// </summary>
    public static double? ConversionFor(Ovens.OvenProfile? oven) =>
        oven is null || oven.IsGeneric ? TypicalConversionC : oven.ConvectionConversionC;

    /// <summary>
    /// How much colder than bake convection has to be, as a share of the conversion, for the report to say it may be the
    /// conversion: 0.8, so 20 °F of a 25 °F conversion.
    /// </summary>
    public const double SuspectConversionShare = 0.8;

    /// <summary>The usual convection conversion, 25 °F.</summary>
    public const double TypicalConversionC = 25 / 1.8;

    public static readonly string[] ComparisonColumns = ["Set", "Bake", "Convection", "Convection − Bake", "Real difference?", "Swing bake / conv", "To temp bake / conv"];

    public IEnumerable<string[]> ComparisonRows() =>
        SessionSummary.Compare(results).Select(c => new[]
        {
            f.Setpoint(c.SetpointC),
            f.T(c.Bake.MeanC!.Value),
            f.T(c.Convection.MeanC!.Value),
            f.D(c.DeltaMeanC),
            c.Significant ? "Yes" : "No (within uncertainty)",
            $"{(c.Bake.SwingC is { } a ? f.Span(a) : "—")} / {(c.Convection.SwingC is { } b ? f.Span(b) : "—")}",
            $"{Minutes(c.Bake.TimeToSetpointMinutes)} / {Minutes(c.Convection.TimeToSetpointMinutes)}",
        });

    /// <summary>What was found about a mode, in sentences: its average error, how that changes with temperature, and its swing.</summary>
    /// <param name="Within">Its average error is within the tolerance.</param>
    /// <param name="Average">Without the mode's name in front: "runs 17.9 °F cold on average …".</param>
    public sealed record ModeFinding(OvenMode Mode, bool Within, string Average, string? Shape, string? Swing);

    public IEnumerable<ModeFinding> ModeFindings()
    {
        foreach (var s in SessionSummary.ByMode(results))
        {
            var dir = s.MeanOffsetC >= 0 ? "hot" : "cold";
            var average = $"runs {f.Span(s.MeanOffsetC)} {dir} on average over {s.Points} setpoint{(s.Points == 1 ? "" : "s")} (worst {f.Span(s.MaxAbsOffsetC)}).";
            string? shape = null, swing = null;
            if (s.GainPerDegree is not null && s.Points >= 2)
            {
                var spread = results.Where(r => r.Point.Mode == s.Mode && r.Metrics.OffsetC is not null).ToList();
                var lo = spread.MinBy(r => r.Point.SetpointC)!;
                var hi = spread.MaxBy(r => r.Point.SetpointC)!;
                var change = hi.Metrics.OffsetC!.Value - lo.Metrics.OffsetC!.Value;
                shape = Math.Abs(change) >= Math.Max(info.Options.PrecisionC * 2, 1.0)
                    ? $"The error {(change > 0 ? "grows" : "shrinks")} with temperature: {f.D(lo.Metrics.OffsetC!.Value)} at {f.Setpoint(lo.Point.SetpointC)}, {f.D(hi.Metrics.OffsetC!.Value)} at {f.Setpoint(hi.Point.SetpointC)}, so a single adjustment can't correct all of it."
                    : "The error is about the same at every setpoint, so the oven's thermostat adjustment can correct it.";
            }
            if (s.MeanSwingC is { } sw)
                swing = $"The thermostat swings {f.Span(sw)} peak to peak" + (s.MeanCycleMinutes is { } cm ? $", one cycle every {cm.ToString("F1", Inv)} min." : ".");
            yield return new ModeFinding(s.Mode, Math.Abs(s.MeanOffsetC) <= info.ToleranceC, average, shape, swing);
        }
    }

    /// <summary>Plain-language findings for each mode.</summary>
    public IEnumerable<string> Findings()
    {
        foreach (var m in ModeFindings())
            yield return $"{Temp.ModeName(m.Mode)}: {string.Join(" ", new[] { m.Average, m.Shape, m.Swing }.OfType<string>())}";

        foreach (var a in Advice())
            yield return AdviceHeadline(a) + " Details are under Best adjustment.";

        foreach (var c in SessionSummary.Compare(results))
        {
            yield return c.Significant
                ? $"At {f.Setpoint(c.SetpointC)}, convection is {f.Span(c.DeltaMeanC)} {(c.DeltaMeanC > 0 ? "hotter" : "cooler")} than bake."
                : $"At {f.Setpoint(c.SetpointC)}, bake and convection are the same within the measurement's uncertainty ({f.D(c.DeltaMeanC)}).";
        }

        if (ConversionFinding() is { } conversion) yield return conversion;
    }

    /// <summary>
    /// About the oven's convection conversion: the setpoints measured with it on, or, when no one confirmed it off, a
    /// convection that's colder than bake by much of the conversion, which may be the conversion. Null when neither.
    /// </summary>
    public string? ConversionFinding()
    {
        var name = info.Oven is { IsGeneric: false } o ? $"the {o.Name}'s" : "the oven's";
        var on = results.Where(r => r.Point.Mode == OvenMode.Convection && r.Point.ConversionOn).ToList();
        if (on.Count > 0)
        {
            var which = Words.And(on.Select(r => $"{f.Setpoint(r.Point.SetpointC)} (aiming at {f.Setpoint(r.Point.TargetC)})"));
            var one = on.Count == 1;
            return $"Convection {which} {(one ? "was" : "were")} measured with {name} convection conversion on, so {(one ? "its offset is" : "their offsets are")} against " +
                   $"what the oven was aiming at, not the setting. For a characterisation, turn the conversion off and measure {(one ? "it" : "them")} again.";
        }
        // A simulated oven has no conversion; and an oven that has none says so in its profile.
        if (info.Driver == Meter.SimulatedDriver.DriverName || ConversionFor(info.Oven) is not { } k) return null;
        var suspect = SessionSummary.Compare(results)
            .Where(c => c.Significant && c.DeltaMeanC <= -SuspectConversionShare * k)
            .Where(c => results.Any(r => r.Point.Mode == OvenMode.Convection && r.Point.ConversionC is null && AdjustmentAdvisor.SetpointKey(r.Point.SetpointC) == AdjustmentAdvisor.SetpointKey(c.SetpointC)))
            .ToList();
        if (suspect.Count == 0) return null;
        var where = Words.And(suspect.Select(c => f.Setpoint(c.SetpointC)));
        return $"Convection is much colder than bake at {where}, and no one confirmed {name} convection conversion was off for this run. If it was on, " +
               $"about {f.Span(k, 0)} of that is the conversion, not the oven. Check the setting, and if it was on, analyze the run again with " +
               "--conversion-was-on (giving the convection setpoints' numbers), or measure them again with it off.";
    }

    public AdjustmentOptions AdjustOptions => info.Adjust ?? AdjustmentOptions.For(info.Oven ?? Ovens.OvenProfiles.Default, info.Unit);

    /// <summary>
    /// Each measured setpoint, with the adjustment the oven had for it, at what the oven was aiming at (the setting, less
    /// any convection conversion that was on).
    /// </summary>
    public IReadOnlyList<AdjustPoint> AdjustPoints() =>
        results.Where(r => r.Metrics.OffsetC is not null)
            .Select(r => new AdjustPoint(r.Point.Mode, r.Point.TargetC, r.Metrics.OffsetC!.Value, r.Metrics.HalfWidthC,
                r.Point.AdjustmentC ?? info.AdjustmentC ?? 0))
            .ToList();

    public IReadOnlyList<AdjustmentAdvice> Advice() => AdjustmentAdvisor.Advise(AdjustPoints(), AdjustOptions, info.AdjustmentC);

    /// <summary>An adjustment setting as the oven shows it: whole degrees, signed, and plain 0.</summary>
    public string Adjustment(double c) => Math.Abs(f.DeltaToDisplay(c)) < 0.5 ? $"0 {f.Symbol}" : f.D(c, 0);

    /// <summary>What a recommendation is for: a mode, or both.</summary>
    public static string Scope(AdjustmentAdvice a) =>
        a.Mode is { } m ? Temp.ModeName(m) : "Bake and convection (one adjustment for both)";

    /// <summary>Whether a recommendation is to change the setting, rather than leave it.</summary>
    public bool ChangesAnything(AdjustmentAdvice a) => Math.Abs(f.DeltaToDisplay(a.ChangeC)) >= 0.5;

    public const string SetItTo = "Set it to", ChangeItBy = "Change it by";

    /// <summary>The recommendation at a glance: what to set the adjustment to, and what it is now.</summary>
    public IEnumerable<(string Label, string Value)> AdviceSummary(AdjustmentAdvice a)
    {
        if (!ChangesAnything(a))
            yield return ("Leave it", (a.CurrentC is { } c ? $"at {Adjustment(c)}; " : "as it is; ") + "no step would make the oven more accurate");
        else if (a.NewSettingC is { } set)
        {
            yield return (SetItTo, Adjustment(set));
            yield return ("It's now", Adjustment(a.CurrentC!.Value));
        }
        else
        {
            yield return (ChangeItBy, f.D(a.ChangeC, 0));
            yield return ("It's now", "not recorded");
        }
    }

    /// <summary>The steps to change the oven's adjustment, when its profile has them.</summary>
    public IReadOnlyList<string>? HowToAdjust() => info.Oven is { IsGeneric: false, HowToChange: { Count: > 0 } change } ? change : null;

    /// <summary>The recommendation in a sentence.</summary>
    public string AdviceHeadline(AdjustmentAdvice a)
    {
        var scope = Scope(a);
        if (!ChangesAnything(a))
            return $"{scope}: leave the thermostat adjustment as it is{(a.CurrentC is { } c ? $" ({Adjustment(c)})" : "")}; no step would make the oven more accurate.";
        return a.NewSettingC is { } set
            ? $"{scope}: set the oven's thermostat adjustment to {Adjustment(set)} (it's {Adjustment(a.CurrentC!.Value)} now)."
            : $"{scope}: change the oven's thermostat adjustment by {f.D(a.ChangeC, 0)}, from whatever it is set to now.";
    }

    /// <summary>Everything worth saying about a recommendation, after the headline.</summary>
    /// <param name="steps">With how to set it on the oven, in a line. The console lists the steps instead.</param>
    public IEnumerable<string> AdviceDetails(AdjustmentAdvice a, bool steps = true)
    {
        var o = a.Options;
        if (a.First is { } first)
        {
            string name = Temp.ModeName(first), lower = name.ToLowerInvariant();
            yield return o.FavourC is { } at
                ? $"This makes {lower} right at {f.Setpoint(at)}, the temperature you favour, since you put {lower} first."
                : o.Objective == AdjustObjective.Minimax
                    ? $"This keeps the worst of the {lower} setpoints as close to its setting as it can, since you put {lower} first."
                    : $"This makes {lower} as accurate as it can be across the setpoints measured, since you put {lower} first.";
            var worst = a.WorstAfterIn(first);
            yield return worst < AdjustmentAdvisor.WorthC
                ? $"Afterwards {lower} should be within {f.Span(worst)} of its settings, which is about the probe's own accuracy."
                : $"Afterwards the worst {lower} setpoint is still {f.Span(worst)} out, so the table below says what to set to make up for it.";
            var other = first == OvenMode.Bake ? OvenMode.Convection : OvenMode.Bake;
            if (a.Residuals.Any(r => r.Mode == other))
                yield return a.WorstAfterIn(other) < AdjustmentAdvisor.WorthC
                    ? $"{Temp.ModeName(other)} moves with it, and should be within {f.Span(a.WorstAfterIn(other))}."
                    : $"{Temp.ModeName(other)} moves with it, and ends up as much as {f.Span(a.WorstAfterIn(other))} out, so the table below says what to set for it.";
        }
        else
        {
            yield return o.FavourC is { } fav
                ? $"This makes the oven right at {f.Setpoint(fav)}, the temperature you favour."
                : o.Objective == AdjustObjective.Minimax
                    ? "This keeps the worst of the setpoints measured as close to its setting as it can."
                    : "This makes the overall error across the setpoints measured as small as it can.";
            yield return a.WorstAfterC < AdjustmentAdvisor.WorthC
                ? $"Afterwards every setpoint measured should be within {f.Span(a.WorstAfterC)} of its setting, which is about the probe's own accuracy."
                : $"Afterwards the worst setpoint is still {f.Span(a.WorstAfterC)} out, so the table below says what to set to make up for it.";
        }
        if (o is { SharedAcrossModes: true, PriorityMode: { } wanted } && a.Residuals.All(r => r.Mode != wanted))
            yield return $"You put {Temp.ModeName(wanted).ToLowerInvariant()} first, but it wasn't measured here, and this adjustment would move it too. Measure it before changing the adjustment.";
        if (a.GainMeasured)
            yield return $"Measured from runs at different adjustments: each degree of adjustment moves this oven {a.Gain.ToString("F2", Inv)} degrees" +
                         (a.GainHalfWidthC is { } hw ? $" (±{hw.ToString("F2", Inv)})." : ".");
        else if (!a.GainFromProfile && o.Model == AdjustModel.Gain && Math.Abs(a.Gain - 1) > 1e-6)
            yield return $"This assumes the adjustment is scaled by the oven's own error slope, so each degree moves it {a.Gain.ToString("F2", Inv)} degrees. That hasn't been measured; see docs/oven-control-model.md.";
        else if (a.GainFromProfile)
            yield return $"Using the gain measured on this oven before (saved in its profile): each degree of adjustment moves it {a.Gain.ToString("F2", Inv)} degrees.";
        else
            yield return "This assumes the adjustment moves the oven by the same amount at every setting. That hasn't been measured for this oven: after adjusting, run the same setpoints again and analyze both runs together (see docs/oven-control-model.md).";
        if (a.Clamped)
            yield return $"The oven's adjustment only goes to ±{f.Span(o.RangeC, 0)}, so this is its limit. An error this large is worth a service call: the oven's sensor may be faulty.";
        if (a.CurrentC is null && ChangesAnything(a))
            yield return "The run didn't record the oven's current adjustment. Give it with --adjustment and the app will say what to set it to.";
        if (a.Curved)
            yield return "The error bends with temperature rather than following a straight line, so where it matters, use the table of what to set.";
        if (steps && ChangesAnything(a) && HowToAdjust() is { } change)
            yield return $"To set it on the {info.Oven!.Name}: {string.Join(" ", change.Select((step, i) => $"{i + 1}. {step}"))}";
        if (a.TooFewSetpoints is { } why)
            yield return $"{why} Worth adding: {string.Join(", ", a.AddSetpointsC.Select(RoundedSetpoint))}.";
    }

    /// <summary>A setpoint to suggest, rounded to one people would set: 25 °F or 10 °C.</summary>
    string RoundedSetpoint(double c)
    {
        var step = info.Unit == TempUnit.Fahrenheit ? 25 : 10;
        return f.Setpoint(f.FromDisplay(Math.Round(f.ToDisplay(c) / step) * step));
    }

    public static readonly string[] ResidualColumns = ["Mode", "Set", "Now", "After adjusting", "±95 %", "Within tolerance?"];

    public IEnumerable<string[]> ResidualRows(AdjustmentAdvice a) => a.Residuals.Select(r =>
    {
        // The same judgement as the verdicts: without a ±95 %, an error within tolerance is only Borderline.
        var ok = SessionSummary.Judge(r.AfterC, r.HalfWidthC, info.ToleranceC) switch
        {
            Verdict.Accurate => "Yes",
            Verdict.OutOfTolerance => "No",
            _ => "Borderline",
        };
        return new[] { Temp.ModeName(r.Mode), f.Setpoint(r.SetpointC), f.D(r.NowC), f.D(r.AfterC), r.HalfWidthC is { } h ? f.Span(h) : "—", ok };
    });

    public static readonly string[] DialColumns = ["Mode", "For", "Set the oven to"];

    public IEnumerable<string[]> DialRows(AdjustmentAdvice a) => a.DialCorrections.Select(d => new[]
    {
        Temp.ModeName(d.Mode), f.Setpoint(d.WantC), $"{Math.Round(f.ToDisplay(d.SetC)).ToString("0", Inv)} {f.Symbol}",
    });

    /// <summary>What the tracking time came to, and what to allow next time.</summary>
    public IEnumerable<string> Durations()
    {
        // The setpoints that settled and met this analysis's precision: a re-analysis with a tighter --precision can
        // find a point the live run settled that hasn't met it, and its time says nothing about what's needed.
        var done = results.Where(r => r.Metrics is { Reason: CompletionReason.Converged, MetPrecision: true }).ToList();
        if (done.Count == 0) yield break;
        var first = done[0];
        var rest = done.Skip(1).Select(r => r.Metrics.TotalMinutes).ToList();
        yield return $"The first setpoint took {Minutes(first.Metrics.TotalMinutes)} ({Minutes(first.Metrics.SettleMinutes)} to settle, then {Minutes(first.Metrics.MeasureMinutes)} measuring).";
        if (rest.Count == 1)
            yield return $"The next setpoint took {Minutes(rest[0])}, since the oven was already hot.";
        else if (rest.Count > 1)
            yield return $"Later setpoints took {Minutes(rest.Min())} to {Minutes(rest.Max())} (median {Minutes(Stats.Median(rest))}), since the oven was already hot.";
        var cycles = done.Where(r => r.Metrics.Kind == UnitKind.Cycle).Select(r => r.Metrics.Units).ToList();
        if (cycles.Count > 0)
            yield return $"Each result needed {(cycles.Min() == cycles.Max() ? cycles.Min().ToString(Inv) : $"{cycles.Min()}–{cycles.Max()}")} full thermostat cycles to pin the mean to ±{f.Span(info.Options.PrecisionC)}; the app counts these as it goes, so the time adapts to your oven.";
    }

    public string Markdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Oven temperature accuracy");
        sb.AppendLine();
        var sittings = info.Sittings is { Count: > 1 } list
            ? $" in {list.Count} sittings ({string.Join(", ", list.Select(d => d.ToString("yyyy-MM-dd HH:mm", Inv)))})"
            : "";
        // Times as recorded (in the offset they were saved with), so the report reads the same on any PC.
        sb.AppendLine($"Run {info.Started.ToString("yyyy-MM-dd HH:mm", Inv)}{sittings} with {info.Meter} on {info.Location}. " +
                      $"A setpoint is accurate when its mean, including the ±95 % interval, is within ±{f.Span(info.ToleranceC)} of the setting.");
        sb.AppendLine();

        var findings = Findings().ToList();
        if (findings.Count > 0)
        {
            sb.AppendLine("## Findings");
            sb.AppendLine();
            foreach (var line in findings) sb.AppendLine($"- {line}");
            sb.AppendLine();
        }

        sb.AppendLine("## Each setpoint");
        sb.AppendLine();
        Table(sb, PointColumns, PointRows().Select(r => r.Cells));
        sb.AppendLine();
        // One paragraph: the notes on started-warm and after-reset setpoints follow on the same line.
        sb.Append("*Measured* is the time-weighted mean over whole thermostat cycles once the oven had settled; *±95 %* is how sure that mean is. " +
                      "*Swing* is the average peak-to-peak of a cycle and *Range* the lowest and highest readings while measuring. " +
                      "*To temp* is from pressing Start to first reaching the setting (or the thermostat first turning round, for an oven that runs cold); " +
                      "*First peak* is the first high point against the setting, which is the overshoot when it is positive.");
        if (results.Any(r => r.StartedWarm))
            sb.Append(" The setpoint marked *started warm* began with the oven still warm, not from cold, so its *To temp* and *First peak* " +
                      "aren't from cold. Its mean is as good as any.");
        if (results.Any(r => r.AfterReset))
            sb.Append(" Setpoints marked *after a reset* were measured after a break (the run was resumed, or the oven was left to cool first), " +
                      "so their *To temp* and *First peak* aren't comparable with the others. Their mean is.");
        sb.AppendLine();
        sb.AppendLine();

        var advice = Advice();
        if (advice.Count > 0)
        {
            sb.AppendLine("## Best adjustment");
            sb.AppendLine();
            foreach (var a in advice)
            {
                sb.AppendLine($"**{AdviceHeadline(a)}**");
                sb.AppendLine();
                foreach (var line in AdviceDetails(a)) sb.AppendLine($"- {line}");
                sb.AppendLine();
                Table(sb, ResidualColumns, ResidualRows(a));
                sb.AppendLine();
                var dial = DialRows(a).ToList();
                if (dial.Count > 0)
                {
                    sb.AppendLine("What to set after adjusting, where the adjustment alone leaves the oven 5 °F (3 °C) or more out:");
                    sb.AppendLine();
                    Table(sb, DialColumns, dial);
                    sb.AppendLine();
                }
            }
            sb.AppendLine("[Reading the results and adjusting the oven](https://github.com/TGoodhew/OvenTracker/blob/main/docs/adjusting-the-oven.md) explains how to enter the adjustment.");
            sb.AppendLine();
        }

        var preheat = results.Where(r => r.Metrics.PreheatSignalMinutes is not null).ToList();
        if (preheat.Count > 0)
        {
            sb.AppendLine("## Preheat signal");
            sb.AppendLine();
            Table(sb, ["Mode", "Set", "Signalled after", "Oven was at", "Against setting"], preheat.Select(r => new[]
            {
                Temp.ModeName(r.Point.Mode), f.Setpoint(r.Point.SetpointC), Minutes(r.Metrics.PreheatSignalMinutes),
                r.Metrics.PreheatSignalC is { } c ? f.T(c) : "—",
                r.Metrics.PreheatSignalC is { } c2 ? f.D(c2 - r.Point.SetpointC) : "—",
            }));
            sb.AppendLine();
        }

        var comparison = ComparisonRows().ToList();
        if (comparison.Count > 0)
        {
            sb.AppendLine("## Bake and convection");
            sb.AppendLine();
            Table(sb, ComparisonColumns, comparison);
            sb.AppendLine();
        }

        var durations = Durations().ToList();
        if (durations.Count > 0)
        {
            sb.AppendLine("## How long each setpoint needed");
            sb.AppendLine();
            foreach (var line in durations) sb.AppendLine($"- {line}");
            sb.AppendLine();
            Table(sb, ["Mode", "Set", "Settling", "Measuring", "Total", "Ended"], results.Select(r => new[]
            {
                Temp.ModeName(r.Point.Mode), f.Setpoint(r.Point.SetpointC), Minutes(r.Metrics.SettleMinutes),
                Minutes(r.Metrics.MeasureMinutes), Minutes(r.Metrics.TotalMinutes), ReasonText(r.Metrics),
            }));
            sb.AppendLine();
        }

        sb.AppendLine("## How far to trust it");
        sb.AppendLine();
        var top = results.Count > 0 ? results.Max(r => r.Point.SetpointC) : 200;
        sb.AppendLine($"- {SensorAccuracy(top)}");
        foreach (var line in Gaps()) sb.AppendLine($"- {line}");
        if (ProbeRange() is { } range) sb.AppendLine($"- {range}");
        sb.AppendLine("- The probe measures the air where you put it. Ovens are hotter near the elements and walls, so keep it in the centre for every run if you want to compare runs.");
        sb.AppendLine("- If your oven converts convection temperatures down automatically (often by 25 °F / 15 °C), the convection setting entered here should be the one the oven actually targets.");
        sb.AppendLine();
        sb.AppendLine($"Settings: precision ±{f.Span(info.Options.PrecisionC)}, at least {info.Options.MinCycles} cycles, up to {info.Options.MaxPointMinutes:F0} min per setpoint. " +
                      $"Oven's thermostat adjustment during the run: {(info.AdjustmentC is { } adj ? Adjustment(adj) : "not recorded")}. Raw data: `readings.csv`.");
        return sb.ToString();
    }

    /// <summary>
    /// How close the readings came to the probe's rated maximum, when it's known and they came within the
    /// oven's peak (25 °F) of it, or past it. Null otherwise.
    /// </summary>
    public string? ProbeRange()
    {
        if (info.Sensor?.MaxC is not { } max || results.Count == 0) return null;
        double? highest = null;
        foreach (var m in results.Select(r => r.Metrics))
        {
            var peak = m.OvershootC is { } os ? m.SetpointC + os : (double?)null;
            foreach (var v in new[] { m.MaxC, peak })
                if (v is { } x) highest = highest is { } h ? Math.Max(h, x) : x;
        }
        if (highest is not { } top || top < max - Commands.RunCommand.PeakAboveSetpointC) return null;
        return top > max
            ? $"The {info.Sensor.Name} is rated to {f.T(max, 0)}, but the readings reached {f.T(top, 0)}: those above its rating can't be trusted, and the probe may be damaged."
            : $"The {info.Sensor.Name} is rated to {f.T(max, 0)}; the readings reached {f.T(top, 0)}, close to that.";
    }

    /// <summary>A gap in the readings longer than this (a minute) is worth mentioning.</summary>
    public static readonly TimeSpan NotableGap = TimeSpan.FromMinutes(1);

    /// <summary>Setpoints whose readings have a long gap, e.g. while the meter was switched off.</summary>
    public IEnumerable<string> Gaps() =>
        results.Where(r => r.Metrics.LongestGapSeconds is { } g && g >= NotableGap.TotalSeconds)
            .Select(r => $"{Temp.ModeName(r.Point.Mode)} {f.Setpoint(r.Point.SetpointC)} has a {Minutes(r.Metrics.LongestGapSeconds!.Value / 60)} gap in its readings " +
                         "(the meter went quiet, perhaps its auto power-off). The cycle means across the gap are interpolated, so treat it with a little more care.");

    /// <summary>What the sensor and meter add to the statistical uncertainty, at the highest setpoint.</summary>
    public string SensorAccuracy(double topC)
    {
        const string start = "The ±95 % column is the statistical uncertainty only. ";
        const string end = "An offset smaller than these may be the probe, not the oven.";
        if (info.Sensor is not { } s)
            return start + "The probe and the meter each add their own error, given in their data sheets. " + end;
        var limit = s.LimitFraction == 0
            ? $"±{f.Span(s.LimitC)}"
            : s.LimitsAdd
            ? $"±{f.Span(s.LimitC)} plus {(s.LimitFraction * 100).ToString("0.###", Inv)} % of the temperature"
            : $"the greater of ±{f.Span(s.LimitC)} and ±{(s.LimitFraction * 100).ToString("0.###", Inv)} % of the temperature";
        return start + $"The probe itself adds its own: {(s.IsGenericType ? $"a standard-grade {s.Name}" : $"the {s.Name}")} is good to {limit}, ±{f.Span(s.ToleranceC(topC))} at {f.Setpoint(topC)}, " +
               "and the meter's own accuracy (in its data sheet) adds to that. " + end;
    }

    static void Table(StringBuilder sb,IReadOnlyList<string> headers, IEnumerable<string[]> rows)
    {
        sb.AppendLine("| " + string.Join(" | ", headers) + " |");
        sb.AppendLine("|" + string.Concat(headers.Select(_ => " --- |")));
        foreach (var r in rows) sb.AppendLine("| " + string.Join(" | ", r.Select(c => c.Replace("|", "\\|"))) + " |");
    }
}

/// <summary>Lists in words.</summary>
public static class Words
{
    /// <summary>"a", "a and b", "a, b and c".</summary>
    public static string And(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Concat(list) : $"{string.Join(", ", list[..^1])} and {list[^1]}";
    }
}
