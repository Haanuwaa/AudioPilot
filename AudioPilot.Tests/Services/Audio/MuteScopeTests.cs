using AudioPilot.Cli;
using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class MuteScopeTests
{
    [Fact]
    public void PolicyPreservesPrimaryAndDoesNotCoupleInputToOutput()
    {
        Role[] outputs = [Role.Multimedia, Role.Console];
        Role[] inputs = [Role.Communications];
        var policy = new MutePolicy(outputs, inputs, false, true);
        Assert.Equal(outputs, policy.Roles(true));
        Assert.Equal([Role.Communications, Role.Multimedia, Role.Console], policy.Roles(false));
        Assert.Equal([Role.Multimedia, Role.Console, Role.Communications], policy.Roles(true, true));
        var reversed = new MutePolicy(outputs, inputs, true, false);
        Assert.Equal(policy.Roles(true, true), reversed.Roles(true));
        Assert.Equal(inputs, reversed.Roles(false));
        Assert.Equal(policy.Roles(false), reversed.Roles(false, true));
    }

    [Fact]
    public void PrimaryAndAggregateAreIndependent()
    {
        Assert.Equal(ScopeMute.Unavailable, MuteObservation.Combine(false, false, false));
        Assert.Equal(ScopeMute.Unavailable, MuteObservation.Combine(true, false, true));
        Assert.Equal(ScopeMute.Unmuted, MuteObservation.Combine(false, true, false));
        Assert.Equal(ScopeMute.Muted, MuteObservation.Combine(true, false, false));
        var mixed = new MuteObservation(true, MuteObservation.Combine(true, true, false));
        Assert.True(mixed.Primary);
        Assert.False(mixed.Muted);
        Assert.Equal(ScopeMute.Partial, mixed.State);
    }

    [Fact]
    public void DeafenDoesNotRestoreToReplacementOrOnShutdown()
    {
        var owned = new Change();
        var detached = new Change();
        var mic = new Change();
        var session = new DeafenSession();
        string[] outputs = ["pre-muted", "detached", "owned"];
        Assert.True(session.Apply(true, true, outputs, id => new(true, id switch
        {
            "owned" => owned,
            "detached" => detached,
            _ => null
        }), _ => true).FullySucceeded);
        Assert.True(session.Apply(false, true, ["mic"], _ => new(true, mic), _ => true).FullySucceeded);
        var released = session.Apply(true, false, ["pre-muted", "replacement", "owned"],
            _ => throw new InvalidOperationException(), _ => false);
        Assert.Equal(1, released.FailedEndpointCount);
        Assert.True(session.Active);
        session.Dispose();
        Assert.False(session.Active);
        Assert.Equal(1, owned.Restores);
        Assert.Equal(0, detached.Restores);
        Assert.Equal(0, mic.Restores);
        Assert.All([mic, detached, owned], value => Assert.Equal(1, value.Disposes));
    }

    private sealed class Change : IRoutineAudioChange
    {
        internal int Restores, Disposes;
        public void Restore(RoutineRestoreReport? report = null) => Restores++;
        public void Dispose() => Disposes++;
    }

    [Fact]
    public void WatchKeepsPartialStatusWithoutExposingNamesOrChangingPrimaryMute()
    {
        var before = new WatchState(new("Secret", 45, true, 7, "muted"), null, true, []);
        var changed = before with { Output = before.Output! with { ScopeMute = "partial" }, DeafenPartial = true };
        var redacted = CliOutputFormatter.RedactWatchState(changed, new byte[32]);
        string json = WatchStream.Encode(redacted);
        Assert.DoesNotContain("Secret", json, StringComparison.Ordinal);
        var decoded = WatchStream.Decode(json);
        Assert.True(decoded.DeafenPartial);
        Assert.True(decoded.Output!.Muted);
        Assert.Equal("partial", decoded.Output.ScopeMute);
        Assert.Equal(["mute", "deafen"], WatchStream.Changes(before, changed));
    }
}
