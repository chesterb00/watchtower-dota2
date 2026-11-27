namespace Watchtower.Core.Configuration;

/// <summary>
/// Where Watchtower keeps its files. Installed mode uses %APPDATA% (config) and %LOCALAPPDATA% (cache, logs).
/// Portable mode is enabled by a <c>portable.txt</c> file next to the executable and keeps everything in <c>.\data\</c>.
/// </summary>
public sealed class AppPaths
{
    public const string PortableMarkerFileName = "portable.txt";
    public const string SettingsFileName = "settings.json";

    public AppPaths(string configDirectory, string cacheDirectory, string logDirectory, bool isPortable)
    {
        ConfigDirectory = configDirectory;
        CacheDirectory = cacheDirectory;
        LogDirectory = logDirectory;
        IsPortable = isPortable;
    }

    public string ConfigDirectory { get; }

    public string CacheDirectory { get; }

    public string LogDirectory { get; }

    public bool IsPortable { get; }

    public string SettingsFile => Path.Combine(ConfigDirectory, SettingsFileName);

    public static AppPaths Resolve(string? baseDirectory = null, string? roamingRoot = null, string? localRoot = null)
    {
        baseDirectory ??= AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(baseDirectory, PortableMarkerFileName)))
        {
            var data = Path.Combine(baseDirectory, "data");
            return new AppPaths(Path.Combine(data, "config"), Path.Combine(data, "cache"), Path.Combine(data, "logs"), isPortable: true);
        }

        roamingRoot ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        localRoot ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var local = Path.Combine(localRoot, AppInfo.Name);
        return new AppPaths(Path.Combine(roamingRoot, AppInfo.Name), Path.Combine(local, "cache"), Path.Combine(local, "logs"), isPortable: false);
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
