namespace Watchtower.Guardrails.Tests;

internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    public static string Eng(string file) => Path.Combine(Root, "eng", file);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Watchtower.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (Watchtower.slnx).");
    }
}
