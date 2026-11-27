using System.Reflection;

namespace Watchtower.Core;

public static class AppInfo
{
    public const string Name = "Watchtower";

    /// <summary>Semantic version without the source-revision suffix (e.g. "0.0.1").</summary>
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";
}
