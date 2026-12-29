using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot;

/// <summary>Configures or clears optional maximum output volume cap and stereo L/R balance for a saved playback device.</summary>
public partial class DeviceVolumeCapWindow : Window
{
    private readonly OutputBalanceSupport _balanceSupport;
    private readonly bool _balanceSupported;
    private readonly CancellationTokenRegistration _shutdown;
    private bool _closed;
    private bool _syncing;
    private readonly LocalizationService _localization;
    private (bool Valid, decimal? Cap)? _lastCap;
    private int? _lastBalance;

    internal decimal? SelectedMaxVolumePercent { get; private set; }
    internal int? SelectedStereoBalancePercent { get; private set; }

    internal DeviceVolumeCapWindow(string deviceName, decimal? currentCapPercent, LocalizationService? localization = null)
        : this(deviceName, currentCapPercent, currentStereoBalancePercent: null, localization, OutputBalanceSupport.Supported)
    {
    }

    internal DeviceVolumeCapWindow(
        string deviceName,
        decimal? currentCapPercent,
        int? currentStereoBalancePercent,
        LocalizationService? localization = null,
        OutputBalanceSupport balanceSupport = OutputBalanceSupport.Supported,
        CancellationToken shutdownToken = default)
    {
        _balanceSupport = balanceSupport;
        _balanceSupported = balanceSupport is OutputBalanceSupport.Supported or OutputBalanceSupport.Unknown;
        _localization = localization ?? LocalizationService.Default;
        LocalizationContext.SetService(this, _localization);
        _syncing = true;
        try
        {
            InitializeComponent();
            MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                LocalizationContext.SetText(DeviceTitleText, TextBlock.TextProperty, new("Ui_VolumeAndBalanceDialogTitle"));
            }
            else
            {
                DeviceTitleText.Text = deviceName;
            }

            SelectedMaxVolumePercent = OutputVolumeCapPolicy.NormalizeCap(currentCapPercent);
            SelectedStereoBalancePercent = OutputStereoBalancePolicy.NormalizeBalance(currentStereoBalancePercent);
            BalanceSlider.IsEnabled = _balanceSupported;
            if (SelectedMaxVolumePercent is decimal cap)
            {
                CapTextBox.Text = VolumePercent.Format(cap);
                CapSlider.Value = (double)cap;
            }
            else
            {
                CapTextBox.Text = string.Empty;
                CapSlider.Value = 100;
            }

            BalanceSlider.Value = SelectedStereoBalancePercent ?? 0;
        }
        finally
        {
            _syncing = false;
        }

        UpdateValidationUi(announceLiveChanges: false);
        PropertyChangedEventManager.AddHandler(_localization, LanguageChanged, nameof(LocalizationService.Revision));
        CapTextBox.SelectAll();

        _shutdown = shutdownToken.Register(() =>
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher)) return;
            try { _ = Dispatcher.BeginInvoke(new Action(() => { if (!_closed) Close(); })); }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher)) { }
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        PropertyChangedEventManager.RemoveHandler(_localization, LanguageChanged, nameof(LocalizationService.Revision));
        _shutdown.Dispose();
        base.OnClosed(e);
    }

    private void HelpCommand_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        AppHelp.TryOpen(Logger.Instance, nameof(DeviceVolumeCapWindow), AppHelpTopic.AudioDevices);
        e.Handled = true;
    }

    private void CapSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        decimal rounded = Math.Clamp(Math.Round((decimal)e.NewValue, 0, MidpointRounding.AwayFromZero),
            OutputVolumeCapPolicy.MinCapPercent, OutputVolumeCapPolicy.MaxCapPercent);
        _syncing = true;
        try
        {
            if (Math.Abs(e.NewValue - (double)rounded) > 0.001)
            {
                CapSlider.Value = (double)rounded;
            }

            CapTextBox.Text = rounded >= OutputVolumeCapPolicy.MaxCapPercent
                ? string.Empty
                : rounded.ToString("0", CultureInfo.InvariantCulture);
        }
        finally
        {
            _syncing = false;
        }

        UpdateValidationUi(announceLiveChanges: true);
    }

    private void CapTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        if (OutputVolumeCapPolicy.TryParseCap(NumericDraft.Normalize(CapTextBox.Text), out decimal? parsed))
        {
            _syncing = true;
            try
            {
                CapSlider.Value = parsed.HasValue ? (double)parsed.Value : 100;
            }
            finally
            {
                _syncing = false;
            }
        }

        UpdateValidationUi(announceLiveChanges: true);
    }

    private void BalanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        int rounded = Math.Clamp((int)Math.Round(e.NewValue, 0, MidpointRounding.AwayFromZero),
            OutputStereoBalancePolicy.MinBalancePercent, OutputStereoBalancePolicy.MaxBalancePercent);
        if (Math.Abs(e.NewValue - rounded) > 0.001)
        {
            _syncing = true;
            try
            {
                BalanceSlider.Value = rounded;
            }
            finally
            {
                _syncing = false;
            }
        }

        UpdateValidationUi(announceLiveChanges: true);
    }

    private void BalanceSlider_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_balanceSupported || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        CenterBalance_Click(sender, e);
        e.Handled = true;
    }

    private void CenterBalance_Click(object sender, RoutedEventArgs e)
    {
        _syncing = true;
        try
        {
            BalanceSlider.Value = 0;
        }
        finally
        {
            _syncing = false;
        }

        UpdateValidationUi(announceLiveChanges: true);
    }

    private int? ReadCurrentBalance()
    {
        int rounded = Math.Clamp((int)Math.Round(BalanceSlider.Value, 0, MidpointRounding.AwayFromZero),
            OutputStereoBalancePolicy.MinBalancePercent, OutputStereoBalancePolicy.MaxBalancePercent);
        return OutputStereoBalancePolicy.NormalizeBalance(rounded);
    }

    private void UpdateValidationUi(bool announceLiveChanges)
    {
        bool valid = OutputVolumeCapPolicy.TryParseCap(NumericDraft.Normalize(CapTextBox.Text), out decimal? parsed);
        decimal? effectiveCap = NormalizeDialogCap(parsed);
        int? currentBalance = ReadCurrentBalance();
        SaveButton.IsEnabled = valid;
        CenterBalanceButton.IsEnabled = currentBalance.HasValue;
        ClearCapButton.IsEnabled = effectiveCap.HasValue || !string.IsNullOrWhiteSpace(CapTextBox.Text) || currentBalance.HasValue;

        // Slider drags can raise hundreds of events. Only update the affected labels.
        if (_lastCap != (valid, effectiveCap))
        {
            CapHelpText.Text = !valid ? _localization["Ui_VolumeCapInvalid"]
                : effectiveCap is decimal cap ? _localization.FormatKey("Ui_VolumeCapActiveHint", VolumePercent.Format(cap))
                : _localization["Ui_VolumeCapNoneHint"];
            if (_lastCap?.Valid != valid)
                CapHelpText.SetResourceReference(TextBlock.ForegroundProperty, valid ? "MutedTextBrush" : "DialogWarningBrush");
            if (announceLiveChanges) RaiseLiveRegionChanged(CapHelpText);
        }

        if (_lastCap == null || _lastBalance != currentBalance)
        {
            BalanceValueText.Text = currentBalance is int value
                ? _localization.FormatKey(value < 0 ? "Ui_StereoBalanceLeftBadge" : "Ui_StereoBalanceRightBadge", Math.Abs(value))
                : _localization["Ui_StereoBalanceCenterBadge"];
            BalanceHelpText.Text = FormatBalanceHint(currentBalance);
            if (announceLiveChanges) RaiseLiveRegionChanged(BalanceHelpText);
        }

        if (_lastCap != (valid, effectiveCap) || _lastBalance != currentBalance)
            UpdateBalancePreview(valid, effectiveCap ?? OutputVolumeCapPolicy.MaxCapPercent, currentBalance ?? 0);

        _lastCap = (valid, effectiveCap);
        _lastBalance = currentBalance;
    }

    private void UpdateBalancePreview(bool valid, decimal limit, int balance)
    {
        // Only show a hypothetical level. Never read, raise or unmute a device while editing.
        BalancePreview.Visibility = !_balanceSupported ? Visibility.Collapsed : valid ? Visibility.Visible : Visibility.Hidden;
        if (!_balanceSupported || !valid) return;

        var (left, right) = OutputStereoBalancePolicy.ComputeChannelScalars((float)(limit / 100m), balance);
        PreviewReference.Text = _localization.FormatKey("Ui_BalancePreview", VolumePercent.Format(limit));
        PreviewLeft.Text = _localization.FormatKey("Ui_BalancePreviewLeft", FormatChannel(left));
        PreviewRight.Text = _localization.FormatKey("Ui_BalancePreviewRight", FormatChannel(right));
        LeftLevel.ScaleX = left;
        RightLevel.ScaleX = right;

        // A cap has one fractional digit and balance is an integer percentage.
        static string FormatChannel(float scalar) => (scalar * 100d).ToString("0.###", CultureInfo.CurrentCulture);
    }

    private string FormatBalanceHint(int? balance)
    {
        if (balance is int value)
        {
            string key = _balanceSupported
                ? value < 0 ? "Ui_StereoBalanceLeftHint" : "Ui_StereoBalanceRightHint"
                : value < 0 ? "Ui_StereoBalanceUnavailableWithSavedLeft" : "Ui_StereoBalanceUnavailableWithSavedRight";
            return _localization.FormatKey(key, Math.Abs(value));
        }

        return _localization[_balanceSupport switch
        {
            OutputBalanceSupport.UnsupportedChannelLayout => "Ui_StereoBalanceUnavailableLayout",
            OutputBalanceSupport.Mono => "Ui_StereoBalanceUnavailableMono",
            _ => "Ui_StereoBalanceCenteredHint",
        }];
    }

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        _lastCap = null;
        UpdateValidationUi(announceLiveChanges: false);
    }

    private static void RaiseLiveRegionChanged(UIElement element)
    {
        if (UIElementAutomationPeer.FromElement(element) is { } peer)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void ClearCap_Click(object sender, RoutedEventArgs e)
    {
        _syncing = true;
        try
        {
            CapTextBox.Text = string.Empty;
            CapSlider.Value = 100;
            BalanceSlider.Value = 0;
        }
        finally
        {
            _syncing = false;
        }

        UpdateValidationUi(announceLiveChanges: true);
    }

    private static decimal? NormalizeDialogCap(decimal? parsed) =>
        parsed is decimal cap && cap < OutputVolumeCapPolicy.MaxCapPercent ? cap : null;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!OutputVolumeCapPolicy.TryParseCap(NumericDraft.Normalize(CapTextBox.Text), out decimal? parsed))
        {
            return;
        }

        SelectedMaxVolumePercent = NormalizeDialogCap(parsed);
        SelectedStereoBalancePercent = ReadCurrentBalance();
        DialogResult = true;
    }
}
