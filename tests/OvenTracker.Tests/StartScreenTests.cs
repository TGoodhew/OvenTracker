using OvenTracker.Analysis;
using OvenTracker.Ovens;
using OvenTracker.Session;
using OvenTracker.Ui;
using Spectre.Console;
using Spectre.Console.Testing;

namespace OvenTracker.Tests;

/// <summary>The screen before a run, and what the colours mean. The text is checked against testdata/screens, as the Python app's is.</summary>
[Collection(nameof(ConsoleCollection))]
public class StartScreenTests
{
    static double T(double f) => (f - 32) / 1.8;
    static readonly UnitFormatter F = new(TempUnit.Fahrenheit);
    static readonly OvenProfile Ge = OvenProfiles.Find("ge-phs925", Path.Combine(Path.GetTempPath(), "none"))!;

    static string Show(int width, Action write, bool ansi = false)
    {
        var console = new TestConsole().Width(width);
        if (ansi) console.EmitAnsiSequences().Colors(ColorSystem.TrueColor);
        var before = AnsiConsole.Console;
        AnsiConsole.Console = console;
        try { write(); }
        finally { AnsiConsole.Console = before; }
        return string.Join("\n", console.Output.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd())).TrimEnd() + "\n";
    }

    static StartScreen Screen(bool? conversion, string? status = null) => new(F,
        [(new TestPoint(1, OvenMode.Bake, T(350)), status), (new TestPoint(2, OvenMode.Convection, T(350)), status is null ? null : "to do")],
        status is null ? null : "a run: 1 of 2 setpoints done.", Alternates: true, Adjustment: "−18 °F", Priority: OvenMode.Bake,
        new AnalysisOptions { PrecisionC = 2 / 1.8 }, HottestC: T(350), StartScreen.ConversionNote(Ge, conversion, F));

    static string Expected(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(dir, "testdata", "screens"))) dir = Path.GetDirectoryName(dir)!;
        return File.ReadAllText(Path.Combine(dir, "testdata", "screens", name)).Replace("\r\n", "\n");
    }

    [Theory]
    [InlineData("start-80.txt", 80)]
    [InlineData("start-120.txt", 120)]
    public void TheStartScreenIsAsExpected(string file, int width)
    {
        var shown = Show(width, () =>
        {
            Screen(null).Write();
            StartScreen.Warm(F, T(128), T(80), null, T(70));
        });
        Assert.Equal(Expected(file), shown);
    }

    [Fact]
    public void ItDoesntSayHowToTurnOffAConversionThatIsOff()
    {
        var off = Show(100, () => Screen(false).Write());
        Assert.Contains("Off (--conversion off)", off);
        Assert.DoesNotContain("CON OFF", off);
        Assert.Contains("25 °F below each setting", Show(100, () => Screen(true).Write()));
        Assert.Contains("If your oven lowers convection settings by itself (often by 25 °F)", StartScreen.ConversionNote(OvenProfiles.Default, null, F).Text);
    }

    [Fact]
    public void ResumingShowsWhatIsDone()
    {
        var shown = Show(100, () => Screen(false, "[green]done[/]").Write());
        Assert.Contains("Carrying on a run: 1 of 2 setpoints done.", shown);
        Assert.Contains("done", shown);
        Assert.Contains("to do", shown);
    }

    [Fact]
    public void TheWordsAreTheSameWithoutColour()
    {
        Assert.Equal("[bold orange1]Bake[/]", Theme.Mode(OvenMode.Bake));
        Assert.Equal("[bold mediumpurple1]Convection 350 °F[/]", Theme.Mode(OvenMode.Convection, "Convection 350 °F"));
        Assert.Equal("Bake 350 °F is done: [[x]] +20.0 °F, [red]Out of tolerance[/].", Theme.Verdicts("Bake 350 °F is done: [x] +20.0 °F, Out of tolerance."));
        var coloured = Show(100, () => Screen(null).Write(), ansi: true);
        Assert.Contains("\u001b[", coloured);
        var stripped = System.Text.RegularExpressions.Regex.Replace(coloured, "\u001b\\[[0-9;]*m", "");
        Assert.Equal(Show(100, () => Screen(null).Write()), string.Join("\n", stripped.Split('\n').Select(l => l.TrimEnd())));
    }
}
