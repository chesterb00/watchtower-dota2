using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Watchtower.FairPlay;

/// <summary>
/// Compile-time fair-play guard for native calls. Every <c>[DllImport]</c> / <c>[LibraryImport]</c>
/// (including extern local functions and source-generated stubs) must be declared in Watchtower.Interop,
/// must be on eng/PInvokeAllowlist.txt, and must not be on the hard denylist in <see cref="NativeApiRules"/>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PInvokeGuardAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "FairPlay";

    internal static readonly DiagnosticDescriptor NotAllowlisted = new(
        "WT0001",
        "Native call is not on the fair-play allowlist",
        "P/Invoke '{0}' is not listed in eng/PInvokeAllowlist.txt. Add it only after a fair-play review (docs/FAIR_PLAY.md).",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OutsideInterop = new(
        "WT0002",
        "Native call declared outside the Interop project",
        "P/Invoke '{0}' is declared in assembly '{1}'. Native calls may only be declared in Watchtower.Interop.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor Forbidden = new(
        "WT0003",
        "Native call is permanently forbidden",
        "P/Invoke '{0}' is permanently forbidden ({1}). See docs/FAIR_PLAY.md.",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor MissingAllowlist = new(
        "WT0004",
        "P/Invoke allowlist is missing",
        "eng/PInvokeAllowlist.txt is not passed to the compiler, so P/Invoke '{0}' is rejected (fail closed)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private const string LibraryImportAttributeName = "System.Runtime.InteropServices.LibraryImportAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(NotAllowlisted, OutsideInterop, Forbidden, MissingAllowlist);

    public override void Initialize(AnalysisContext context)
    {
        // Analyze generated code too: source-generated LibraryImport stubs contain the real DllImport.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var allowlist = LoadAllowlist(start.Options.AdditionalFiles, start.CancellationToken);
            var assemblyName = start.Compilation.AssemblyName ?? string.Empty;

            start.RegisterSymbolAction(
                c => Check(c.ReportDiagnostic, (IMethodSymbol)c.Symbol, allowlist, assemblyName),
                SymbolKind.Method);

            // Extern local functions are not member symbols, so the symbol action above never sees them.
            start.RegisterSyntaxNodeAction(
                c =>
                {
                    if (c.SemanticModel.GetDeclaredSymbol(c.Node, c.CancellationToken) is IMethodSymbol local)
                    {
                        Check(c.ReportDiagnostic, local, allowlist, assemblyName);
                    }
                },
                SyntaxKind.LocalFunctionStatement);
        });
    }

    private static void Check(Action<Diagnostic> report, IMethodSymbol method, HashSet<string>? allowlist, string assemblyName)
    {
        if (!TryGetImport(method, out var module, out var entryPoint))
        {
            return;
        }

        var location = method.Locations.FirstOrDefault() ?? Location.None;
        var display = NativeApiRules.Key(module, entryPoint);

        var forbiddenReason = NativeApiRules.GetForbiddenReason(entryPoint);
        if (forbiddenReason is not null)
        {
            report(Diagnostic.Create(Forbidden, location, display, forbiddenReason));
            return;
        }

        if (!string.Equals(assemblyName, NativeApiRules.InteropAssemblyName, StringComparison.Ordinal))
        {
            report(Diagnostic.Create(OutsideInterop, location, display, assemblyName));
        }

        if (allowlist is null)
        {
            report(Diagnostic.Create(MissingAllowlist, location, display));
        }
        else if (!allowlist.Contains(display))
        {
            report(Diagnostic.Create(NotAllowlisted, location, display));
        }
    }

    private static bool TryGetImport(IMethodSymbol method, out string module, out string entryPoint)
    {
        var dllImport = method.GetDllImportData();
        if (dllImport is not null)
        {
            module = dllImport.ModuleName ?? string.Empty;
            entryPoint = string.IsNullOrEmpty(dllImport.EntryPointName) ? method.Name : dllImport.EntryPointName!;
            return true;
        }

        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != LibraryImportAttributeName)
            {
                continue;
            }

            module = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string ?? string.Empty : string.Empty;
            entryPoint = method.Name;
            foreach (var named in attribute.NamedArguments)
            {
                if (named.Key == "EntryPoint" && named.Value.Value is string explicitEntryPoint && explicitEntryPoint.Length > 0)
                {
                    entryPoint = explicitEntryPoint;
                }
            }

            return true;
        }

        module = string.Empty;
        entryPoint = string.Empty;
        return false;
    }

    private static HashSet<string>? LoadAllowlist(ImmutableArray<AdditionalText> files, CancellationToken cancellationToken)
    {
        foreach (var file in files)
        {
            if (!string.Equals(Path.GetFileName(file.Path), NativeApiRules.AllowlistFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = file.GetText(cancellationToken);
            return text is null ? null : NativeApiRules.ParseAllowlist(text.ToString());
        }

        return null;
    }
}
