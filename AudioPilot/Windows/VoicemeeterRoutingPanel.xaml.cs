using System.Windows;
using System.Windows.Controls;
using AudioPilot.Localization;

namespace AudioPilot;

internal partial class VoicemeeterRoutingPanel : UserControl
{
    private sealed record Choice(string Label, VoicemeeterRoute Route)
    {
        public override string ToString() => Label;
    }

    private sealed record SourceRow(string Title, string Detail)
    {
        public Visibility DetailVisibility => Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private readonly LocalizationService _language;
    private readonly Func<CancellationToken, Task<VoicemeeterReport>> _inspect;
    private DeviceRoutingSnapshot? _devices;
    private ApplicationRoutingCheck? _app;
    private VoicemeeterReport? _snapshot;
    private CancellationTokenSource? _pending;
    private string? _selectedId;

    internal VoicemeeterRoutingPanel(LocalizationService language, Func<CancellationToken, Task<VoicemeeterReport>> inspect)
    {
        _language = language;
        _inspect = inspect;
        InitializeComponent();
    }

    internal void Refresh(DeviceRoutingSnapshot? devices, ApplicationRoutingCheck? app)
    {
        _devices = devices;
        _app = app;
        if (Details.IsExpanded) Read();
    }

    internal void Stop()
    {
        _devices = null;
        _app = null;
        Clear();
    }

    private void Expanded(object sender, RoutedEventArgs e) => Read();
    private void Collapsed(object sender, RoutedEventArgs e) => Clear();

    private void Clear()
    {
        _pending?.Cancel();
        _pending = null;
        _snapshot = null;
        Ports.ItemsSource = Sources.ItemsSource = null;
        Ports.Visibility = Heading.Visibility = Notice.Visibility = Scope.Visibility = Visibility.Collapsed;
        Status.Text = Heading.Text = Notice.Text = "";
    }

    private async void Read()
    {
        Clear();
        if (_devices == null && _app == null) return;
        using var read = _pending = new CancellationTokenSource();
        Status.Text = _language["QuickMixer_Loading"];
        try
        {
            var result = await _inspect(read.Token);
            if (!ReferenceEquals(read, _pending)) return;
            if (result.Matrix == null || result.Status != VoicemeeterStatus.Ready)
            {
                Status.Text = _language[result.Status switch
                {
                    VoicemeeterStatus.Closed => "Routing_VmClosed",
                    VoicemeeterStatus.Busy => "Routing_VmBusy",
                    VoicemeeterStatus.Unsupported => "Routing_VmUnsupported",
                    VoicemeeterStatus.Untrusted => "Routing_VmUntrusted",
                    _ => "Routing_VmUnavailable",
                }];
                return;
            }

            var routes = _devices != null ? result.For(_devices) : result.For(_app!);
            if (routes.Length == 0)
            {
                Status.Text = _language[_app?.Output == true && !result.SessionsComplete
                    ? "Routing_Incomplete" : "Routing_VmNoRoute"];
                return;
            }

            _snapshot = result;
            var labels = ApplicationRoutingCheck.CreateDeviceLabels(_devices?.Devices ?? _app!.Devices);
            var choices = routes.Select(r => new Choice(labels.GetValueOrDefault(r.Id, r.Port), r))
                .OrderBy(c => c.Route.Mapping == VoicemeeterMapping.Unknown)
                .ThenBy(c => c.Route.Port switch { "VAIO" => 0, "AUX" => 1, _ => 2 })
                .ThenBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var selected = choices.FirstOrDefault(c => Same(c.Route.Id, _selectedId))
                ?? choices.FirstOrDefault(c => _devices?.Roles.Any(r => Same(r.DefaultId, c.Route.Id)) == true)
                ?? choices[0];
            string edition = "Voicemeeter " + result.Matrix.Edition;
            Status.Text = choices.Length == 1 ? $"{edition} · {selected.Label}" : edition;
            Ports.Visibility = choices.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            Ports.ItemsSource = choices;
            Ports.SelectedItem = selected;
        }
        catch (Exception) when (read.IsCancellationRequested) { }
        catch (Exception)
        {
            Clear();
            Status.Text = _language["Routing_VmUnavailable"];
        }
        finally
        {
            if (ReferenceEquals(read, _pending)) _pending = null;
        }
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void PortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Ports.SelectedItem is not Choice choice || _snapshot?.Matrix is not { } matrix) return;
        var route = choice.Route;
        _selectedId = route.Id;
        Heading.Visibility = Scope.Visibility = Visibility.Collapsed;
        Sources.ItemsSource = null;
        if (route.Mapping != VoicemeeterMapping.Matched)
        {
            Notice.Text = route.Mapping == VoicemeeterMapping.OutsideEdition
                ? _language.FormatValue(new LocalizedText("Routing_VmOutside", "Voicemeeter " + matrix.Edition, route.Port))
                : _language["Routing_VmUnknown"];
            Notice.Visibility = Visibility.Visible;
            return;
        }

        string Bus(VoicemeeterBus b) => b.Muted ? $"{b.Id} ({_language["Routing_VmMuted"]})" : b.Id;
        string buses = string.Join(", ", route.Buses.Select(Bus));
        Heading.Text = route.Output
            ? route.Buses.Length == 0 ? _language["Routing_VmNoSends"] : _language.FormatValue(new LocalizedText("Routing_VmSends", buses))
            : $"{buses} · {_language[route.Sources.Length == 0 ? "Routing_VmNoSources" : "Routing_VmSources"]}";
        Heading.Visibility = Scope.Visibility = Visibility.Visible;
        Sources.ItemsSource = route.Sources.Select(source =>
        {
            var strip = source.Strip;
            List<string> parts = [_language.FormatValue(new LocalizedText("Routing_VmStrip", strip.Number))];
            if (source.Port != null) parts.Add(source.Port);
            if (strip.Muted) parts.Add(_language["Routing_VmMuted"]);
            if (strip.Solo) parts.Add(_language["Routing_VmSolo"]);
            if (source.OtherSolo) parts.Add(_language["Routing_VmOtherSolo"]);
            return new SourceRow(string.Join(" · ", parts), string.Join(", ", source.Applications.Select(p => p.Name)));
        }).ToArray();

        List<string> notes = [];
        if (matrix.A1SampleRateHz == 0) notes.Add(_language["Routing_VmNoClock"]);
        if (route.Sources.Any(s => s.Applications.Length > 1)) notes.Add(_language["Routing_VmShared"]);
        // Composite patches can include a strip even when that strip's send is off.
        foreach (var bus in route.Output ? matrix.Buses : route.Buses)
            if (bus.Composite || !bus.Normal)
                notes.Add($"{bus.Id} · {_language[bus.Composite ? "Routing_VmComposite" : "Routing_VmCustom"]}");
        if (!_snapshot.SessionsComplete) notes.Add(_language["Routing_VmIncomplete"]);
        Notice.Text = string.Join(Environment.NewLine, notes);
        Notice.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
