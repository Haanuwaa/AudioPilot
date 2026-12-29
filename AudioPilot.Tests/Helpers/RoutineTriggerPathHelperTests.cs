using AudioPilot.Localization;

namespace AudioPilot.Tests.Helpers;

public sealed class RoutineTriggerPathHelperTests
{
    [Fact]
    public void DisplayNameLocalizesFallbacksAndKeepsLiteralApplicationNamesAndDefaultEnglish()
    {
        var spanish = new LocalizationService("es");
        Assert.Equal("Aplicación", RoutineTriggerPathHelper.GetTriggerDisplayName(null, spanish));
        Assert.Equal("Aplicación empaquetada", RoutineTriggerPathHelper.GetTriggerDisplayName("._123!App", spanish));
        Assert.Equal("Application", RoutineTriggerPathHelper.GetTriggerDisplayName(null));
        Assert.Equal("Packaged app", RoutineTriggerPathHelper.GetTriggerDisplayName("._123!App"));
        Assert.Equal("Application", RoutineTriggerPathHelper.GetTriggerDisplayName(@"C:\Apps\Application.exe", spanish));
        Assert.Equal("Example Player", RoutineTriggerPathHelper.GetTriggerDisplayName("Example.Player_123!App", spanish));
    }

    [Theory]
    [InlineData(@"C:\Applications\50% app#1.exe", @"C:\Applications\50% app#1.exe")]
    [InlineData("\"C:\\Applications\\Example.exe\"", @"C:\Applications\Example.exe")]
    [InlineData("C:/Applications/Example.exe", @"C:\Applications\Example.exe")]
    [InlineData(@"C:\Applications\..\Example.exe", @"C:\Example.exe")]
    [InlineData("//server/share/Example.exe", @"\\server\share\Example.exe")]
    [InlineData(@"\\?\C:\Applications\Example.exe", @"\\?\C:\Applications\Example.exe")]
    [InlineData(@"\\?\UNC\server\share\Example.exe", @"\\?\UNC\server\share\Example.exe")]
    [InlineData("file:///C:/Applications/Example%20App.exe", @"C:\Applications\Example App.exe")]
    public void NormalizeExecutablePath_PreservesWindowsPathAndFileUriSemantics(string path, string expected)
    {
        Assert.Equal(expected, RoutineTriggerPathHelper.NormalizeExecutablePath(path));
        Assert.True(RoutineTriggerPathHelper.IsExecutableProcessMatch(path, expected));
    }

    [Fact]
    public void NormalizeExecutablePath_FileUri_ReturnsLocalWindowsPath()
    {
        string normalized = RoutineTriggerPathHelper.NormalizeExecutablePath("file:///C:/Apps/Spotify/Spotify.exe");

        Assert.Equal(@"C:\Apps\Spotify\Spotify.exe", normalized);
    }

    [Fact]
    public void IsExecutablePathMatch_TreatsFileUriAndNativePathAsEquivalent()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutablePathMatch(
            "file:///C:/Apps/Spotify/Spotify.exe",
            @"C:\Apps\Spotify\Spotify.exe");

        Assert.True(matches);
    }

    [Fact]
    public void IsExecutableProcessMatch_MatchesSteamWebHelperUnderSteamInstall()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutableProcessMatch(
            @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe",
            @"C:\Program Files (x86)\Steam\steam.exe",
            "steamwebhelper");

        Assert.True(matches);
    }

    [Fact]
    public void IsExecutableProcessMatch_DoesNotMatchSteamWebHelperOutsideSteamInstall()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutableProcessMatch(
            @"C:\Temp\Steam\bin\cef\cef.win7x64\steamwebhelper.exe",
            @"C:\Program Files (x86)\Steam\steam.exe",
            "steamwebhelper");

        Assert.False(matches);
    }

    [Fact]
    public void IsExecutableProcessMatch_MatchesSquirrelVersionedAppExe()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutableProcessMatch(
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9236\Discord.exe",
            @"C:\Users\ExampleUser\AppData\Local\Discord\Update.exe",
            "Discord");

        Assert.True(matches);
    }

    [Fact]
    public void IsExecutableProcessMatch_DoesNotMatchDifferentSquirrelAppExe()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutableProcessMatch(
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9236\Slack.exe",
            @"C:\Users\ExampleUser\AppData\Local\Discord\Update.exe",
            "Slack");

        Assert.False(matches);
    }

    [Fact]
    public void IsExecutableProcessMatch_UsesExecutableNameBeforeProvidedProcessName()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutableProcessMatch(
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9236\Slack.exe",
            @"C:\Users\ExampleUser\AppData\Local\Discord\Update.exe",
            "Discord");

        Assert.False(matches);
    }

    [Fact]
    public void IsExecutableProcessMatch_DoesNotMatchSquirrelAppOutsideLauncherRoot()
    {
        bool matches = RoutineTriggerPathHelper.IsExecutableProcessMatch(
            @"C:\Users\ExampleUser\AppData\Local\OtherApp\app-1.0.9236\Discord.exe",
            @"C:\Users\ExampleUser\AppData\Local\Discord\Update.exe",
            "Discord");

        Assert.False(matches);
    }

    [Fact]
    public void TryExtractWindowsAppsPackageFamilyName_ReturnsPackageFamilyName()
    {
        bool extracted = RoutineTriggerPathHelper.TryExtractWindowsAppsPackageFamilyName(
            @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2512.29.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe",
            out string packageFamilyName);

        Assert.True(extracted);
        Assert.Equal("Microsoft.WindowsNotepad_8wekyb3d8bbwe", packageFamilyName);
    }

    [Fact]
    public void IsPackagedAppExecutablePathMatch_MatchesWindowsAppsPackageFamily()
    {
        bool matches = RoutineTriggerPathHelper.IsPackagedAppExecutablePathMatch(
            "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
            @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2512.29.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe");

        Assert.True(matches);
    }

    [Fact]
    public void LooksLikePackagedAppId_RejectsMalformedIdsAndPreservesExclamationPaths()
    {
        Assert.False(RoutineTriggerPathHelper.LooksLikePackagedAppId("!"));
        Assert.False(RoutineTriggerPathHelper.LooksLikePackagedAppId("!App"));
        Assert.False(RoutineTriggerPathHelper.LooksLikePackagedAppId("Family!"));
        Assert.False(RoutineTriggerPathHelper.LooksLikePackagedAppId(@"foo\bar!baz"));
        Assert.False(RoutineTriggerPathHelper.LooksLikePackagedAppId("file:///C:/!Games/game.exe"));
        Assert.False(RoutineTriggerPathHelper.LooksLikePackagedAppId(@"%SystemRoot%\!Games\game.exe"));

        Assert.Equal(@"C:\!Games\game.exe", RoutineTriggerPathHelper.NormalizeTriggerTarget("file:///C:/!Games/game.exe"));
        Assert.True(RoutineTriggerPathHelper.LooksLikePackagedAppId("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"));
    }

    [Theory]
    [InlineData(@"C:\.\game.exe")]
    [InlineData(@"C:\..\game.exe")]
    [InlineData(@"C:\\game.exe")]
    [InlineData(@"C:\foo.\game.exe")]
    [InlineData(@"C:\foo\bar.\game.exe")]
    [InlineData(@"C:\dir\CON.a.exe")]
    [InlineData(@"C:\dir\CONIN$.exe")]
    public void NormalizeExecutablePath_MatchesPathGetFullPathForEdgeCasePaths(string rawPath)
    {
        Assert.Equal(Path.GetFullPath(rawPath), RoutineTriggerPathHelper.NormalizeExecutablePath(rawPath));
    }
}
