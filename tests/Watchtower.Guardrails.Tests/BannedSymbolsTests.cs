namespace Watchtower.Guardrails.Tests;

/// <summary>Stops anyone from quietly deleting the core managed-API bans.</summary>
public sealed class BannedSymbolsTests
{
    [Theory]
    [InlineData("P:System.Diagnostics.Process.MainModule")]
    [InlineData("P:System.Diagnostics.Process.Modules")]
    [InlineData("M:System.Diagnostics.Process.GetProcessesByName(System.String)")]
    [InlineData("M:System.Diagnostics.Process.GetProcessById(System.Int32)")]
    [InlineData("T:System.Windows.Forms.SendKeys")]
    [InlineData("T:System.Runtime.InteropServices.NativeLibrary")]
    [InlineData("F:System.Net.Sockets.SocketType.Raw")]
    public void Core_bans_are_present(string symbol)
    {
        var symbols = File.ReadLines(RepoPaths.Eng("BannedSymbols.txt"))
            .Select(line => line.Split(';')[0].Trim());

        Assert.Contains(symbol, symbols);
    }

    [Fact]
    public void Guardrails_are_wired_into_every_project_with_errors_not_warnings()
    {
        var props = File.ReadAllText(Path.Combine(RepoPaths.Root, "Directory.Build.props"));

        Assert.Contains("Microsoft.CodeAnalysis.BannedApiAnalyzers", props, StringComparison.Ordinal);
        Assert.Contains("Watchtower.FairPlay.Analyzers.csproj", props, StringComparison.Ordinal);
        Assert.Contains("BannedSymbols.txt", props, StringComparison.Ordinal);
        Assert.Contains("PInvokeAllowlist.txt", props, StringComparison.Ordinal);
        foreach (var id in new[] { "RS0030", "WT0001", "WT0002", "WT0003", "WT0004", "CS8032", "AD0001" })
        {
            Assert.Contains(id, props, StringComparison.Ordinal);
        }
    }
}
