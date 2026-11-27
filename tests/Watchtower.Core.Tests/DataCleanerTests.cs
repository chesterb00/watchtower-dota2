using Watchtower.Core.Configuration;

namespace Watchtower.Core.Tests;

public sealed class DataCleanerTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Installed_mode_removes_exactly_the_two_Watchtower_folders()
    {
        var roaming = _dir.Combine("Roaming");
        var local = _dir.Combine("Local");
        var paths = AppPaths.Resolve(_dir.Combine("exe"), roaming, local);
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, "{}");
        Directory.CreateDirectory(Path.Combine(roaming, "SomeOtherApp"));
        Directory.CreateDirectory(Path.Combine(local, "SomeOtherApp"));

        var roots = DataCleaner.DataRoots(paths);
        var problems = DataCleaner.Delete(paths);

        Assert.Equal([Path.Combine(roaming, "Watchtower"), Path.Combine(local, "Watchtower")], roots);
        Assert.Empty(problems);
        Assert.False(Directory.Exists(Path.Combine(roaming, "Watchtower")));
        Assert.False(Directory.Exists(Path.Combine(local, "Watchtower")));
        Assert.True(Directory.Exists(Path.Combine(roaming, "SomeOtherApp")));
        Assert.True(Directory.Exists(Path.Combine(local, "SomeOtherApp")));
    }

    [Fact]
    public void Portable_mode_removes_the_data_folder_and_keeps_the_exe_folder()
    {
        var exe = _dir.Combine("Watchtower portable");
        Directory.CreateDirectory(exe);
        File.WriteAllText(Path.Combine(exe, AppPaths.PortableMarkerFileName), string.Empty);
        File.WriteAllText(Path.Combine(exe, "Watchtower.exe"), "stub");
        var paths = AppPaths.Resolve(exe);
        paths.EnsureCreated();

        DataCleaner.Delete(paths);

        Assert.False(Directory.Exists(Path.Combine(exe, "data")));
        Assert.True(File.Exists(Path.Combine(exe, "Watchtower.exe")));
        Assert.True(File.Exists(Path.Combine(exe, AppPaths.PortableMarkerFileName)));
    }

    [Fact]
    public void Folders_that_are_not_provably_Watchtowers_are_never_deleted()
    {
        var notOurs = new AppPaths(_dir.Combine("Documents"), _dir.Combine("Games", "cache"), _dir.Combine("Games", "logs"), isPortable: false);
        var portableWithoutMarker = new AppPaths(_dir.Combine("x", "data", "config"), _dir.Combine("x", "data", "cache"), _dir.Combine("x", "data", "logs"), isPortable: true);
        Directory.CreateDirectory(_dir.Combine("Documents"));
        Directory.CreateDirectory(_dir.Combine("Games", "cache"));

        Assert.Empty(DataCleaner.DataRoots(notOurs));
        Assert.Empty(DataCleaner.DataRoots(portableWithoutMarker));
        DataCleaner.Delete(notOurs);
        Assert.True(Directory.Exists(_dir.Combine("Documents")));
        Assert.True(Directory.Exists(_dir.Combine("Games", "cache")));
    }

    [Fact]
    public void Runtime_copies_not_in_use_are_deleted_and_the_one_in_use_and_foreign_folders_are_kept()
    {
        var temp = _dir.Combine("Temp");
        var root = Path.Combine(temp, ".net", "Watchtower");
        string Copy(string name, params string[] files)
        {
            var folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(folder, file), "dll");
            }

            return folder;
        }

        var old = Copy("old-build", "wpfgfx_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll", "D3DCompiler_47_cor3.dll");
        var inUse = Copy("current-build", "wpfgfx_cor3.dll", "D3DCompiler_47_cor3.dll");
        var foreign = Copy("not-a-runtime-copy", "wpfgfx_cor3.dll", "notes.txt");
        var otherApp = Path.Combine(temp, ".net", "OtherApp", "build");
        Directory.CreateDirectory(otherApp);
        File.WriteAllText(Path.Combine(otherApp, "wpfgfx_cor3.dll"), "dll");

        // A loaded DLL: readable by others, never writable.
        using (new FileStream(Path.Combine(inUse, "wpfgfx_cor3.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var problems = DataCleaner.DeleteRuntimeCopies("Watchtower", temp);
            Assert.Empty(problems);
        }

        Assert.False(Directory.Exists(old));
        Assert.True(File.Exists(Path.Combine(inUse, "D3DCompiler_47_cor3.dll")), "a copy in use is left whole");
        Assert.True(Directory.Exists(foreign));
        Assert.True(Directory.Exists(otherApp));

        DataCleaner.DeleteRuntimeCopies("Watchtower", temp);
        Assert.False(Directory.Exists(inUse), "deleted once it is no longer in use");
        Assert.True(Directory.Exists(foreign));

        Directory.Delete(foreign, recursive: true);
        DataCleaner.DeleteRuntimeCopies("Watchtower", temp);
        Assert.False(Directory.Exists(root), "the empty app folder goes too");
        Assert.True(Directory.Exists(Path.Combine(temp, ".net")));
        Assert.Empty(DataCleaner.DeleteRuntimeCopies("..", temp));
        Assert.Empty(DataCleaner.DeleteRuntimeCopies("Missing", temp));
    }

    [Fact]
    public void A_locked_file_is_reported_not_thrown()
    {
        var paths = AppPaths.Resolve(_dir.Combine("exe"), _dir.Combine("Roaming"), _dir.Combine("Local"));
        paths.EnsureCreated();
        using var locked = new FileStream(Path.Combine(paths.LogDirectory, "watchtower.log"), FileMode.Create, FileAccess.Write, FileShare.None);

        var problems = DataCleaner.Delete(paths);

        Assert.Single(problems);
        Assert.False(Directory.Exists(paths.ConfigDirectory));
    }
}
