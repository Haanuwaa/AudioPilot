using System.Windows;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class ReferenceRepairWindowTests
{
    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task DeviceAndAppRepairsRequireAReplacementAndFitTheDetailsPane(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                var settings = new Settings();
                settings.DeviceSwitching.Output.CycleDevices = [new() { Id = "usb-headset", Name = "Headphones (USB Audio)" }];
                settings.Hotkeys.Listen.MonitorOutputDeviceId = "usb-headset";
                settings.Routines.Items =
                [
                    new() { Name = "Studio", OutputDeviceId = "usb-headset", Triggers = [new() { AppPath = @"C:\Apps\Studio.exe" }] },
                    new() { Name = "Discord", CommunicationsOutput = new() { Id = "usb-headset" } },
                ];
                var scan = new ReferenceRepair([new() { Id = "studio-dac", Name = "Speakers (Studio DAC)" }], [], _ => false);
                var window = new ReferenceRepairWindow(scan, scan.Scan(settings), language, (_, _) => throw new InvalidOperationException());
                try
                {
                    var content = (FrameworkElement)window.Content;
                    Layout(window, 490, 504);
                    Assert.False(window.Apply.IsEnabled);
                    window.Devices.SelectedIndex = 0;
                    Layout(window, 490, 504);
                    Assert.True(window.Apply.IsEnabled);
                    Assert.Equal(4, window.Usages.Items.Count);
                    AssertFieldsWithin((FrameworkElement)window.Details.Content, window.Details);
                    WpfVisualAssertions.NoBindingErrors(content);
                    Capture(content, $"repair-{theme}-{locale}.png", "AUDIOPILOT_MAINTENANCE_SHOTS");
                    window.Sources.SelectedIndex = 1;
                    Assert.False(window.Apply.IsEnabled);
                    window.Apps.TargetPath = @"C:\Programs\Studio.exe";
                    Layout(window, 382, 404);
                    Assert.True(window.Apply.IsEnabled);
                    Assert.Equal(Visibility.Collapsed, window.Devices.Visibility);
                    AssertFieldsWithin((FrameworkElement)window.Details.Content, window.Details);
                    WpfVisualAssertions.NoBindingErrors(content);
                    Layout(window, 490, 504);
                    Capture(content, $"repair-app-{theme}-{locale}.png", "AUDIOPILOT_MAINTENANCE_SHOTS");
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
}
