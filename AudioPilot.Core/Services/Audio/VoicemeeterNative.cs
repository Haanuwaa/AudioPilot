using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

// Invoked from the serialized inspection worker. Never opens an audio stream.
internal static partial class VoicemeeterNative
{
    private static readonly PropertyKey MatchingDeviceId = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 8);
    private static readonly PropertyKey DeviceDescription = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);

    internal static VoicemeeterEndpoint[] Endpoints()
    {
        List<VoicemeeterEndpoint> result = [];
        using var enumerator = new MMDeviceEnumerator();
        using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
        for (int i = 0, count = devices.Count; i < count; i++)
        {
            using var device = devices[i];
            var properties = device.Properties;
            if (!properties.TryGetValue<object>(MatchingDeviceId, out var driverId) || driverId is not string driver
                || !IsVoicemeeter(driver)) continue;

            var flow = device.DataFlow;
            if (flow is not (DataFlow.Render or DataFlow.Capture)) continue;
            properties.TryGetValue<object>(DeviceDescription, out var description);
            bool output = flow == DataFlow.Render;
            result.Add(new(device.ID, output, Port(output, description as string)));
        }
        return [.. result];
    }

    internal static bool IsVoicemeeter(string? driver) =>
        string.Equals(driver, "VBVoicemeeterVAIO", StringComparison.OrdinalIgnoreCase);

    // Windows exposes all eight pairs regardless of edition. Keep extensions and unrecognized
    // descriptions unknown. A user-editable friendly name is never evidence of the port.
    internal static string Port(bool output, string? description) => (output, description) switch
    {
        (true, "Voicemeeter Input") => "VAIO",
        (true, "Voicemeeter AUX Input") => "AUX",
        (true, "Voicemeeter VAIO3 Input") => "VAIO3",
        (false, "Voicemeeter Out A1" or "Voicemeeter Out A2" or "Voicemeeter Out A3" or
            "Voicemeeter Out A4" or "Voicemeeter Out A5" or "Voicemeeter Out B1" or
            "Voicemeeter Out B2" or "Voicemeeter Out B3") => description[^2..],
        _ => "Unknown"
    };

    internal interface IRemote
    {
        int Login();
        int Logout();
        int Changes();
        int Edition(out int edition);
        int Version(out int version);
        int Parameter(string name, out float value);
    }

    // All callbacks must be bound before login. No setters, launch commands, custom labels or meters.
    private sealed class Remote(nint module) : IRemote
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Call();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Number(out int value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Flag([MarshalAs(UnmanagedType.LPStr)] string name, out float value);

        private static T Export<T>(nint handle, string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));

        private readonly Call _login = Export<Call>(module, "VBVMR_Login");
        private readonly Call _logout = Export<Call>(module, "VBVMR_Logout");
        private readonly Call _changes = Export<Call>(module, "VBVMR_IsParametersDirty");
        private readonly Number _edition = Export<Number>(module, "VBVMR_GetVoicemeeterType");
        private readonly Number _version = Export<Number>(module, "VBVMR_GetVoicemeeterVersion");
        private readonly Flag _parameter = Export<Flag>(module, "VBVMR_GetParameterFloat");

        public int Login() => _login();
        public int Logout() => _logout();
        public int Changes() => _changes();
        public int Edition(out int edition) => _edition(out edition);
        public int Version(out int version) => _version(out version);
        public int Parameter(string name, out float value) => _parameter(name, out value);
    }

    internal static VoicemeeterObservation Read(IRemote api, Action<int> delay)
    {
        int login = api.Login();
        if (login < 0) return new(VoicemeeterStatus.Unavailable);

        int logout;
        VoicemeeterObservation result;
        try
        {
            // Login can succeed before the Remote server is reachable. Never launch the mixer.
            result = login switch
            {
                0 or 1 => ReadStable(api, delay),
                _ => new(VoicemeeterStatus.Unavailable)
            };
        }
        catch (InvalidDataException)
        {
            result = new(VoicemeeterStatus.Unavailable);
        }
        finally
        {
            logout = api.Logout();
        }
        return logout == 0 ? result : new(VoicemeeterStatus.Unavailable);
    }

    private static VoicemeeterObservation ReadStable(IRemote api, Action<int> delay)
    {
        VoicemeeterMatrix? previous = null;
        int previousVersion = 0;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (attempt != 0) delay(20);
            int changes = api.Changes();
            // A successful login may precede server readiness. Poll on the same
            // thread for up to 120 ms, only before the first snapshot. A later
            // disconnect invalidates the whole read, even if another edition opens.
            for (int retry = 0; attempt == 0 && changes == -2 && retry < 6; retry++)
            {
                delay(20);
                changes = api.Changes();
            }
            if (changes == -2) return new(VoicemeeterStatus.Closed);
            if (changes is not (0 or 1) || api.Edition(out int edition) != 0 ||
                api.Version(out int version) != 0 || version <= 0) return new(VoicemeeterStatus.Unavailable);
            if (edition is < 1 or > 3) return new(VoicemeeterStatus.Unsupported);

            // Only an unknown parameter (-3) is optional. A later clean change
            // check cannot validate a snapshot taken across a server disconnect.
            int rateCode = api.Parameter("Bus[0].device.sr", out float hz);
            if (rateCode == -2) return new(VoicemeeterStatus.Closed);
            if (rateCode is not (0 or -3)) return new(VoicemeeterStatus.Unavailable);
            // A1 can report zero while startup is pending. The device rate is
            // neither the preferred rate (Option.sr) nor proof that audio is flowing.
            int? rate = rateCode == 0 && hz is >= 0 and < int.MaxValue && hz == MathF.Truncate(hz) ? (int)hz : null;
            var current = Snapshot(api, edition, rate);
            if (changes == 0 && previousVersion == version && previous != null && Matches(current, previous))
            {
                switch (api.Changes())
                {
                    case 0:
                        // A changing clock must neither invalidate stable sends nor trigger a stale warning.
                        return new(VoicemeeterStatus.Ready, current.A1SampleRateHz == previous.A1SampleRateHz
                            ? current : current with { A1SampleRateHz = null });
                    case 1: break;
                    case -2: return new(VoicemeeterStatus.Closed);
                    default: return new(VoicemeeterStatus.Unavailable);
                }
            }
            previous = current;
            previousVersion = version;
        }
        return new(VoicemeeterStatus.Busy);
    }

    private static bool Matches(VoicemeeterMatrix current, VoicemeeterMatrix previous)
    {
        if (current.Edition != previous.Edition || !current.Buses.AsSpan().SequenceEqual(previous.Buses)) return false;
        for (int i = 0; i < current.Strips.Length; i++)
        {
            var a = current.Strips[i];
            var b = previous.Strips[i];
            if (a.Muted != b.Muted || a.Solo != b.Solo || !a.Sends.AsSpan().SequenceEqual(b.Sends)) return false;
        }
        return true;
    }

    private static VoicemeeterMatrix Snapshot(IRemote api, int edition, int? rate)
    {
        bool Flag(string name)
        {
            if (api.Parameter(name, out float value) != 0 || value is not (0f or 1f))
                throw new InvalidDataException();
            return value == 1f;
        }

        // One read of each control per pass, including shared mute, solo and mode state.
        (string Name, string[] Ids, int Count) layout = edition switch
        {
            1 => ("Standard", ["A1", "B1"], 3),
            2 => ("Banana", ["A1", "A2", "A3", "B1", "B2"], 5),
            _ => ("Potato", ["A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3"], 8)
        };
        var buses = new VoicemeeterBus[layout.Ids.Length];
        for (int i = 0; i < buses.Length; i++)
        {
            string bus = $"Bus[{i}]";
            buses[i] = new(layout.Ids[i], Flag(bus + ".Mute"), Flag(bus + ".mode.normal"), Flag(bus + ".mode.Composite"));
        }
        var strips = new VoicemeeterStrip[layout.Count];
        for (int i = 0; i < layout.Count; i++)
        {
            string strip = $"Strip[{i}].";
            List<string> sends = [];
            foreach (string id in layout.Ids)
                if (Flag(strip + id)) sends.Add(id);
            strips[i] = new(i + 1, Flag(strip + "Mute"), Flag(strip + "Solo"), [.. sends]);
        }
        return new(layout.Name, strips, buses, rate);
    }
}
