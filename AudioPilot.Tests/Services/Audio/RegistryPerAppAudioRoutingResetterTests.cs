using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Audio;

public sealed class RegistryPerAppAudioRoutingResetterTests : IDisposable
{
    private readonly TestScopedDirectory _scope;
    private readonly Logger _logger;
    private readonly InMemoryUserRegistryAccessor _registry = new();
    private const string PropertyStorePath = @"PolicyConfig\PropertyStore";

    public RegistryPerAppAudioRoutingResetterTests()
    {
        _scope = new TestScopedDirectory(nameof(RegistryPerAppAudioRoutingResetterTests));
        _logger = new Logger(_scope.Root, "registry-per-app-reset.log");
    }

    [Fact]
    public void NoAssignmentsSkipsThePolicyCall()
    {
        var resetter = new RegistryPerAppAudioRoutingResetter(_registry, PropertyStorePath, _logger,
            () => throw new InvalidOperationException());

        var result = resetter.TryResetAll();

        Assert.True(result.Success);
        Assert.False(result.HadAssignments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnconfirmedResetPreservesRemainingEntries(bool accepted)
    {
        _registry.SetValue(PropertyStorePath, "original", "assigned");
        int calls = 0;
        var resetter = new RegistryPerAppAudioRoutingResetter(_registry, PropertyStorePath, _logger, () =>
        {
            calls++;
            if (accepted) _registry.DeleteValue(PropertyStorePath, "original");
            _registry.SetValue(PropertyStorePath + @"\new", "route", "new-target");
            return accepted;
        });

        var result = resetter.TryResetAll();

        Assert.False(result.Success);
        Assert.True(result.HadAssignments);
        Assert.Equal(1, calls);
        Assert.Equal("new-target", _registry.GetValue(PropertyStorePath + @"\new", "route"));
        if (!accepted) Assert.Equal("assigned", _registry.GetValue(PropertyStorePath, "original"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnreadableStoreFailsSafelyBeforeOrAfterTheCall(bool afterCall)
    {
        _registry.SetValue(PropertyStorePath, "route", "target");
        _registry.ThrowOnAccess = !afterCall;
        bool called = false;
        var resetter = new RegistryPerAppAudioRoutingResetter(_registry, PropertyStorePath, _logger, () =>
        {
            called = true;
            _registry.ThrowOnAccess = true;
            return true;
        });

        var result = resetter.TryResetAll();

        Assert.False(result.Success);
        Assert.Equal(afterCall, result.HadAssignments);
        Assert.Equal(afterCall, called);
    }

    [Fact]
    public void TryResetAll_DefaultStorePathTargetsMultimediaDefaultEndpointNotVolumeMixerPropertyStore()
    {
        Assert.Equal(@"Software\Microsoft\Multimedia\Audio\DefaultEndpoint", RegistryPerAppAudioRoutingResetter.DefaultEndpointStorePath);
        Assert.DoesNotContain("LowRegistry", RegistryPerAppAudioRoutingResetter.DefaultEndpointStorePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryResetAll_WhenPolicyApiClearsAssignments_ReportsSuccess()
    {
        _registry.SetValue(PropertyStorePath, "value-1", "assigned");
        int policyCalls = 0;
        var resetter = new RegistryPerAppAudioRoutingResetter(_registry, PropertyStorePath, _logger, () =>
        {
            policyCalls++;
            _registry.DeleteValue(PropertyStorePath, "value-1");
            return true;
        });

        PerAppAudioRoutingResetResult result = resetter.TryResetAll();

        Assert.True(result.Success);
        Assert.True(result.HadAssignments);
        Assert.Equal(1, policyCalls);
    }

    public void Dispose()
    {
        _logger.Dispose();
        _scope.Dispose();
    }
}
