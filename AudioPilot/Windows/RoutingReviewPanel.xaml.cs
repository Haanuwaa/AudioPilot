using System.Windows;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot;

internal sealed record RoutingReviewOperations(
    Func<bool, CancellationToken, Task<RoutingProcess[]>> List,
    Func<uint, bool, long?, CancellationToken, Task<ApplicationRoutingCheck>> Check,
    Func<ApplicationRoutingCheck, string?, CancellationToken, Task<ApplicationRoutingChange>> Apply);

internal partial class RoutingReviewPanel : UserControl
{
    private sealed record Entry(RoutingProcess Process)
    {
        public string Label => $"{Process.Name} ({Process.Id})";
    }

    private static readonly Role[] Comparisons = [Role.Communications, Role.Multimedia, Role.Console];
    private readonly LocalizationService _language;
    private readonly RoutingReviewOperations _operations;
    private readonly AudioSessionItem? _source;
    private readonly TextBlock[,] _cells = new TextBlock[3, 3];
    private CancellationTokenSource? _pending;
    private ApplicationRoutingCheck? _report;
    private long? _started;
    private bool _updating = true;
    private bool _hasReviewedProcess;
    private bool _writing;
    private int _readingDirection;
    private bool _refreshAfterWrite;

    internal RoutingReviewPanel(LocalizationService language, RoutingReviewOperations operations, AudioSessionItem? item)
    {
        _language = language;
        _operations = operations;
        _source = item is { IsApplication: true } ? item : null;
        _started = _source?.ProcessStartedTicks;
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        Direction.SelectedIndex = _source?.IsRecordingApplication == true || item?.IsMic == true ? 1 : 0;
        Comparison.SelectedIndex = 0;
        if (_source == null)
        {
            AppLabel.Visibility = Visibility.Collapsed;
            Applications.Visibility = Visibility.Visible;
        }
        else AppLabel.Text = _source.DisplayName;
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                var cell = _cells[r, c] = new TextBlock();
                Grid.SetColumn(cell, c);
                Grid.SetRow(cell, r + 1);
                ComparisonGrid.Children.Add(cell);
            }
            _cells[r, 0].Text = language[r switch { 0 => "Ui_Communications", 1 => "RoutinePreview_Media", _ => "RoutinePreview_Console" }];
        }
        _updating = false;
    }

    internal void Stop()
    {
        _refreshAfterWrite = false;
        _pending?.Cancel();
        _pending = null;
        _report = null;
    }

    private void DirectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating) Refresh();
    }

    private void ApplicationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating) Refresh(false);
    }

    private void Message(string? key)
    {
        Status.Text = key == null ? "" : _language[key];
        Status.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal async void Refresh(bool list = true, string? feedback = null)
    {
        if (_writing) { _refreshAfterWrite = true; return; }
        if (_pending != null && list && Direction.SelectedIndex == _readingDirection) return;
        _readingDirection = Direction.SelectedIndex;
        Stop();
        using var read = _pending = new CancellationTokenSource();
        bool output = Direction.SelectedIndex == 0;
        Report.Visibility = UseCalls.Visibility = Visibility.Collapsed;
        Message("QuickMixer_Loading");
        try
        {
            var selected = (Applications.SelectedItem as Entry)?.Process;
            if (_source == null && list)
            {
                Applications.IsEnabled = false;
                var entries = await _operations.List(output, read.Token);
                if (read.IsCancellationRequested) return;
                _updating = true;
                try
                {
                    Applications.ItemsSource = entries.Select(p => new Entry(p)).ToArray();
                    Applications.SelectedIndex = selected == null ? -1 : Array.IndexOf(entries, selected);
                    // After a process disappears, never silently retarget a refresh or direction switch.
                    if (!_hasReviewedProcess && entries.Length == 1) Applications.SelectedIndex = 0;
                    selected = (Applications.SelectedItem as Entry)?.Process;
                }
                finally { _updating = false; Applications.IsEnabled = true; }
            }
            if ((_source?.ProcessId ?? selected?.Id) is not uint pid)
            {
                Message(Applications.Items.Count == 0 ? "Routing_Empty" : "Routing_Choose");
                return;
            }
            _hasReviewedProcess = true;
            var report = await _operations.Check(pid, output, _started ?? selected?.Started, read.Token);
            if (read.IsCancellationRequested) return;
            if (_source != null) _started ??= report.Process.Started;
            _report = report;
            ShowReport(report);
            Message(feedback);
        }
        catch (Exception) when (read.IsCancellationRequested) { }
        catch (Exception)
        {
            _report = null;
            Report.Visibility = UseCalls.Visibility = Visibility.Collapsed;
            Message("Routing_ReadFailed");
        }
        finally
        {
            if (ReferenceEquals(read, _pending))
            {
                Applications.IsEnabled = true;
                _pending = null;
            }
        }
    }

    private void ShowReport(ApplicationRoutingCheck report)
    {
        var names = report.CreateDeviceLabels();
        string DeviceName(string? id) => id != null && names.TryGetValue(id, out var name) ? name
            : _language[id == null || !report.Complete ? "RoutinePreview_Unknown" : "Mixer_UnavailableDevice"];
        Active.Text = report.ActiveIds.Length == 0 ? _language[report.Complete ? "Routing_NoStream" : "Mixer_DeviceInventoryIncomplete"]
            : _language.FormatValue(new LocalizedText("Mixer_ActiveOnDevice", string.Join(" · ", report.ActiveIds.Select(DeviceName))));
        for (int i = 0; i < Comparisons.Length; i++)
        {
            var row = report.Roles.First(r => r.Role == Comparisons[i]);
            _cells[i, 1].Text = DeviceName(row.DefaultId);
            _cells[i, 2].Text = !row.Preference.Available ? _language["RoutinePreview_Unknown"] :
                row.Preference.DeviceId == null ? _language["Routing_Inherit"] : DeviceName(row.Preference.DeviceId);
        }
        Compare();
        Actions.Visibility = report.CanChange ? Visibility.Visible : Visibility.Collapsed;
        if (report.CanChange)
        {
            PreferenceLabel.Text = _language[report.Output ? "Mixer_OutputDevice" : "Mixer_InputDevice"];
            List<ApplicationRoutingDevice> choices = [new(null, _language["Mixer_WindowsDefault"]),
                .. report.Devices.Select(d => new ApplicationRoutingDevice(d.Id, DeviceName(d.Id)))];
            var selected = choices.FirstOrDefault(d => report.HasPreference(d.Id));
            if (selected == null)
            {
                bool mixed = !report.HasPreference(report.Roles[0].Preference.DeviceId);
                selected = new(null, _language[mixed ? "Mixer_MixedDevices" : "Mixer_UnavailableDevice"], IsSelectable: false);
                choices.Insert(0, selected);
            }
            Destination.Devices = choices;
            Destination.SelectedValue = selected;
            UpdateAction();
        }
        Report.Visibility = Visibility.Visible;
    }

    private void ComparisonChanged(object sender, SelectionChangedEventArgs e) => Compare();

    private void Compare()
    {
        if (_report == null || Comparison.SelectedIndex < 0) return;
        int index = Comparison.SelectedIndex;
        for (int i = 0; i < Comparisons.Length; i++)
            _cells[i, 0].FontWeight = i == index ? FontWeights.SemiBold : FontWeights.Normal;
        var finding = _report.Compare(Comparisons[index]);
        Finding.Text = _language["Routing_" + finding];
        string key = _report.GuidanceKey();
        Guidance.Text = _language[key];
        Guidance.Visibility = finding == RoutingFinding.Matches && key == "Routing_Generic" ? Visibility.Collapsed : Visibility.Visible;
    }

    private ApplicationRoutingDevice? CallDevice()
    {
        if (_report is not { CanChange: true } report) return null;
        string? id = report.Roles.First(r => r.Role == Role.Communications).DefaultId;
        return id == null ? null : Destination.Devices?.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private void UseCallsClick(object sender, RoutedEventArgs e)
    {
        if (CallDevice() is not { } device) return;
        Destination.SelectedValue = device;
        Destination.Focus();
    }

    private void DestinationChanged(object sender, SelectionChangedEventArgs e) => UpdateAction();

    private void UpdateAction()
    {
        if (_report == null) return;
        var choice = Destination.SelectedValue is ApplicationRoutingDevice { IsSelectable: true } device ? device : null;
        Apply.IsEnabled = choice != null && !_report.HasPreference(choice.Id);
        var call = CallDevice();
        UseCalls.Visibility = call == null ? Visibility.Collapsed : Visibility.Visible;
        UseCalls.IsEnabled = call != null && !ReferenceEquals(call, choice);
        Scope.Visibility = Apply.IsEnabled || choice == null ? Visibility.Visible : Visibility.Collapsed;
        Scope.Text = _language[choice == null
            ? _report.HasPreference(_report.Roles[0].Preference.DeviceId) ? "Mixer_UnavailableDevice" : "Mixer_DifferentPreferencesAreSetForWindowsAudio"
            : choice.Id == null ? "Routing_Clear" : "Routing_Fixed"];
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (_writing || _report is not { CanChange: true } report || Destination.SelectedValue is not ApplicationRoutingDevice { IsSelectable: true } choice
            || report.HasPreference(choice.Id)) return;
        using var write = _pending = new CancellationTokenSource();
        _writing = true;
        Direction.IsEnabled = Applications.IsEnabled = Report.IsEnabled = UseCalls.IsEnabled = false;
        Message("Mixer_ApplyingDevicePreference");
        string feedback;
        try
        {
            var result = await _operations.Apply(report, choice.Id, write.Token);
            feedback = result.TargetUnavailable ? "Mixer_RoutingDeviceDisconnected"
                : result.MayHaveWritten == false ? "Routing_Stale"
                : result.Result != ProcessAudioRoutingResult.Failed && result.Preference is { Available: true, Mixed: false }
                  && string.Equals(result.Preference.DeviceId, choice.Id, StringComparison.OrdinalIgnoreCase)
                    ? "Mixer_WindowsPreferenceSaved" : "Mixer_TheChangeWasSentButItsPreference";
        }
        catch (Exception) { feedback = "Mixer_TheDeviceChangeCouldNotBeConfirmed"; }
        finally
        {
            _writing = false;
            Direction.IsEnabled = Applications.IsEnabled = Report.IsEnabled = UseCalls.IsEnabled = true;
            if (ReferenceEquals(write, _pending)) _pending = null;
        }
        if (_refreshAfterWrite) Refresh();
        else if (!write.IsCancellationRequested) Refresh(false, feedback);
    }

    private async void SoundSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!await WindowsAudioSettings.OpenAsync(WindowsAudioSettingsPage.Sound, static () => true))
            Message("Message_WindowsAudioSettingsCouldNotBeOpened");
    }
}
