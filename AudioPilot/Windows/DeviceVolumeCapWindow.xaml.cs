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
    private string? _lastCapHelpKey;
    private string? _lastBalanceHelpKey;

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
        LocalizationService activeLocalization = localization ?? LocalizationService.Default;
        LocalizationContext.SetService(this, activeLocalization);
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
        if (OutputVolumeCapPolicy.TryParseCap(CapTextBox.Text, out decimal? parsed))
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
        bool valid = OutputVolumeCapPolicy.TryParseCap(CapTextBox.Text, out decimal? parsed);
        decimal? effectiveCap = NormalizeDialogCap(parsed);
        int? currentBalance = ReadCurrentBalance();
        SaveButton.IsEnabled = valid;
        CenterBalanceButton.IsEnabled = currentBalance.HasValue;
        ClearCapButton.IsEnabled = effectiveCap.HasValue || !string.IsNullOrWhiteSpace(CapTextBox.Text) || currentBalance.HasValue;

        string capStateKey;
        if (!valid)
        {
            capStateKey = "invalid";
            LocalizationContext.SetText(CapHelpText, TextBlock.TextProperty, new("Ui_VolumeCapInvalid"));
            CapHelpText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
        }
        else if (effectiveCap is decimal cap)
        {
            capStateKey = "cap:" + VolumePercent.Format(cap, CultureInfo.InvariantCulture);
            LocalizationContext.SetText(CapHelpText, TextBlock.TextProperty, new("Ui_VolumeCapActiveHint", VolumePercent.Format(cap)));
            CapHelpText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        }
        else
        {
            capStateKey = "none";
            LocalizationContext.SetText(CapHelpText, TextBlock.TextProperty, new("Ui_VolumeCapNoneHint"));
            CapHelpText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        }

        if (currentBalance is int badgeBalance)
        {
            LocalizationContext.SetText(
                BalanceValueText,
                TextBlock.TextProperty,
                new(badgeBalance < 0 ? "Ui_StereoBalanceLeftBadge" : "Ui_StereoBalanceRightBadge", Math.Abs(badgeBalance)));
        }
        else
        {
            LocalizationContext.SetText(BalanceValueText, TextBlock.TextProperty, new("Ui_StereoBalanceCenterBadge"));
        }

        string balanceStateKey;
        if (!_balanceSupported)
        {
            if (currentBalance is int staleBalance)
            {
                balanceStateKey = "unavailable-stale:" + staleBalance.ToString(CultureInfo.InvariantCulture);
                LocalizationContext.SetText(
                    BalanceHelpText,
                    TextBlock.TextProperty,
                    new(staleBalance < 0 ? "Ui_StereoBalanceUnavailableWithSavedLeft" : "Ui_StereoBalanceUnavailableWithSavedRight", Math.Abs(staleBalance)));
            }
            else
            {
                string key = _balanceSupport == OutputBalanceSupport.UnsupportedChannelLayout
                    ? "Ui_StereoBalanceUnavailableLayout"
                    : "Ui_StereoBalanceUnavailableMono";
                balanceStateKey = key;
                LocalizationContext.SetText(BalanceHelpText, TextBlock.TextProperty, new(key));
            }
        }
        else if (currentBalance is int balance)
        {
            balanceStateKey = "balance:" + balance.ToString(CultureInfo.InvariantCulture);
            LocalizationContext.SetText(BalanceHelpText, TextBlock.TextProperty,
                new(balance < 0 ? "Ui_StereoBalanceLeftHint" : "Ui_StereoBalanceRightHint", Math.Abs(balance)));
        }
        else
        {
            balanceStateKey = "centered";
            LocalizationContext.SetText(BalanceHelpText, TextBlock.TextProperty, new("Ui_StereoBalanceCenteredHint"));
        }

        BalanceHelpText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");

        if (announceLiveChanges)
        {
            if (!string.Equals(_lastCapHelpKey, capStateKey, StringComparison.Ordinal))
            {
                RaiseLiveRegionChanged(CapHelpText);
            }

            if (!string.Equals(_lastBalanceHelpKey, balanceStateKey, StringComparison.Ordinal))
            {
                RaiseLiveRegionChanged(BalanceHelpText);
            }
        }

        _lastCapHelpKey = capStateKey;
        _lastBalanceHelpKey = balanceStateKey;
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
        if (!OutputVolumeCapPolicy.TryParseCap(CapTextBox.Text, out decimal? parsed))
        {
            return;
        }

        SelectedMaxVolumePercent = NormalizeDialogCap(parsed);
        SelectedStereoBalancePercent = ReadCurrentBalance();
        DialogResult = true;
    }
}
