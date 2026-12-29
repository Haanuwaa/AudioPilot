using System.Windows;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class ControllerDetailsWindow : Window
{
    private readonly LocalizationService _language;
    private readonly Func<HardwareStatus> _status;
    private readonly HotkeyCaptureSession _capture;
    private readonly DispatcherTimer _sample = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private IDisposable? _lease;
    private int _ticks;
    private LastInput? _pending;

    // Each test has its own slot. Delayed callbacks cannot leak into a later test.
    private sealed class LastInput
    {
        private readonly Lock _sync = new();
        private GamepadButtons? _buttons;
        private MidiTrigger? _trigger;

        internal void Report(GamepadButtons buttons)
        {
            lock (_sync) { _buttons = buttons; _trigger = null; }
        }

        internal void Report(MidiTrigger trigger)
        {
            lock (_sync) { _trigger = trigger; _buttons = null; }
        }

        internal string? Take()
        {
            GamepadButtons? buttons;
            MidiTrigger? trigger;
            lock (_sync)
            {
                buttons = _buttons;
                trigger = _trigger;
                _buttons = null;
                _trigger = null;
            }
            return buttons.HasValue ? GamepadChordSyntax.Format(buttons.Value)
                : trigger.HasValue ? MidiTriggerSyntax.FormatDisplay(trigger.Value) : null;
        }
    }

    private bool _closed;
    private bool _refreshing;
    private bool _portsRequested;

    internal ControllerDetailsWindow(LocalizationService language, Func<HardwareStatus> status, HotkeyCaptureSession? capture = null)
    {
        _language = language;
        _status = status;
        _capture = capture ?? HotkeyCaptureSession.Shared;
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        _sample.Tick += OnSample;
        RefreshStatus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
    }

    internal Func<Task>? RetryMidiInput { get; set; }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _refreshing) return;
        _refreshing = true;
        try { if (RetryMidiInput != null) await RetryMidiInput(); }
        finally { _refreshing = false; }
        if (_closed) return;
        RefreshStatus();
        // Do not enumerate drivers until the user has opted into port discovery.
        if (_portsRequested) ScanPorts();
    }

    private void RefreshStatus()
    {
        var status = _status();
        Gamepads.Text = DiagnosticsWindow.FormatGamepadHostStatus(status.Hotkeys, _language);
        Midi.Text = DiagnosticsWindow.FormatMidiHostStatus(status.Hotkeys, _language);
        Feedback.Text = _language.FormatKey("Hardware_IndicatorCount", status.Policy.Indicators?.Count ?? 0)
            + (status.FeedbackUnavailable ? " · " + _language["Hardware_OutputError"] : "");
    }

    private void Scan_Click(object sender, RoutedEventArgs e) => ScanPorts();

    private async void ScanPorts()
    {
        if (_closed || !Scan.IsEnabled) return;
        _portsRequested = true;
        Scan.IsEnabled = false;
        var inputs = WinMmMidiInputBackend.DiscoverAsync();
        var outputs = SettingsEditorViewModel.OutputDiscovery.ScanAsync();
        await Task.WhenAll(inputs, outputs);
        if (_closed) return;
        ShowPorts(await inputs, await outputs);
        Scan.IsEnabled = true;
    }

    internal void ShowPorts(MidiPortScan inputs, MidiPortScan outputs)
    {
        var filter = _status().Policy;
        string input = inputs.Error != null ? _language["Ui_MidiDiscoveryUnavailable"]
            : inputs.Ports.Count == 0 ? _language["Ui_MidiNoPortsDetected"]
            : _language.FormatKey("Ui_MidiDetectedPorts", string.Join(", ", inputs.Ports.Select(name =>
                MidiPortFilter.ShouldOpenPort(name, filter.IncludedPorts, filter.ExcludedPorts)
                    ? name : $"{name} ({_language["Ui_MidiPortFilteredTag"]})")));
        string output = outputs.Error != null ? _language["Ui_MidiOutputDiscoveryUnavailable"]
            : _language.FormatKey("Ui_MidiOutputPorts", outputs.Ports.Count == 0 ? _language["Diag_None"] : string.Join(", ", outputs.Ports));
        Ports.Text = input + Environment.NewLine + output;
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_lease != null) { StopTesting(); return; }
        if (_capture.IsActive) { Input.Text = _language["Hardware_Busy"]; return; }
        _pending = new LastInput();
        _lease = _capture.Acquire();
        try
        {
            // The callbacks can run on driver threads. Keep no history and never queue UI work per event.
            _capture.BeginGamepadCapture(this, _pending.Report, continuous: true);
            _capture.BeginMidiCapture(this, _pending.Report, continuous: true);
            Test.Content = _language["Ui_StopTest"];
            Input.Text = _language["Hardware_Wait"];
            _ticks = 0;
            _sample.Start();
            RefreshStatus();
        }
        catch (Exception)
        {
            StopTesting();
            Input.Text = _language["Hardware_Busy"];
        }
    }

    private void OnSample(object? sender, EventArgs e)
    {
        if (_lease == null) return;
        if (_pending?.Take() is string value)
            Input.Text = _language.FormatKey("Hardware_Last", value);
        if (++_ticks % 10 == 0) RefreshStatus();
    }

    private void StopTesting()
    {
        if (_lease == null) return;
        _sample.Stop();
        _pending = null;
        var lease = _lease;
        _lease = null;
        try { _capture.EndGamepadCapture(this); }
        finally
        {
            try { _capture.EndMidiCapture(this); }
            finally { lease.Dispose(); }
        }
        Test.Content = _language["Hardware_Start"];
        Input.Text = string.Empty;
        if (!_closed) RefreshStatus();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        StopTesting();
        base.OnDeactivated(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        StopTesting();
        _sample.Tick -= OnSample;
        base.OnClosed(e);
    }
}
