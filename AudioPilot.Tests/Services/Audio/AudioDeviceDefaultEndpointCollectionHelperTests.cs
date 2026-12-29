using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class AudioDeviceDefaultEndpointCollectionHelperTests
{
    [Fact]
    public void GetDistinctDefaultDevicesForRoles_DeduplicatesSharedDeviceIds()
    {
        var devices = new Dictionary<Role, FakeDevice>
        {
            [Role.Console] = new("shared"),
            [Role.Multimedia] = new("shared"),
            [Role.Communications] = new("comm"),
        };

        int disposedDuplicates = 0;
        List<FakeDevice?> result = AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
            role => devices[role],
            static device => device.Id,
            _ => disposedDuplicates++,
            static _ => { },
            static (_, _, _) => { });

        Assert.Equal(3, result.Count);
        Assert.Same(result[0], result[1]);
        Assert.Equal("comm", result[2]!.Id);
        Assert.Equal(1, disposedDuplicates);
    }

    [Fact]
    public void GetDistinctDefaultDevicesForRoles_AddsNull_WhenRoleIsMissing()
    {
        List<Role> missingRoles = [];

        List<FakeDevice?> result = AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
            role => role == Role.Multimedia
                ? throw new System.Runtime.InteropServices.COMException("missing", unchecked((int)0x80070490))
                : new FakeDevice(role.ToString()),
            static device => device.Id,
            static _ => { },
            role => missingRoles.Add(role),
            static (_, _, _) => { });

        Assert.Null(result[1]);
        Assert.Equal([Role.Multimedia], missingRoles);
    }

    [Fact]
    public void DeviceLostDuringIdReadIsReleasedAndReportedAsFailure()
    {
        var device = new FakeDevice("lost");
        var error = new System.Runtime.InteropServices.COMException("lost", unchecked((int)0x80070490));
        List<FakeDevice> released = [];
        Exception? failure = null;
        var devices = AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
            _ => device, _ => throw error, released.Add,
            _ => Assert.Fail("The default endpoint was already acquired."),
            (_, ex, _) => failure = ex, [Role.Multimedia], distinctOnly: true);

        Assert.Same(error, failure);
        Assert.Same(device, Assert.Single(released));
        Assert.Null(Assert.Single(devices));
    }

    [Fact]
    public void MuteQueryOnlyResolvesSelectedRolesAndOwnsEachSharedDeviceOnce()
    {
        var visited = new List<Role>();
        int released = 0;
        var devices = AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
            role => { visited.Add(role); return new FakeDevice("shared"); },
            static d => d.Id, _ => released++, static _ => { }, static (_, _, _) => { },
            [Role.Multimedia, Role.Console], distinctOnly: true);
        Assert.Equal([Role.Multimedia, Role.Console], visited);
        Assert.Single(devices);
        Assert.Equal(1, released);
    }

    private sealed class FakeDevice(string id)
    {
        public string Id { get; } = id;
    }
}
