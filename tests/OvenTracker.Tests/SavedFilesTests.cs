using OvenTracker.Commands;
using Spectre.Console;
using Spectre.Console.Testing;

namespace OvenTracker.Tests;

/// <summary>The end of a run: each saved file's full path, as a link a terminal can open.</summary>
public class SavedFilesTests
{
    [Fact]
    public void APathWithASpaceBecomesAFileUri()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("file:///C:/Users/Me/Documents/OvenTracker/2026-12-14%201706/report.md",
            RunCommand.FileUri(@"C:\Users\Me\Documents\OvenTracker\2026-12-14 1706\report.md"));
    }

    [Fact]
    public void EachSavedFileIsOnALineOfItsOwnWithItsFullPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OvenTracker Saved", "2026-12-14 1706");
        var console = new TestConsole();
        console.Profile.Width = 300;
        console.MarkupLine(RunCommand.SavedFilesMarkup(dir));
        var lines = console.Lines.ToList();
        Assert.Equal($"Saved to {Path.GetFullPath(dir)}:", lines[0].TrimEnd());
        Assert.Equal(["report.md", "results.json", "readings.csv"], lines.Skip(1).Take(3).Select(l => Path.GetFileName(l.Trim())));
        foreach (var line in lines.Skip(1).Take(3)) Assert.Equal(Path.GetFullPath(dir), Path.GetDirectoryName(line.Trim()));
    }

    [Fact]
    public void ATerminalThatShowsLinksGetsAHyperlinkToTheUri()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OvenTracker Saved", "2026-12-14 1706");
        var console = new TestConsole().EmitAnsiSequences();
        console.Profile.Capabilities.Links = true;
        console.Profile.Width = 300;
        console.MarkupLine(RunCommand.SavedFilesMarkup(dir));
        // OSC 8: ESC ] 8 ; params ; URI, then the text shown.
        Assert.Contains($";{RunCommand.FileUri(Path.Combine(dir, "report.md"))}\u001b\\", console.Output);
    }

    [Fact]
    public void EachLinkGoesToItsFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OvenTracker Saved", "2026-12-14 1706");
        var markup = RunCommand.SavedFilesMarkup(dir);
        foreach (var name in RunCommand.SavedFiles)
            Assert.Contains($"[link={RunCommand.FileUri(Path.Combine(dir, name))}]", markup);
        Assert.DoesNotContain(" 1706/", string.Join("", RunCommand.SavedFiles.Select(n => RunCommand.FileUri(Path.Combine(dir, n)))));
    }
}
