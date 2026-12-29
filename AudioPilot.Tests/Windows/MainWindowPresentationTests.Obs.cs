using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Obs;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    [Theory]
    [InlineData("1", 1)]
    [InlineData("६५५३५", 65535)]
    [InlineData("٤٤٥٥", 4455)]
    [InlineData("０", null)]
    [InlineData("65536", null)]
    [InlineData("-1", null)]
    [InlineData("4455.0", null)]
    [InlineData("", null)]
    public void ObsPortAcceptsLocalizedIntegersOnly(string text, int? expected)
    {
        Assert.Equal(expected.HasValue, ObsConnectionPanel.TryPort(text, out int actual));
        if (expected.HasValue) Assert.Equal(expected.Value, actual);
    }

    [Fact]
    public Task ObsSetupKeepsSecretsOutOfSearchAndClearsFieldsOnStateChanges() => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var panel = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<ObsConnectionPanel>());
        panel.ShowConnection(new(ObsStatus.Disabled), 4455, false);
        using var find = new SettingsFindController(panel, viewer);
        find.Search("OBS");
        Assert.True(find.HasMatches);
        find.Search(model.Localization["Obs_Password"]);
        Assert.Same(panel.Password, find.CurrentMatch);
        await Layout(window, 484, 660);
        Assert.True(panel.Connection.IsExpanded);
        Assert.True(new PasswordBoxAutomationPeer(panel.Password).IsPassword());
        Assert.False(panel.Remember.IsChecked);
        panel.Password.Password = "fixture-secret";
        find.Search("fixture-secret", revealMatch: false);
        Assert.False(find.HasMatches);

        panel.Connection.IsExpanded = true;
        panel.Port.Text = "65536";
        panel.Connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(model.Localization["Obs_InvalidPort"], panel.Error.Text);
        panel.Port.Text = "4455";
        panel.Password.Clear();
        panel.Connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(model.Localization["Obs_InvalidPassword"], panel.Error.Text);

        panel.Password.Password = "fixture-secret";
        panel.ShowConnection(new(ObsStatus.Connecting), 4455, true);
        Assert.Empty(panel.Password.Password);
        Assert.Equal(Visibility.Collapsed, panel.Fields.Visibility);
        Assert.Equal(Visibility.Collapsed, panel.Error.Visibility);
        Assert.Equal(Visibility.Collapsed, panel.Retry.Visibility);
        Assert.Equal(model.Localization["Obs_Forget"], panel.Disconnect.Content);
        panel.ShowConnection(new(ObsStatus.Unavailable), 4455, false);
        Assert.Equal(Visibility.Visible, panel.Retry.Visibility);
        Assert.Equal(model.Localization["Obs_Disconnect"], panel.Disconnect.Content);
        panel.ShowConnection(new(ObsStatus.AuthenticationFailed), 4488, true);
        Assert.Equal(Visibility.Visible, panel.Fields.Visibility);
        Assert.True(panel.Remember.IsChecked);
        Assert.Equal("4488", panel.Port.Text);
        Assert.Empty(panel.Password.Password);
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task ObsConnectionFitsCompactSettingsInEveryLanguage(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var root = (FrameworkElement)window.Content;
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var panel = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<ObsConnectionPanel>());
        panel.Connection.IsExpanded = true;
        foreach (var option in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            var previous = root.FlowDirection;
            model.SettingsLanguageDraft = option.Code;
            WpfWindowLayout.RemeasureIfMirrored(root, previous);
            panel.ShowConnection(new(ObsStatus.Disabled), 4455, false);
            await Layout(window, 414, 760);
            WpfVisualAssertions.ObsFieldLabels(panel);
            Assert.Equal(model.Localization["Obs_Password"], AutomationProperties.GetName(panel.Password));
            Assert.InRange(panel.Password.ActualWidth, 80, viewer.ViewportWidth);
            AssertVisible(panel.Port, panel);
            AssertVisible(panel.Password, panel);
            AssertVisible(panel.Connect, panel);
            AssertVisible(Assert.IsType<TextBlock>(panel.Remember.Content), panel.Remember);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 75);
            await Layout(window, 414, 760);
            WpfWindowLayout.Capture(root, $"obs-settings-{theme}-{option.Code}.png", "AUDIOPILOT_OBS_SHOTS");

            panel.ShowConnection(new(ObsStatus.Connected, Streaming: true, Recording: true, Paused: true, Reconnecting: true), 4455, true);
            await Layout(window, 414, 760);
            Assert.Equal(model.Localization["Obs_Connected"], panel.Status.Text);
            Assert.Equal(model.Localization["Obs_Reconnecting"], panel.StreamState.Text);
            Assert.Equal(model.Localization["Obs_Paused"], panel.RecordingState.Text);
            AssertVisible(panel.Disconnect, panel);
            panel.ShowConnection(new(ObsStatus.SessionInvalidated), 4455, true);
            await Layout(window, 414, 760);
            Assert.Equal(model.Localization["Obs_SessionInvalidated"], panel.Status.Text);
            Assert.Equal(Visibility.Collapsed, panel.RecordingState.Visibility);
            Assert.Equal(Visibility.Collapsed, panel.StreamState.Visibility);
            AssertVisible(panel.Status, panel);
            AssertVisible(panel.Retry, panel);
            AssertVisible(panel.Disconnect, panel);
            WpfVisualAssertions.NoBindingErrors(panel);
        }
    }, initialTab: 3);
}
