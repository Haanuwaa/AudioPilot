using Windows.ApplicationModel;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class PackagedStartupTests
{
    [Theory]
    [InlineData(StartupTaskState.DisabledByUser, true)]
    [InlineData(StartupTaskState.DisabledByPolicy, true)]
    [InlineData(StartupTaskState.EnabledByPolicy, false)]
    public void WindowsChoiceCannotBeOverridden(StartupTaskState before, bool requested)
    {
        bool touched = false;
        Assert.Throws<InvalidOperationException>(() => PackagedStartup.Apply(requested, before,
            _ => { touched = true; return before; }, () => touched = true));
        Assert.False(touched);
    }

    [Fact]
    public void NoChangeStillSavesOtherSettings()
    {
        bool saved = false;
        PackagedStartup.Apply(false, StartupTaskState.DisabledByUser,
            _ => throw new InvalidOperationException(), () => saved = true);
        Assert.True(saved);
    }

    [Fact]
    public void DeniedEnableDoesNotPersist()
    {
        bool saved = false;
        Assert.Throws<InvalidOperationException>(() => PackagedStartup.Apply(true,
            StartupTaskState.Disabled, _ => StartupTaskState.DisabledByUser, () => saved = true));
        Assert.False(saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedSaveRestoresOriginalTask(bool enabled)
    {
        List<bool> requests = [];
        StartupTaskState Set(bool state)
        {
            requests.Add(state);
            return state ? StartupTaskState.Enabled : StartupTaskState.Disabled;
        }
        Assert.Throws<IOException>(() => PackagedStartup.Apply(enabled,
            enabled ? StartupTaskState.Disabled : StartupTaskState.Enabled, Set, () => throw new IOException()));
        Assert.Equal(new[] { enabled, !enabled }, requests);
    }
}
