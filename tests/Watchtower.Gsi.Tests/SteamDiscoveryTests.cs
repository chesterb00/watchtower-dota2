using Watchtower.Gsi.Steam;

namespace Watchtower.Gsi.Tests;

public sealed class SteamDiscoveryTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Vdf_parser_handles_nesting_escapes_comments_bare_tokens_and_conditionals()
    {
        var root = VdfParser.Parse("""
            // comment
            "libraryfolders"
            {
                "0"
                {
                    "path"     "C:\\Program Files (x86)\\Steam"
                    "label"    "say \"hi\""
                    bare       value  [$WIN32]
                    "apps" { "570" "123" }
                }
            }
            """);

        var library = root.Child("libraryfolders")!.Child("0")!;
        Assert.Equal(@"C:\Program Files (x86)\Steam", library.Value("path"));
        Assert.Equal("say \"hi\"", library.Value("label"));
        Assert.Equal("value", library.Value("bare"));
        Assert.Equal("123", library.Child("APPS")!.Value("570"));
    }

    [Theory]
    [InlineData("\"a\" {")]
    [InlineData("}")]
    [InlineData("\"a\" \"unterminated")]
    public void Vdf_parser_rejects_malformed_input(string text) =>
        Assert.Throws<FormatException>(() => VdfParser.Parse(text));

    [Fact]
    public void Finds_dota_in_a_secondary_library_using_the_app_manifest_install_dir()
    {
        var steam = _dir.Combine("Steam");
        var library = _dir.Combine("Games", "SteamLibrary");
        _dir.WriteFile(@"Steam\steamapps\libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{steam.Replace(@"\", @"\\")}}" "apps" { "228980" "1" } }
                "1" { "path" "{{library.Replace(@"\", @"\\")}}" "apps" { "570" "1" } }
            }
            """);
        _dir.WriteFile(@"Games\SteamLibrary\steamapps\appmanifest_570.acf", """
            "AppState" { "appid" "570" "installdir" "dota 2 beta" }
            """);
        Directory.CreateDirectory(_dir.Combine(@"Games\SteamLibrary\steamapps\common\dota 2 beta\game\dota\cfg"));

        var install = new SteamLocator(new FakeRoots(steam)).FindDota();

        Assert.NotNull(install);
        Assert.Equal(_dir.Combine(@"Games\SteamLibrary\steamapps\common\dota 2 beta"), install.RootDirectory, ignoreCase: true);
        Assert.EndsWith(@"game\dota\cfg\gamestate_integration", install.GsiDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Returns_null_when_dota_is_not_installed()
    {
        Directory.CreateDirectory(_dir.Combine("Steam", "steamapps"));

        Assert.Null(new SteamLocator(new FakeRoots(_dir.Combine("Steam"), _dir.Combine("missing"))).FindDota());
    }

    [Fact]
    public void Override_accepts_the_install_root_or_its_game_dota_folder()
    {
        var root = _dir.Combine("dota 2 beta");
        Directory.CreateDirectory(Path.Combine(root, "game", "dota", "cfg"));
        var locator = new SteamLocator(new FakeRoots());

        Assert.Equal(root, locator.FindDota(root)!.RootDirectory, ignoreCase: true);
        Assert.Equal(root, locator.FindDota(Path.Combine(root, "game", "dota") + "\\")!.RootDirectory, ignoreCase: true);
        Assert.Null(locator.FindDota(_dir.Combine("nope")));
    }

    [Theory]
    [InlineData("1", "0", "0", DotaDisplayMode.ExclusiveFullscreen)]
    [InlineData("1", "1", "0", DotaDisplayMode.Borderless)]
    [InlineData("0", null, "1", DotaDisplayMode.Borderless)]
    [InlineData("0", "0", "0", DotaDisplayMode.Windowed)]
    [InlineData(null, null, null, DotaDisplayMode.Unknown)]
    public void Display_mode_interpretation(string? fullscreen, string? coop, string? noBorder, DotaDisplayMode expected) =>
        Assert.Equal(expected, DisplayModeReader.Interpret(fullscreen, coop, noBorder));

    [Fact]
    public void Display_mode_uses_the_newest_per_user_video_settings()
    {
        var install = new DotaInstallation(_dir.Combine("dota 2 beta"));
        var steam = _dir.Combine("Steam");
        var old = _dir.WriteFile(@"Steam\userdata\111\570\local\cfg\video.txt", VideoTxt(fullscreen: "1", noBorder: "0"));
        var current = _dir.WriteFile(@"Steam\userdata\222\570\local\cfg\video.txt", VideoTxt(fullscreen: "0", noBorder: "1"));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-10));
        File.SetLastWriteTimeUtc(current, DateTime.UtcNow);

        var mode = DisplayModeReader.Read(install, [steam]);

        Assert.Equal(DotaDisplayMode.Borderless, mode.Mode);
        Assert.Contains("3840x2160", mode.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("222", mode.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Display_mode_falls_back_to_the_game_folder_and_then_unknown()
    {
        var install = new DotaInstallation(_dir.Combine("dota 2 beta"));
        Assert.Equal(DotaDisplayMode.Unknown, DisplayModeReader.Read(install, [_dir.Combine("Steam")]).Mode);

        _dir.WriteFile(@"dota 2 beta\game\dota\cfg\video.txt", VideoTxt(fullscreen: "1", noBorder: "0"));
        Assert.Equal(DotaDisplayMode.ExclusiveFullscreen, DisplayModeReader.Read(install, []).Mode);
    }

    private static string VideoTxt(string fullscreen, string noBorder) => $$"""
        "config"
        {
            "setting.defaultres"        "3840"
            "setting.defaultresheight"  "2160"
            "setting.fullscreen"        "{{fullscreen}}"
            "setting.coop_fullscreen"   "0"
            "setting.nowindowborder"    "{{noBorder}}"
        }
        """;

    private sealed class FakeRoots(params string[] roots) : ISteamRootProvider
    {
        public IEnumerable<string> GetSteamRoots() => roots;
    }
}
