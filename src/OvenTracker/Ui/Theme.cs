using System.Text.RegularExpressions;
using OvenTracker.Ovens;
using OvenTracker.Session;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace OvenTracker.Ui;

/// <summary>
/// What each colour means, the same on every screen. Bake is orange and convection purple; cyan is something to press or
/// type; green, yellow and red are good, take care and bad; grey is background. Colour only ever repeats what the words
/// say, so nothing is lost without it (NO_COLOR, a file, or eyes that don't tell them apart).
/// </summary>
public static partial class Theme
{
    /// <summary>The mode's colour, as markup names it.</summary>
    public static string ColorOf(OvenMode mode) => mode == OvenMode.Bake ? "orange1" : "mediumpurple1";

    /// <summary>The mode's colour, for borders and large text.</summary>
    public static Color BorderOf(OvenMode mode) => mode == OvenMode.Bake ? Color.Orange1 : Color.MediumPurple1;

    /// <summary>Text about one mode (its name, unless given), in its colour. Plain text in, markup out.</summary>
    public static string Mode(OvenMode mode, string? text = null) => $"[bold {ColorOf(mode)}]{Markup.Escape(text ?? Temp.ModeName(mode))}[/]";

    /// <summary>A table cell that holds a mode's name, in that mode's colour; any other text in bold.</summary>
    public static string ModeCell(string name) =>
        name == Temp.ModeName(OvenMode.Bake) ? Mode(OvenMode.Bake) : name == Temp.ModeName(OvenMode.Convection) ? Mode(OvenMode.Convection) : $"[bold]{Markup.Escape(name)}[/]";

    /// <summary>A key to press.</summary>
    public static string Key(string key) => $"[bold cyan]{Markup.Escape(key)}[/]";

    /// <summary>Text with any verdict in it (Accurate, Borderline, Out of tolerance) in the verdict's colour. Plain text in, markup out.</summary>
    public static string Verdicts(string text) => VerdictWords().Replace(Markup.Escape(text),
        m => $"[{(m.Value switch { "Accurate" => "green", "Borderline" => "yellow", _ => "red" })}]{m.Value}[/]");

    [GeneratedRegex("Accurate|Borderline|Out of tolerance")]
    private static partial Regex VerdictWords();
}

/// <summary>An oven's steps for doing something, from its profile: a title, then one numbered line each.</summary>
public sealed record StepList(string Title, IReadOnlyList<string> Steps)
{
    /// <summary>The steps, or null when the profile has none or stands for every oven.</summary>
    public static StepList? For(OvenProfile oven, IReadOnlyList<string>? steps, string title) =>
        steps is { Count: > 0 } && !oven.IsGeneric ? new(title, steps) : null;

    public IRenderable Render() =>
        new Rows(new Markup($"[bold]{Markup.Escape(Title)}[/]"), ConsoleReport.PairGrid(Steps.Select((s, i) => ($"[orange1]{i + 1}.[/]", Markup.Escape(s)))));
}
