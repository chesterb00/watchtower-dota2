using System.Text.RegularExpressions;

namespace Watchtower.Guardrails.Tests;

/// <summary>
/// Draft capture copies the composed desktop only (like a screenshot tool), never a window's device
/// context: every GetDC call passes 0 (the screen), window DCs and PrintWindow are denylisted, and only
/// ScreenCapture.cs uses the GDI copy functions.
/// </summary>
public sealed partial class ScreenCaptureGuardTests
{
    private static readonly string InteropDirectory = Path.Combine(RepoPaths.Root, "src", "Watchtower.Interop");

    [Fact]
    public void GetDC_is_only_ever_called_for_the_screen()
    {
        var calls = SourceFiles()
            .SelectMany(file => GetDcCall().Matches(File.ReadAllText(file)).Select(m => (File: Path.GetFileName(file), Argument: m.Groups[1].Value.Trim())))
            .ToList();

        Assert.NotEmpty(calls);
        Assert.All(calls, call => Assert.True(call.Argument == "0", $"{call.File}: GetDC({call.Argument}) must be GetDC(0)"));
    }

    [Fact]
    public void Only_ScreenCapture_uses_the_GDI_copy()
    {
        var users = SourceFiles()
            .Where(file => !file.EndsWith("NativeMethods.cs", StringComparison.Ordinal))
            .Where(file => GdiCopy().IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Equal(["ScreenCapture.cs"], users);
    }

    [Theory]
    [InlineData("PrintWindow")]
    [InlineData("GetWindowDC")]
    [InlineData("GetDCEx")]
    public void Window_capture_apis_are_denylisted(string entryPoint) =>
        Assert.NotNull(Watchtower.FairPlay.NativeApiRules.GetForbiddenReason(entryPoint));

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(InteropDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"NativeMethods\.GetDC\(([^)]*)\)")]
    private static partial Regex GetDcCall();

    [GeneratedRegex(@"NativeMethods\.(BitBlt|GetDC|CreateDIBSection|CreateCompatibleDC)\(")]
    private static partial Regex GdiCopy();
}
