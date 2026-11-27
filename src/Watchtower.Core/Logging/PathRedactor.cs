namespace Watchtower.Core.Logging;

/// <summary>Replaces the user-profile prefix of a path with <c>%USERPROFILE%</c> so logs carry no user name.</summary>
public static class PathRedactor
{
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');

    public static string Redact(string path) => Redact(path, Profile);

    internal static string Redact(string path, string profile)
    {
        if (string.IsNullOrEmpty(profile) || !path.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        var rest = path[profile.Length..];
        return rest.Length == 0 || rest[0] is '\\' or '/' ? "%USERPROFILE%" + rest : path;
    }
}
