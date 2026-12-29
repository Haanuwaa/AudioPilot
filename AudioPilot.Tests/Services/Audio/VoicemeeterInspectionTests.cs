using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Audio;

internal static class VoicemeeterFixtures
{
    internal static VoicemeeterEndpoint[] Endpoints =>
    [
        new("v", true, "VAIO"), new("aux", true, "AUX"), new("third", true, "VAIO3"),
        new("b1", false, "B1"), new("b2", false, "B2"), new("b3", false, "B3"),
        new("extra", false, "A1"),
    ];

    internal static VoicemeeterMatrix Banana =>
        new("Banana", [new(1, false, false, ["B1"]), new(2, false, false, []), new(3, false, false, []),
            new(4, false, false, ["A1", "B1"]), new(5, false, false, ["A1", "B2"])],
            [new("A1", false, true, false), new("A2", false, true, false), new("A3", false, true, false),
             new("B1", false, true, false), new("B2", false, true, false)]);

    internal static DeviceRoutingSnapshot Windows(bool output)
    {
        CycleDevice[] devices = [.. Endpoints.Where(e => e.Output == output).Select(e =>
            new CycleDevice { Id = e.Id, Name = "Voicemeeter " + (output
                ? e.Port switch { "AUX" => "AUX Input", "VAIO3" => "VAIO3 Input", _ => "Input" }
                : "Out " + e.Port) })];
        RoutingApp[] apps = output
            ? [new(new(1, 123, "Game"), [new("V", true, 80, false), new("v", true, 80, false)]),
                new(new(2, 222, "Spotify"), [new("v", true, 45, false)]), new(new(3, 333, "Browser"), [new("v", false, 30, true)]),
                new(new(4, 444, "Discord"), [new("aux", true, 90, false)])]
            : [new(new(5, 555, "OBS Studio"), [new("b1", true)])];
        return new(output, devices, [], apps, true);
    }

    internal static VoicemeeterReport Inspect() => VoicemeeterInspection.Compose(Banana, Endpoints, Windows(true));
}

public sealed class VoicemeeterInspectionTests
{
    [Fact]
    public void ReverseLookupDistinguishesAssignmentFromActivePlayback()
    {
        var report = VoicemeeterFixtures.Inspect();
        Assert.True(report.SessionsComplete);
        var returns = report.For(VoicemeeterFixtures.Windows(false));
        var b1 = Assert.Single(returns, r => r.Port == "B1");
        Assert.Equal([1, 4], b1.Sources.Select(s => s.Strip.Number));
        Assert.Empty(b1.Sources[0].Applications);
        Assert.Equal(["Game", "Spotify"], b1.Sources[1].Applications.Select(a => a.Name));
        var b2 = Assert.Single(returns, r => r.Port == "B2");
        Assert.Equal("Discord", Assert.Single(Assert.Single(b2.Sources).Applications).Name);
        Assert.Equal(VoicemeeterMapping.OutsideEdition, returns.Single(r => r.Port == "B3").Mapping);
        Assert.Equal(VoicemeeterMapping.Unknown, returns.Single(r => r.Port == "A1").Mapping);
    }

    [Fact]
    public void AppUsesOnlyActiveIdsAndMatchingDirectionNeverDefaultOrSavedRoute()
    {
        var report = VoicemeeterFixtures.Inspect();
        var snapshot = VoicemeeterFixtures.Windows(true);
        var app = new ApplicationRoutingCheck(new(1, 123, "Game"), true, snapshot.Devices,
            [new(NAudio.CoreAudioApi.Role.Console, "aux", new(true, false, "third"))], ["V"], true);
        var route = Assert.Single(report.For(app));
        Assert.Equal(["A1", "B1"], route.Buses.Select(b => b.Id));
        Assert.Empty(report.For(app with { ActiveIds = [] }));
        Assert.Empty(report.For(app with { Output = false }));
        Assert.Empty(report.For(app with { Process = app.Process with { Started = 999 } }));
        Assert.Empty(report.For(app with { ActiveIds = ["aux"] }));
        Assert.Equal(VoicemeeterMapping.OutsideEdition, Assert.Single(report.For(app with { ActiveIds = ["third"] })).Mapping);
    }

    [Fact]
    public void PartialPlaybackScanStillRequiresTheSameLiveProcessOnTheSelectedStrip()
    {
        var windows = VoicemeeterFixtures.Windows(true) with { Complete = false };
        var app = new ApplicationRoutingCheck(windows.Applications[0].Process, true, windows.Devices, [], ["v"], true);
        var report = VoicemeeterInspection.Compose(VoicemeeterFixtures.Banana, VoicemeeterFixtures.Endpoints, windows);
        Assert.False(report.SessionsComplete);
        Assert.Equal("VAIO", Assert.Single(report.For(app)).Port);
        Assert.Empty(report.For(app with { Process = app.Process with { Started = 999 } }));
        Assert.Empty(report.For(app with { ActiveIds = ["aux"] }));

        // Missing an unrelated port also makes the overall inventory partial.
        var noAux = VoicemeeterInspection.Compose(VoicemeeterFixtures.Banana,
            [.. VoicemeeterFixtures.Endpoints.Where(e => e.Port != "AUX")], VoicemeeterFixtures.Windows(true));
        Assert.False(noAux.SessionsComplete);
        Assert.Empty(noAux.For(app with { Process = windows.Applications[2].Process })); // Idle session
        var unavailable = VoicemeeterInspection.Compose(VoicemeeterFixtures.Banana, VoicemeeterFixtures.Endpoints, null);
        Assert.Empty(unavailable.For(app));
        Assert.NotEmpty(unavailable.For(windows));
    }

    [Fact]
    public void NeverAttributeAmbiguousOrMissingPlaybackPorts()
    {
        var report = VoicemeeterInspection.Compose(VoicemeeterFixtures.Banana,
            [.. VoicemeeterFixtures.Endpoints, new("duplicate", true, "VAIO")], VoicemeeterFixtures.Windows(true));
        Assert.False(report.SessionsComplete);
        Assert.All(report.Routes.Where(r => r.Port == "VAIO"), r => Assert.Equal(VoicemeeterMapping.Unknown, r.Mapping));
        Assert.All(report.Routes.Single(r => r.Port == "B1").Sources, s => Assert.Empty(s.Applications));
        var incomplete = VoicemeeterInspection.Compose(VoicemeeterFixtures.Banana, VoicemeeterFixtures.Endpoints, null);
        Assert.False(incomplete.SessionsComplete);
        Assert.Equal(2, incomplete.Routes.Single(r => r.Port == "B1").Sources.Length);
    }

    [Theory]
    [InlineData("Standard", 3, "VAIO")]
    [InlineData("Banana", 5, "AUX")]
    [InlineData("Potato", 8, "VAIO3")]
    public void EditionDeterminesTheLastVirtualStrip(string edition, int size, string port)
    {
        var matrix = new VoicemeeterMatrix(edition,
            [.. Enumerable.Range(1, size).Select(i => new VoicemeeterStrip(i, i == size, i == 1, ["B1"]))],
            [new("B1", true, false, true)]);
        var result = VoicemeeterInspection.Compose(matrix, VoicemeeterFixtures.Endpoints, VoicemeeterFixtures.Windows(true));
        var target = result.Routes.Single(r => r.Port == port);
        var source = Assert.Single(target.Sources);
        Assert.Equal(size, source.Strip.Number);
        Assert.True(source.Strip.Muted);
        Assert.True(source.OtherSolo);
        Assert.True(Assert.Single(target.Buses).Composite);
        Assert.False(result.Routes.Single(r => r.Port == "B1").Sources[0].OtherSolo);
    }
}
