using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Watchtower.FairPlay;

namespace Watchtower.FairPlay.Analyzers.Tests;

public sealed class PInvokeGuardAnalyzerTests
{
    private const string Interop = NativeApiRules.InteropAssemblyName;
    private const string Allowlist = """
        # comment line
        user32!GetForegroundWindow   # allowed for tests
        USER32.DLL!RegisterHotKey
        kernel32!ReadProcessMemory   # listing a forbidden API must have no effect
        """;

    [Fact]
    public async Task Allowlisted_call_in_interop_assembly_is_accepted()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static class N { [DllImport("user32.dll")] public static extern nint GetForegroundWindow(); }
            """,
            Interop);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Module_name_is_normalized_case_and_extension()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static class N { [DllImport("User32")] public static extern bool RegisterHotKey(nint h, int id, uint m, uint k); }
            """,
            Interop);

        Assert.Empty(ids);
    }

    [Fact]
    public async Task Call_missing_from_allowlist_is_WT0001()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static class N { [DllImport("user32.dll")] public static extern bool MessageBeep(uint type); }
            """,
            Interop);

        Assert.Equal(new[] { "WT0001" }, ids);
    }

    [Fact]
    public async Task Allowlisted_call_outside_interop_assembly_is_WT0002()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static class N { [DllImport("user32.dll")] public static extern nint GetForegroundWindow(); }
            """,
            "Watchtower.App");

        Assert.Equal(new[] { "WT0002" }, ids);
    }

    [Theory]
    [InlineData("kernel32", "ReadProcessMemory")]
    [InlineData("kernel32", "OpenProcess")]
    [InlineData("ntdll", "NtReadVirtualMemory")]
    [InlineData("kernel32", "CreateRemoteThread")]
    [InlineData("user32", "SetWindowsHookExW")]
    [InlineData("user32", "SendInput")]
    [InlineData("user32", "PostMessageW")]
    [InlineData("kernel32", "LoadLibraryW")]
    [InlineData("totally-not-kernel32", "WriteProcessMemory")]
    public async Task Forbidden_call_is_WT0003_even_in_interop_and_even_if_allowlisted(string module, string entryPoint)
    {
        var ids = await AnalyzeAsync(
            $$"""
            using System.Runtime.InteropServices;
            static class N { [DllImport("{{module}}", EntryPoint = "{{entryPoint}}")] public static extern int Bad(); }
            """,
            Interop);

        Assert.Equal(new[] { "WT0003" }, ids);
    }

    [Fact]
    public async Task LibraryImport_declarations_are_checked()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static partial class N { [LibraryImport("user32.dll", EntryPoint = "SendInput")] public static partial uint Send(uint n, nint p, int s); }
            """,
            Interop);

        Assert.Contains("WT0003", ids);
    }

    [Fact]
    public async Task Extern_local_functions_are_checked()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static class N
            {
                public static void M()
                {
                    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(nint p, nint a, byte[] b, nint s, out nint r);
                    ReadProcessMemory(0, 0, new byte[1], 1, out _);
                }
            }
            """,
            Interop);

        Assert.Contains("WT0003", ids);
    }

    [Fact]
    public async Task Missing_allowlist_fails_closed_with_WT0004()
    {
        var ids = await AnalyzeAsync(
            """
            using System.Runtime.InteropServices;
            static class N { [DllImport("user32.dll")] public static extern nint GetForegroundWindow(); }
            """,
            Interop,
            allowlist: null);

        Assert.Equal(new[] { "WT0004" }, ids);
    }

    [Fact]
    public async Task Ordinary_methods_produce_no_diagnostics()
    {
        var ids = await AnalyzeAsync("static class N { public static int Add(int a, int b) => a + b; }", "Watchtower.App");

        Assert.Empty(ids);
    }

    [Theory]
    [InlineData("SendInput", true)]
    [InlineData("SetWindowsHookExA", true)]
    [InlineData("sendmessagew", true)]
    [InlineData("RegisterHotKey", false)]
    [InlineData("SetWindowPos", false)]
    [InlineData("W", false)]
    [InlineData("", false)]
    public void Forbidden_rules_match_with_and_without_ansi_unicode_suffix(string entryPoint, bool forbidden) =>
        Assert.Equal(forbidden, NativeApiRules.GetForbiddenReason(entryPoint) is not null);

    private static async Task<string[]> AnalyzeAsync(string source, string assemblyName, string? allowlist = Allowlist)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), cancellationToken: TestContext.Current.CancellationToken)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        var additionalFiles = allowlist is null
            ? ImmutableArray<AdditionalText>.Empty
            : ImmutableArray.Create<AdditionalText>(new InMemoryText("eng/" + NativeApiRules.AllowlistFileName, allowlist));
        var diagnostics = await compilation
            .WithAnalyzers([new PInvokeGuardAnalyzer()], new AnalyzerOptions(additionalFiles))
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        return diagnostics.Select(d => d.Id).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text, Encoding.UTF8);
    }
}
