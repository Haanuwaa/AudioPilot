using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class DeviceVolumeCapWindowTests
{
    [Fact]
    public void MonoAndUnsupportedLayouts_DisableBalanceSlider_AndAllowClearingStaleSavedBalance()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previousResources = app.Resources;
            app.Resources = CreateThemeResources();
            try
            {
                LocalizationService localization = LocalizationService.Default;

                var monoWithSavedBalance = new DeviceVolumeCapWindow(
                    "Bluetooth Headset",
                    currentCapPercent: 75m,
                    currentStereoBalancePercent: -30,
                    localization,
                    OutputBalanceSupport.Mono);
                Assert.False(monoWithSavedBalance.BalanceSlider.IsEnabled);
                Assert.Equal(Visibility.Collapsed, monoWithSavedBalance.BalancePreview.Visibility);
                Assert.True(monoWithSavedBalance.CenterBalanceButton.IsEnabled);
                Assert.Equal(localization.FormatKey("Ui_StereoBalanceUnavailableWithSavedLeft", 30), monoWithSavedBalance.BalanceHelpText.Text);
                Assert.Equal(-30, monoWithSavedBalance.SelectedStereoBalancePercent);
                monoWithSavedBalance.CenterBalanceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0d, monoWithSavedBalance.BalanceSlider.Value);
                Assert.False(monoWithSavedBalance.CenterBalanceButton.IsEnabled);
                Assert.Equal(localization["Ui_StereoBalanceUnavailableMono"], monoWithSavedBalance.BalanceHelpText.Text);
                Assert.Equal(localization["Ui_StereoBalanceCenterBadge"], monoWithSavedBalance.BalanceValueText.Text);
                monoWithSavedBalance.Close();

                var monoCentered = new DeviceVolumeCapWindow(
                    "Bluetooth Headset",
                    currentCapPercent: 75m,
                    currentStereoBalancePercent: null,
                    localization,
                    OutputBalanceSupport.Mono);
                Assert.False(monoCentered.BalanceSlider.IsEnabled);
                Assert.False(monoCentered.CenterBalanceButton.IsEnabled);
                Assert.Equal(localization["Ui_StereoBalanceUnavailableMono"], monoCentered.BalanceHelpText.Text);
                monoCentered.Close();

                var unsupportedLayout = new DeviceVolumeCapWindow(
                    "Custom Interface",
                    currentCapPercent: null,
                    currentStereoBalancePercent: null,
                    localization,
                    OutputBalanceSupport.UnsupportedChannelLayout);
                Assert.False(unsupportedLayout.BalanceSlider.IsEnabled);
                Assert.Equal(Visibility.Collapsed, unsupportedLayout.BalancePreview.Visibility);
                Assert.False(unsupportedLayout.CenterBalanceButton.IsEnabled);
                Assert.Equal(localization["Ui_StereoBalanceUnavailableLayout"], unsupportedLayout.BalanceHelpText.Text);
                unsupportedLayout.Close();
            }
            finally
            {
                app.Resources = previousResources;
            }
        });
    }

    [Fact]
    public void PlaceholderResetSliderSnappingPercentParsingAndDoubleClickRecenter_WorkCleanly()
    {
        Assert.True(OutputVolumeCapPolicy.TryParseCap("75%", out decimal? parsedPercent));
        Assert.Equal(75m, parsedPercent);
        Assert.True(OutputVolumeCapPolicy.TryParseCap("82.5%", out decimal? parsedDecimalPercent));
        Assert.Equal(82.5m, parsedDecimalPercent);

        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previousResources = app.Resources;
            app.Resources = CreateThemeResources();
            try
            {
                var localization = new LocalizationService("en");
                var window = new DeviceVolumeCapWindow(
                    "Studio Headphones",
                    currentCapPercent: 60m,
                    currentStereoBalancePercent: 25,
                    localization,
                    OutputBalanceSupport.Supported);
                try
                {
                    Assert.Equal("100", TextBoxPlaceholderBehavior.GetText(window.CapTextBox));
                    Assert.True(TextBoxPlaceholderBehavior.GetShowWhileFocused(window.CapTextBox));
                    Assert.Equal(localization.FormatKey("Ui_StereoBalanceRightBadge", 25), window.BalanceValueText.Text);
                    Assert.True(window.ClearCapButton.IsEnabled);

                    Assert.Equal(localization.FormatKey("Ui_BalancePreview", "60"), window.PreviewReference.Text);
                    Assert.Equal(localization.FormatKey("Ui_BalancePreviewLeft", "45"), window.PreviewLeft.Text);
                    Assert.Equal(localization.FormatKey("Ui_BalancePreviewRight", "60"), window.PreviewRight.Text);
                    Assert.Equal(0.45, window.LeftLevel.ScaleX, 5);
                    Assert.Equal(0.6, window.RightLevel.ScaleX, 5);
                    localization.SetLanguage("es");
                    Assert.Equal(localization.FormatKey("Ui_BalancePreviewLeft", "45"), window.PreviewLeft.Text);
                    Assert.Equal(localization.FormatKey("Ui_StereoBalanceRightBadge", 25), window.BalanceValueText.Text);
                    Assert.Equal(localization.FormatKey("Ui_StereoBalanceRightHint", 25), window.BalanceHelpText.Text);
                    Assert.Equal(localization.FormatKey("Ui_VolumeCapActiveHint", "60"), window.CapHelpText.Text);
                    window.CapTextBox.Text = "bad";
                    window.BalanceSlider.Value = -12;
                    Assert.False(window.SaveButton.IsEnabled);
                    Assert.Equal(Visibility.Hidden, window.BalancePreview.Visibility);
                    Assert.Equal(localization["Ui_VolumeCapInvalid"], window.CapHelpText.Text);
                    localization.SetLanguage("en");
                    Assert.Equal(localization["Ui_VolumeCapInvalid"], window.CapHelpText.Text);
                    Assert.Equal(localization.FormatKey("Ui_StereoBalanceLeftBadge", 12), window.BalanceValueText.Text);

                    // Slider snaps to 100 and clears text to uncapped.
                    window.CapSlider.Value = 99.7;
                    Assert.Equal(100d, window.CapSlider.Value);
                    Assert.Equal(string.Empty, window.CapTextBox.Text);
                    Assert.Equal(localization["Ui_VolumeCapNoneHint"], window.CapHelpText.Text);

                    Assert.Equal(Visibility.Visible, window.BalancePreview.Visibility);
                    Assert.Equal(localization.FormatKey("Ui_BalancePreviewRight", "88"), window.PreviewRight.Text);
                    window.CapTextBox.Text = "７２．５％";
                    Assert.True(window.SaveButton.IsEnabled);
                    Assert.Equal(72.5, window.CapSlider.Value);
                    window.CapTextBox.Text = "７２，５．６";
                    Assert.False(window.SaveButton.IsEnabled);
                    window.CapTextBox.Text = "72,5";
                    window.BalanceSlider.Value = -33;
                    Assert.Equal(0.725, window.LeftLevel.ScaleX, 5);
                    Assert.Equal(0.48575, window.RightLevel.ScaleX, 5);
                    Assert.Equal(localization.FormatKey("Ui_BalancePreviewRight", 48.575m.ToString("0.###")), window.PreviewRight.Text);

                    // Double-clicking balance slider recenters to 0.
                    window.BalanceSlider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = Control.MouseDoubleClickEvent,
                    });
                    Assert.Equal(0d, window.BalanceSlider.Value);
                    Assert.Equal(localization["Ui_StereoBalanceCenterBadge"], window.BalanceValueText.Text);

                    // Typing 100% aligns with uncapped hint and slider-at-100.
                    window.CapTextBox.Text = "100%";
                    Assert.Equal(100d, window.CapSlider.Value);
                    Assert.Equal(localization["Ui_VolumeCapNoneHint"], window.CapHelpText.Text);

                    // Setting both cap (with trailing %) and balance then clicking Reset resets in-place without closing.
                    window.CapTextBox.Text = "70%";
                    window.BalanceSlider.Value = -40;
                    Assert.Equal(70d, window.CapSlider.Value);
                    Assert.True(window.SaveButton.IsEnabled);
                    Assert.Equal(localization.FormatKey("Ui_StereoBalanceLeftBadge", 40), window.BalanceValueText.Text);
                    window.ClearCapButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(string.Empty, window.CapTextBox.Text);
                    Assert.Equal(100d, window.CapSlider.Value);
                    Assert.Equal(0d, window.BalanceSlider.Value);
                    Assert.Equal(localization["Ui_StereoBalanceCenterBadge"], window.BalanceValueText.Text);
                    Assert.False(window.ClearCapButton.IsEnabled);
                    Assert.Null(window.DialogResult);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                app.Resources = previousResources;
            }
        });
    }

    private static ResourceDictionary CreateThemeResources()
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AudioPilot;component/Themes/DarkTheme.xaml", UriKind.Relative),
        });
        return resources;
    }
}
