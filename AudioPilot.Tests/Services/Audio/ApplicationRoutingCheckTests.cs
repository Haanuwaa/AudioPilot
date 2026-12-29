using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Audio;

public sealed class ApplicationRoutingCheckTests
{
    [Fact]
    public void NumberedDuplicatesDoNotShadowRealEndpointNames()
    {
        CycleDevice[] inventory =
        [
            new() { Id = "b", Name = "Speakers" },
            new() { Id = "c", Name = "SPEAKERS (1)" },
            new() { Id = "a", Name = "Speakers" },
            new() { Id = "d", Name = "Speakers (3)" }
        ];
        var labels = ApplicationRoutingCheck.CreateDeviceLabels(inventory);
        Assert.Equal("Speakers (2)", labels["a"]);
        Assert.Equal("Speakers (4)", labels["b"]);
        Assert.Equal("SPEAKERS (1)", labels["c"]);
        Assert.Equal("Speakers (3)", labels["d"]);
    }

    [Fact]
    public void MixedSettingsCompareKnownValuesIndependently()
    {
        RoutingApp app = new(new(1, 1, "app"),
            [new("a", true), new("a", true, 50, false), new("b", false, null, true)]);
        Assert.False(app.MixedVolume);
        Assert.True(app.MixedMute);
        app = app with { Sessions = [new("a", true, 50, false), new("a", true), new("b", true, 70, false)] };
        Assert.True(app.MixedVolume);
        Assert.False(app.MixedMute);
    }
}
