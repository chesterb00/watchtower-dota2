using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Watchtower.Core.Logging;

namespace Watchtower.Gsi.Steam;

/// <summary>Candidate Steam installation folders, most likely first.</summary>
public interface ISteamRootProvider
{
    IEnumerable<string> GetSteamRoots();
}

/// <summary>Reads Steam's install path from the registry (read-only), then falls back to the default folder.</summary>
public sealed class RegistrySteamRootProvider : ISteamRootProvider
{
    public IEnumerable<string> GetSteamRoots()
    {
        var candidates = new List<string?>
        {
            ReadValue(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            ReadValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            ReadValue(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
        };

        return candidates
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!.Replace('/', '\\'));
    }

    private static string? ReadValue(RegistryKey hive, string subKey, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey, writable: false);
            return key?.GetValue(name) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>
/// Finds the Dota 2 install by reading Steam's own library index (steamapps/libraryfolders.vdf) and
/// Dota's app manifest (appmanifest_570.acf). Everything here is a read-only file or registry query.
/// </summary>
public sealed class SteamLocator(ISteamRootProvider roots, ILogger<SteamLocator>? logger = null)
{
    public const string DotaAppId = "570";
    public const string DefaultInstallDir = "dota 2 beta";

    private readonly ILogger _logger = logger ?? NullLogger<SteamLocator>.Instance;

    /// <summary>Steam installation folders that exist on this machine.</summary>
    public IReadOnlyList<string> ExistingSteamRoots() =>
        roots.GetSteamRoots().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public DotaInstallation? FindDota(string? overridePath = null)
    {
        if (overridePath is not null)
        {
            var manual = DotaInstallation.TryFromPath(overridePath);
            if (manual is null)
            {
                _logger.LogWarning("gsi.dotaPathOverride does not point to a Dota 2 folder: {Path}", PathRedactor.Redact(overridePath));
            }

            return manual;
        }

        foreach (var library in Libraries())
        {
            var installDir = ReadInstallDir(library) ?? DefaultInstallDir;
            var install = DotaInstallation.TryFromPath(Path.Combine(library, "steamapps", "common", installDir));
            if (install is not null)
            {
                return install;
            }
        }

        return null;
    }

    /// <summary>Steam library folders, libraries that list app 570 first.</summary>
    internal IEnumerable<string> Libraries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var withDota = new List<string>();
        var others = new List<string>();

        foreach (var steamRoot in roots.GetSteamRoots())
        {
            if (!Directory.Exists(steamRoot))
            {
                continue;
            }

            AddLibrary(steamRoot, containsDota: false);
            var index = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(index))
            {
                continue;
            }

            try
            {
                var libraryFolders = VdfParser.Parse(File.ReadAllText(index)).Child("libraryfolders");
                foreach (var entry in libraryFolders?.Children.Values ?? Enumerable.Empty<VdfNode>())
                {
                    if (entry.Value("path") is { } path)
                    {
                        AddLibrary(path, entry.Child("apps")?.Values.ContainsKey(DotaAppId) == true);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                _logger.LogWarning(ex, "Could not read Steam library index {Path}", PathRedactor.Redact(index));
            }
        }

        return withDota.Concat(others);

        void AddLibrary(string path, bool containsDota)
        {
            var normalized = path.Replace('/', '\\').TrimEnd('\\');
            if (!seen.Add(normalized))
            {
                if (containsDota && others.Remove(normalized))
                {
                    withDota.Add(normalized);
                }

                return;
            }

            (containsDota ? withDota : others).Add(normalized);
        }
    }

    private static string? ReadInstallDir(string library)
    {
        var manifest = Path.Combine(library, "steamapps", $"appmanifest_{DotaAppId}.acf");
        try
        {
            return File.Exists(manifest) ? VdfParser.Parse(File.ReadAllText(manifest)).Child("AppState")?.Value("installdir") : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }
}
