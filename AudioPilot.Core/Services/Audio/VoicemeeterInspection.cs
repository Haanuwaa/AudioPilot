namespace AudioPilot.Services.Audio;

internal enum VoicemeeterStatus { Ready, Unavailable, Closed, Busy, Unsupported, Untrusted, NotInstalled }
internal enum VoicemeeterMapping { Matched, OutsideEdition, Unknown }

internal sealed record VoicemeeterBus(string Id, bool Muted, bool Normal, bool Composite);
internal sealed record VoicemeeterStrip(int Number, bool Muted, bool Solo, string[] Sends);
internal sealed record VoicemeeterMatrix(string Edition, VoicemeeterStrip[] Strips, VoicemeeterBus[] Buses,
    int? A1SampleRateHz = null);
internal sealed record VoicemeeterEndpoint(string Id, bool Output, string Port);
internal sealed record VoicemeeterObservation(VoicemeeterStatus Status, VoicemeeterMatrix? Matrix = null);
internal sealed record VoicemeeterSource(VoicemeeterStrip Strip, RoutingProcess[] Applications, bool OtherSolo, string? Port = null);
internal sealed record VoicemeeterRoute(string Id, bool Output, string Port, VoicemeeterMapping Mapping,
    VoicemeeterSource[] Sources, VoicemeeterBus[] Buses);

internal sealed record VoicemeeterReport(VoicemeeterStatus Status, VoicemeeterMatrix? Matrix,
    VoicemeeterRoute[] Routes, bool SessionsComplete)
{
    internal VoicemeeterRoute[] For(DeviceRoutingSnapshot snapshot) =>
        Select(snapshot.Output, snapshot.Devices.Select(d => d.Id));

    // An app preference or Windows default is not evidence of an active stream.
    internal VoicemeeterRoute[] For(ApplicationRoutingCheck app)
    {
        var selected = Select(app.Output, app.ActiveIds);
        if (!app.Output) return selected;
        // The user can expand an older Windows report after a player moved or exited.
        // Require positive evidence on this strip even if some other port was unreadable.
        return [.. selected.Where(r => r.Mapping != VoicemeeterMapping.Matched ||
            r.Sources.Any(s => s.Applications.Any(p => p.Id == app.Process.Id && p.Started == app.Process.Started)))];
    }

    private VoicemeeterRoute[] Select(bool output, IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Routes.Where(r => r.Output == output && set.Contains(r.Id))];
    }
}

internal static class VoicemeeterInspection
{
    // Even if a caller times out, never let a second login race the native client's logout.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<VoicemeeterReport> ReadAsync(
        Func<bool, CancellationToken, Task<DeviceRoutingSnapshot>>? byDevice, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var ct = deadline.Token;
        try
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            var read = Task.Run(() =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var observation = VoicemeeterNative.Inspect();
                    return (observation, endpoints: observation.Status == VoicemeeterStatus.Ready && !ct.IsCancellationRequested
                        ? VoicemeeterNative.Endpoints() : []);
                }
                finally { Gate.Release(); }
            }, CancellationToken.None);
            var (result, endpoints) = await read.WaitAsync(ct).ConfigureAwait(false);
            if (result.Status != VoicemeeterStatus.Ready || result.Matrix == null)
                return new(result.Status, null, [], false);

            DeviceRoutingSnapshot? playback = null;
            if (byDevice != null && endpoints.Any(e => e.Output))
            {
                try { playback = await byDevice(true, ct).WaitAsync(ct).ConfigureAwait(false); }
                catch (Exception) when (!ct.IsCancellationRequested) { /* Retain assignments without app attribution. */ }
            }
            ct.ThrowIfCancellationRequested();
            return Compose(result.Matrix, endpoints, playback);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return new(VoicemeeterStatus.Busy, null, [], false); }
        catch (Exception) { return new(VoicemeeterStatus.Unavailable, null, [], false); }
    }

    internal static VoicemeeterReport Compose(VoicemeeterMatrix matrix, VoicemeeterEndpoint[] endpoints,
        DeviceRoutingSnapshot? playback)
    {
        // Strip numbers in the UI are one-based. VAIO 1-5 extensions and A returns
        // depend on optional driver configuration that a bus button cannot establish.
        int physical = matrix.Edition switch { "Standard" => 2, "Banana" => 3, "Potato" => 5, _ => 0 };
        if (physical == 0) return new(VoicemeeterStatus.Unsupported, null, [], false);
        if (playback?.Output != true) playback = null;
        var ports = endpoints.ToLookup(e => (e.Output, e.Port));
        bool Unique(VoicemeeterEndpoint e) => ports[(e.Output, e.Port)].Count() == 1;

        int Number(VoicemeeterEndpoint e) => e.Port switch
        {
            "VAIO" => physical + 1,
            "AUX" => physical + 2,
            "VAIO3" => physical + 3,
            _ => 0,
        };

        bool complete = playback?.Complete == true;
        bool anySolo = matrix.Strips.Any(s => s.Solo);
        VoicemeeterSource Source(VoicemeeterStrip strip)
        {
            RoutingProcess[] apps = [];
            if (strip.Number > physical)
            {
                var endpoint = endpoints.FirstOrDefault(e => e.Output && Number(e) == strip.Number);
                if (endpoint == null || !Unique(endpoint) || playback == null
                    || !playback.Devices.Any(d => string.Equals(d.Id, endpoint.Id, StringComparison.OrdinalIgnoreCase)))
                    complete = false;
                else
                    apps = [.. playback.Applications.Where(a => a.Sessions.Any(s => s.Active &&
                        string.Equals(s.DeviceId, endpoint.Id, StringComparison.OrdinalIgnoreCase)))
                        .Select(a => a.Process).Distinct().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)];
            }
            string? port = (strip.Number - physical) switch { 1 => "VAIO", 2 => "AUX", 3 => "VAIO3", _ => null };
            return new(strip, apps, anySolo && !strip.Solo, port);
        }

        var sources = matrix.Strips.Select(Source).ToArray();
        VoicemeeterRoute Route(VoicemeeterEndpoint e)
        {
            VoicemeeterRoute Unmapped(VoicemeeterMapping reason) => new(e.Id, e.Output, e.Port, reason, [], []);
            if (!Unique(e)) return Unmapped(VoicemeeterMapping.Unknown);
            if (e.Output)
            {
                int number = Number(e);
                if (number == 0) return Unmapped(VoicemeeterMapping.Unknown);
                var source = sources.FirstOrDefault(s => s.Strip.Number == number);
                if (source == null) return Unmapped(VoicemeeterMapping.OutsideEdition);
                return new(e.Id, true, e.Port, VoicemeeterMapping.Matched, [source],
                    [.. matrix.Buses.Where(b => source.Strip.Sends.Contains(b.Id))]);
            }
            if (e.Port is not ("B1" or "B2" or "B3")) return Unmapped(VoicemeeterMapping.Unknown);
            var bus = matrix.Buses.FirstOrDefault(b => b.Id == e.Port);
            if (bus == null) return Unmapped(VoicemeeterMapping.OutsideEdition);
            return new(e.Id, false, e.Port, VoicemeeterMapping.Matched,
                [.. sources.Where(s => s.Strip.Sends.Contains(bus.Id))], [bus]);
        }
        var routes = endpoints.Select(Route).ToArray();
        return new(VoicemeeterStatus.Ready, matrix, routes, complete);
    }
}
