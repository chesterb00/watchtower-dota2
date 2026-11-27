using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Watchtower.FairPlay;

namespace Watchtower.Guardrails.Tests;

/// <summary>
/// Second, independent layer behind the WT analyzer: reads the compiled metadata of every Watchtower
/// assembly (without loading it) and checks every native import against the same rules.
/// </summary>
public sealed class NativeImportPolicyTests
{
    private static readonly string[] ExpectedAssemblies =
    [
        "Watchtower.dll", "Watchtower.Core.dll", "Watchtower.Interop.dll", "Watchtower.Gsi.dll", "Watchtower.Timers.dll",
        "Watchtower.Audio.dll", "Watchtower.Draft.Data.dll", "Watchtower.Draft.Scoring.dll", "Watchtower.Draft.Vision.dll",
    ];

    [Fact]
    public void Scan_covers_every_product_assembly()
    {
        var found = ProductAssemblies().Select(path => Path.GetFileName(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.All(ExpectedAssemblies, name => Assert.Contains(name, found));
    }

    [Fact]
    public void Native_imports_are_only_in_Interop_allowlisted_and_never_forbidden()
    {
        var allowlist = NativeApiRules.ParseAllowlist(File.ReadAllText(RepoPaths.Eng(NativeApiRules.AllowlistFileName)));
        var violations = new List<string>();

        foreach (var file in ProductAssemblies())
        {
            foreach (var (assembly, module, entryPoint) in NativeImports(file))
            {
                var key = NativeApiRules.Key(module, entryPoint);
                if (NativeApiRules.GetForbiddenReason(entryPoint) is { } reason)
                {
                    violations.Add($"{assembly}: {key} is forbidden ({reason})");
                }
                else if (assembly != NativeApiRules.InteropAssemblyName)
                {
                    violations.Add($"{assembly}: {key} is declared outside {NativeApiRules.InteropAssemblyName}");
                }
                else if (!allowlist.Contains(key))
                {
                    violations.Add($"{assembly}: {key} is not on eng/{NativeApiRules.AllowlistFileName}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Allowlist_contains_no_forbidden_entry_points()
    {
        var entries = NativeApiRules.ParseAllowlist(File.ReadAllText(RepoPaths.Eng(NativeApiRules.AllowlistFileName)));

        Assert.DoesNotContain(entries, key => NativeApiRules.GetForbiddenReason(key[(key.IndexOf('!') + 1)..]) is not null);
    }

    private static IEnumerable<string> ProductAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Watchtower*.dll")
            .Where(path => !Path.GetFileName(path).Contains(".Tests", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<(string Assembly, string Module, string EntryPoint)> NativeImports(string file)
    {
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var assembly = md.GetString(md.GetAssemblyDefinition().Name);
        var results = new List<(string, string, string)>();
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0)
            {
                continue;
            }

            var import = method.GetImport();
            var module = import.Module.IsNil ? string.Empty : md.GetString(md.GetModuleReference(import.Module).Name);
            var entryPoint = import.Name.IsNil ? md.GetString(method.Name) : md.GetString(import.Name);
            results.Add((assembly, module, entryPoint));
        }

        return results;
    }
}
