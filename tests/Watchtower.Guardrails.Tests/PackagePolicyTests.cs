using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Watchtower.Guardrails.Tests;

/// <summary>Direct packages must be allowlisted; the restored graph must contain no forbidden libraries.</summary>
public sealed partial class PackagePolicyTests
{
    /// <summary>Injection, hooking, process-memory, packet-capture and input-automation libraries.</summary>
    private static readonly Regex[] ForbiddenPackages =
    [
        ForbiddenPattern(),
    ];

    [Fact]
    public void Central_package_versions_are_all_allowlisted()
    {
        var allowlist = ReadAllowlist();
        var declared = XDocument.Load(Path.Combine(RepoPaths.Root, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToList();

        Assert.NotEmpty(declared);
        Assert.All(declared, id => Assert.Contains(id, allowlist));
    }

    [Fact]
    public void Project_files_use_central_versions_and_allowlisted_packages_only()
    {
        var allowlist = ReadAllowlist();
        var problems = new List<string>();
        foreach (var project in ProjectFiles())
        {
            foreach (var reference in XDocument.Load(project).Descendants("PackageReference"))
            {
                var id = (string?)reference.Attribute("Include") ?? "?";
                var name = Path.GetFileName(project);
                if (reference.Attribute("Version") is not null || reference.Attribute("VersionOverride") is not null)
                {
                    problems.Add($"{name}: {id} pins a version outside Directory.Packages.props");
                }

                if (!allowlist.Contains(id))
                {
                    problems.Add($"{name}: {id} is not on eng/PackageAllowlist.txt");
                }
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void Restored_dependency_graph_contains_no_forbidden_libraries()
    {
        var assetFiles = ProjectFiles()
            .Select(p => Path.Combine(Path.GetDirectoryName(p)!, "obj", "project.assets.json"))
            .Where(File.Exists)
            .ToList();
        Assert.NotEmpty(assetFiles);

        var hits = new List<string>();
        foreach (var assets in assetFiles)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(assets));
            foreach (var library in json.RootElement.GetProperty("libraries").EnumerateObject())
            {
                var id = library.Name.Split('/')[0];
                if (ForbiddenPackages.Any(rx => rx.IsMatch(id)))
                {
                    hits.Add($"{Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(assets)))}: {library.Name}");
                }
            }
        }

        Assert.Empty(hits);
    }

    [Theory]
    [InlineData("SharpPcap", true)]
    [InlineData("PacketDotNet", true)]
    [InlineData("WinDivertSharp", true)]
    [InlineData("EasyHook", true)]
    [InlineData("Reloaded.Injector", true)]
    [InlineData("Memory.dll.x64", true)]
    [InlineData("InputSimulatorCore", true)]
    [InlineData("H.InputSimulator", true)]
    [InlineData("NAudio", false)]
    [InlineData("Vortice.Direct3D11", false)]
    [InlineData("Microsoft.Extensions.Logging", false)]
    public void Forbidden_pattern_matches_known_libraries(string id, bool forbidden) =>
        Assert.Equal(forbidden, ForbiddenPackages.Any(rx => rx.IsMatch(id)));

    private static HashSet<string> ReadAllowlist() =>
        File.ReadLines(RepoPaths.Eng("PackageAllowlist.txt"))
            .Select(line => line.Split('#')[0].Trim())
            .Where(line => line.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> ProjectFiles() =>
        new[] { "src", "tests", "tools", "eng" }
            .Select(dir => Path.Combine(RepoPaths.Root, dir))
            .Where(Directory.Exists)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.csproj", SearchOption.AllDirectories))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}Guardrail.Probes{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(
        @"^(SharpPcap|PacketDotNet|Pcap|.*WinDivert|EasyHook|MinHook|.*Detours|Reloaded\.(Injector|Hooks|Memory)|Memory\.dll|ProcessMemory|Squalr|Binarysharp|.*InputSimulator|WindowsInput|Interceptor|AutoIt|Nefarius\.ViGEm|DeviceIoControl)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenPattern();
}
