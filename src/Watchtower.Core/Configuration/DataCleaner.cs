namespace Watchtower.Core.Configuration;

/// <summary>
/// Deletes Watchtower's own data folders (settings, timers, logs, cache) for an uninstall. It only ever
/// deletes folders it can prove are Watchtower's: <c>%APPDATA%\Watchtower</c> and <c>%LOCALAPPDATA%\Watchtower</c>
/// (folder name "Watchtower"), or the <c>data</c> folder next to a portable exe that has <c>portable.txt</c>.
/// </summary>
public static class DataCleaner
{
    /// <summary>The folders an uninstall removes, for these paths. Never anything else.</summary>
    public static IReadOnlyList<string> DataRoots(AppPaths paths)
    {
        if (paths.IsPortable)
        {
            var data = Path.GetDirectoryName(Path.GetFullPath(paths.ConfigDirectory));
            var exeFolder = data is null ? null : Path.GetDirectoryName(data);
            return data is not null && exeFolder is not null
                && string.Equals(Path.GetFileName(data), "data", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(exeFolder, AppPaths.PortableMarkerFileName))
                ? [data]
                : [];
        }

        var roots = new List<string>();
        foreach (var candidate in new[] { paths.ConfigDirectory, Path.GetDirectoryName(Path.GetFullPath(paths.CacheDirectory)) })
        {
            if (candidate is not null
                && string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(candidate)), AppInfo.Name, StringComparison.OrdinalIgnoreCase)
                && !roots.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(Path.GetFullPath(candidate));
            }
        }

        return roots;
    }

    /// <summary>Deletes the data roots; returns what could not be deleted (e.g. a file still open).</summary>
    public static IReadOnlyList<string> Delete(AppPaths paths)
    {
        var problems = new List<string>();
        foreach (var root in DataRoots(paths))
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{root}: {ex.Message}");
            }
        }

        return problems;
    }

    /// <summary>The native DLLs the single-file exe carries (WPF's native code); a folder holding only these is a runtime copy.</summary>
    private static readonly HashSet<string> RuntimeFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "D3DCompiler_47_cor3.dll", "PenImc_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "wpfgfx_cor3.dll",
    };

    /// <summary>
    /// The .NET host unpacks the native DLLs inside the single-file exe to <c>%TEMP%\.net\&lt;exe name&gt;\&lt;build id&gt;</c>
    /// (about 8 MB per version) and never deletes them. This deletes every such copy that no running
    /// Watchtower uses: a copy in use has its DLLs locked and is left alone, so the running exe's own copy
    /// stays. Only folders that hold nothing but those runtime DLLs are touched. Returns what failed.
    /// </summary>
    public static IReadOnlyList<string> DeleteRuntimeCopies(string exeName, string? tempDirectory = null)
    {
        var problems = new List<string>();
        var root = Path.Combine(tempDirectory ?? Path.GetTempPath(), ".net", exeName);
        if (string.IsNullOrWhiteSpace(exeName) || exeName is "." or ".." || exeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !Directory.Exists(root))
        {
            return problems;
        }

        foreach (var copy in Directory.EnumerateDirectories(root))
        {
            try
            {
                var files = Directory.GetFiles(copy);
                if (files.Length == 0 || Directory.EnumerateDirectories(copy).Any()
                    || !files.All(f => RuntimeFiles.Contains(Path.GetFileName(f))) || files.Any(IsInUse))
                {
                    continue;
                }

                Directory.Delete(copy, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{copy}: {ex.Message}");
            }
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(root).Any())
            {
                Directory.Delete(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return problems;
    }

    // A DLL that a process has loaded cannot be opened for writing.
    private static bool IsInUse(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
