namespace AudioPilot.Tests.Services.Audio;

public sealed class VoicemeeterNativeTests
{
    private const string ProgramFiles = @"C:\Program Files";
    private const string Folder = ProgramFiles + @"\VB\Voicemeeter";
    private const string Setup = Folder + @"\voicemeeterprosetup.exe";

    [Fact]
    public void DiscoveryUsesOneMachineInstallationUnderProgramFiles()
    {
        string[] roots = [ProgramFiles, ProgramFiles + " (x86)"];
        Assert.Equal(Folder, VoicemeeterNative.RegisteredFolder([Setup, $"\"{Setup}\""], roots));
        Assert.Null(VoicemeeterNative.RegisteredFolder([Setup, Setup.Replace(ProgramFiles, roots[1])], roots));
        Assert.Null(VoicemeeterNative.RegisteredFolder([], roots));
    }

    [Theory]
    [InlineData(@"C:\Users\ExampleUser\VB\Voicemeeter\setup.exe")]
    [InlineData(@"C:\Program Files\VB\Voicemeeter\..\setup.exe")]
    [InlineData(@"C:\Program Files\VB\Voicemeeter\setup.exe /uninstall")]
    [InlineData(@"C:\Program Files\VB\Voicemeeter\foo.dll")]
    [InlineData(@"C:\Program Files\VB\Voicemeeter\setup.exe:stream.exe")]
    [InlineData(@"\\server\VB\Voicemeeter\setup.exe")]
    [InlineData(@"VB\Voicemeeter\setup.exe")]
    public void RejectsOtherInstallLocations(string registration) =>
        Assert.Null(VoicemeeterNative.RegisteredFolder([registration], [ProgramFiles]));

    [Fact]
    public void PortRequiresMatchingDriverAndDirection()
    {
        Assert.False(VoicemeeterNative.IsVoicemeeter(null));
        Assert.False(VoicemeeterNative.IsVoicemeeter("Voicemeeter Input"));
        Assert.False(VoicemeeterNative.IsVoicemeeter("VBVoicemeeterVAIOOther"));
        Assert.True(VoicemeeterNative.IsVoicemeeter("vbvoicemeetervaio"));
        Assert.Equal("VAIO", VoicemeeterNative.Port(true, "Voicemeeter Input"));
        Assert.Equal("AUX", VoicemeeterNative.Port(true, "Voicemeeter AUX Input"));
        Assert.Equal("VAIO3", VoicemeeterNative.Port(true, "Voicemeeter VAIO3 Input"));
        Assert.Equal("Unknown", VoicemeeterNative.Port(false, "Voicemeeter Input"));
        Assert.Equal("Unknown", VoicemeeterNative.Port(true, "Voicemeeter In 1"));
        Assert.Equal("Unknown", VoicemeeterNative.Port(false, "Voicemeeter Out B10"));
        Assert.Equal("Unknown", VoicemeeterNative.Port(true, null));
        foreach (string bus in new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" })
        {
            Assert.Equal(bus, VoicemeeterNative.Port(false, $"Voicemeeter Out {bus}"));
            Assert.Equal("Unknown", VoicemeeterNative.Port(true, $"Voicemeeter Out {bus}"));
        }
    }

    [Theory]
    [InlineData(1, "Standard", 3, "A1 B1", 19)]
    [InlineData(2, "Banana", 5, "A1 A2 A3 B1 B2", 51)]
    [InlineData(3, "Potato", 8, "A1 A2 A3 A4 A5 B1 B2 B3", 105)]
    public void TwoCleanPassesReadEachControlOncePerPass(int edition, string name, int strips, string buses, int reads)
    {
        var mixer = new Mixer
        {
            Type = edition,
            Value = key => key switch
            {
                "Strip[0].Mute" or "Strip[1].Solo" or "Bus[0].Mute" or "Bus[1].mode.Composite" => 1,
                "Strip[2].B1" or "Bus[0].mode.normal" => 1,
                _ => 0
            }
        };
        var result = mixer.Run();
        Assert.Equal(VoicemeeterStatus.Ready, result.Status);
        var matrix = Assert.IsType<VoicemeeterMatrix>(result.Matrix);
        Assert.Equal(name, matrix.Edition);
        Assert.Equal(buses.Split(' '), matrix.Buses.Select(b => b.Id));
        Assert.Equal(Enumerable.Range(1, strips), matrix.Strips.Select(s => s.Number));
        Assert.True(matrix.Strips[0].Muted);
        Assert.True(matrix.Strips[1].Solo);
        Assert.Equal("B1", Assert.Single(matrix.Strips[2].Sends));
        Assert.True(matrix.Buses[0].Normal);
        Assert.True(matrix.Buses[0].Muted);
        Assert.True(matrix.Buses[1].Composite);
        Assert.Equal(reads * 2, mixer.Keys.Count);
        Assert.Equal(reads, mixer.Keys.Distinct().Count());
        Assert.DoesNotContain(mixer.Keys, k => k.Contains("Label", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, mixer.Delays);
    }

    [Fact]
    public void OptionalRateRequiresTwoConsistentReadingsWithoutBlockingAssignments()
    {
        foreach (var (first, second, expected) in new (float, float, int?)[]
        {
            (0, 0, 0), (48000, 48000, 48000), (0, 48000, null), (48000, 0, null),
            (-1, -1, null), (0.5f, 0.5f, null), (float.NaN, float.NaN, null),
        })
        {
            int reads = 0;
            var mixer = new Mixer { Type = 3, Value = key => key == "Bus[0].device.sr" ? (++reads == 1 ? first : second) : 0 };
            Assert.Equal(expected, mixer.Run().Matrix!.A1SampleRateHz);
            Assert.Equal(2, reads);
            Assert.Equal(1, mixer.Delays);
        }
        var unsupported = new Mixer { RateCode = _ => -3 }.Run();
        Assert.Equal(VoicemeeterStatus.Ready, unsupported.Status);
        Assert.Null(unsupported.Matrix!.A1SampleRateHz);
    }

    [Theory]
    [InlineData(1, -2, nameof(VoicemeeterStatus.Closed))]
    [InlineData(2, -2, nameof(VoicemeeterStatus.Closed))]
    [InlineData(2, -1, nameof(VoicemeeterStatus.Unavailable))]
    [InlineData(2, -5, nameof(VoicemeeterStatus.Unavailable))]
    public void ServerErrorsDuringOptionalRateReadDiscardTheSnapshot(int failedRead, int error, string status)
    {
        // A later change check could succeed again. It cannot validate the earlier connection.
        var mixer = new Mixer { RateCode = read => read == failedRead ? error : 0 };
        var result = mixer.Run();
        Assert.Equal(status, result.Status.ToString());
        Assert.Null(result.Matrix);
        Assert.Equal(failedRead - 1, mixer.Delays);
    }

    [Fact]
    public void PotatoThirdVirtualStripFeedsHardwareAndRecordingBusesInBothDirections()
    {
        var mixer = new Mixer
        {
            Type = 3,
            Value = key => key is "Strip[5].B1" or "Strip[6].B2" or "Strip[7].A4" or "Strip[7].A5"
                or "Strip[7].B3" or "Strip[4].B3" or "Bus[7].Mute" ? 1 : 0
        };
        var playback = VoicemeeterFixtures.Windows(true);
        var player = new RoutingProcess(7, 456, "Player");
        playback = playback with { Applications = [.. playback.Applications, new(player, [new("third", true)])] };
        var report = VoicemeeterInspection.Compose(mixer.Run().Matrix!, VoicemeeterFixtures.Endpoints, playback);
        Assert.True(report.SessionsComplete);
        var output = Assert.Single(report.For(new ApplicationRoutingCheck(player, true, playback.Devices, [], ["third"], true)));
        Assert.Equal("VAIO3", output.Port);
        Assert.Equal(["A4", "A5", "B3"], output.Buses.Select(b => b.Id));
        var input = Assert.Single(report.For(VoicemeeterFixtures.Windows(false)), r => r.Port == "B3");
        Assert.True(Assert.Single(input.Buses).Muted);
        Assert.Equal([5, 8], input.Sources.Select(s => s.Strip.Number));
        Assert.Equal(player, Assert.Single(input.Sources.SelectMany(s => s.Applications)));
    }

    [Fact]
    public void RejectsUnstableSnapshotWithoutHoldingLogin()
    {
        var mixer = new Mixer { Change = _ => 1 };
        var result = mixer.Run();
        Assert.Equal(VoicemeeterStatus.Busy, result.Status);
        Assert.Null(result.Matrix);
        Assert.Equal(9, mixer.Delays);
    }

    [Fact]
    public void RetriesChangedControlsEvenWhenDirtyFlagIsClear()
    {
        int busReads = 0;
        var mixer = new Mixer { Value = key => key == "Bus[0].Mute" && ++busReads >= 2 ? 1 : 0 };
        Assert.True(mixer.Run().Matrix!.Buses[0].Muted);
        Assert.Equal(3, busReads);
    }

    [Fact]
    public void ClosedServerHasABoundedWaitAndNoParameterReads()
    {
        var mixer = new Mixer { LoginCode = 1, Change = _ => -2 };
        Assert.Equal(VoicemeeterStatus.Closed, mixer.Run().Status);
        Assert.Empty(mixer.Keys);
        Assert.Equal(6, mixer.Delays);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 6)]
    [InlineData(0, 1)]
    public void ServerCanBecomeReadyDuringTheSameLogin(int login, int misses)
    {
        var mixer = new Mixer { LoginCode = login, Change = i => i <= misses ? -2 : i == misses + 1 ? 1 : 0 };
        Assert.Equal(VoicemeeterStatus.Ready, mixer.Run().Status);
        Assert.Equal(misses + 1, mixer.Delays);
        Assert.Equal(102, mixer.Keys.Count);
    }

    [Fact]
    public void DoesNotRetryErrorsOrReconnectAcrossSnapshots()
    {
        var error = new Mixer { LoginCode = 1, Change = _ => -1 };
        Assert.Equal(VoicemeeterStatus.Unavailable, error.Run().Status);
        Assert.Equal(0, error.Delays);
        var lost = new Mixer { Change = i => i == 2 ? -2 : 0 };
        Assert.Equal(VoicemeeterStatus.Closed, lost.Run().Status);
        Assert.Equal(1, lost.Delays);
    }

    [Fact]
    public void RejectsDisconnectOnFinalCheck()
    {
        var mixer = new Mixer { Change = i => i == 3 ? -2 : 0 };
        var result = mixer.Run();
        Assert.Equal(VoicemeeterStatus.Closed, result.Status);
        Assert.Null(result.Matrix);
    }

    [Fact]
    public void RejectsInvalidControlsAndUnavailableApi()
    {
        Assert.Equal(VoicemeeterStatus.Unavailable, new Mixer { LoginCode = -1 }.Run().Status);
        Assert.Equal(VoicemeeterStatus.Unavailable, new Mixer { LoginCode = 2 }.Run().Status);
        Assert.Equal(VoicemeeterStatus.Unsupported, new Mixer { Type = 4 }.Run().Status);
        Assert.Equal(VoicemeeterStatus.Unavailable, new Mixer { LogoutCode = -1 }.Run().Status);
        Assert.Equal(VoicemeeterStatus.Unavailable, new Mixer { ParameterCode = -3 }.Run().Status);
        Assert.Equal(VoicemeeterStatus.Unavailable, new Mixer { Value = _ => float.NaN }.Run().Status);
        Assert.Equal(VoicemeeterStatus.Unavailable, new Mixer { Value = _ => 0.5f }.Run().Status);
    }

    private sealed class Mixer : VoicemeeterNative.IRemote
    {
        private int _logins, _logouts, _changes, _rateReads;
        public int LoginCode { get; init; }
        public int LogoutCode { get; init; }
        public int ParameterCode { get; init; }
        public Func<int, int> RateCode { get; init; } = _ => 0;
        public int Type { get; init; } = 2;
        public int Delays { get; private set; }
        public List<string> Keys { get; } = [];
        public Func<int, int> Change { get; init; } = _ => 0;
        public Func<string, float> Value { get; init; } = _ => 0;

        public VoicemeeterObservation Run()
        {
            var result = VoicemeeterNative.Read(this, _ => Delays++);
            Assert.Equal(1, _logins);
            Assert.Equal(LoginCode < 0 ? 0 : 1, _logouts);
            if (LoginCode is not (0 or 1)) Assert.Empty(Keys);
            return result;
        }

        public int Login() { _logins++; return LoginCode; }
        public int Logout() { _logouts++; return LogoutCode; }
        public int Changes() => Change(++_changes);
        public int Edition(out int edition) { edition = Type; return 0; }
        public int Version(out int version) { version = 0x02010304; return 0; }
        public int Parameter(string name, out float value)
        {
            Keys.Add(name);
            value = Value(name);
            return name == "Bus[0].device.sr" ? RateCode(++_rateReads) : ParameterCode;
        }
    }
}
