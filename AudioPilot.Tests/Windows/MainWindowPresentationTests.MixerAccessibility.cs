using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using AudioPilot.Controls;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    [Fact]
    public Task SavedGroupActionIsOnlyAvailableOnPlayback() => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        var groups = (Button)window.FindName("MixerGroupsButton");
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var rows = new List<AudioSessionItem>
        {
            new("Output Volume", 75, true, false, endpointId: "speakers", endpointName: "Desk speakers"),
            new("Input Volume", 90, false, true, endpointId: "usb", endpointName: "USB microphone"),
            new("System Sounds", 35, false, false, isSystemSounds: true),
            new("Browser", 50, false, false, processId: 1),
            new("Game", 60, false, false, processId: 2),
            new("Music player", 65, false, false, processId: 3),
            new("Voice chat", 80, false, false, processId: 4, isMuted: true),
        };
        var view = new System.Windows.Data.ListCollectionView(rows);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(AudioSessionItem.IsApplication)));
        ((ListBox)window.FindName("VolumeMixer")).ItemsSource = view;
        await Layout(window, 484, 440);
        viewer.ScrollToBottom();
        await Layout(window, 484, 440);
        Assert.Equal(Visibility.Visible, groups.Visibility);
        AssertVisible(groups, viewer);
        var mute = (FrameworkElement)window.FindName("MixerOutputMuteToggle");
        Assert.Equal(mute.TranslatePoint(default, viewer).Y, groups.TranslatePoint(default, viewer).Y, 1);
        Capture((FrameworkElement)window.Content, "playback-groups", 484, 440, 192);
        var appRow = rows[3];
        var nameButton = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<Button>(),
            button => button.Content is TextBlock text && text.Text == appRow.DisplayName);
        appRow.UpdateActiveDeviceUse(AudioSessionDeviceUse.Multiple);
        appRow.UpdateRouteCue("speakers");
        await Layout(window, 484, 440);
        string label = Assert.IsType<TextBlock>(nameButton.Content).Text;
        Assert.NotEqual(appRow.DisplayName, label);
        Assert.Equal(label, System.Windows.Automation.AutomationProperties.GetName(nameButton));
        model.SelectedSettingsTabIndex = 1;
        await Layout(window, 484, 440);
        Assert.Equal(Visibility.Collapsed, groups.Visibility);
    });

    [Fact]
    public Task MixerHeaderActionsAreAccessible_WithoutRealizingMoreRows() => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        var rows = await AddViewportRows(model.Mixer, 128);
        var master = new AudioSessionItem("Output Volume", 50, true, false, endpointId: "speaker", endpointName: "Desk speakers",
            endpointRole: NAudio.CoreAudioApi.Role.Multimedia);
        var microphone = new AudioSessionItem("Input Volume", 60, false, true, endpointId: "microphone", endpointName: "Desk microphone",
            endpointRole: NAudio.CoreAudioApi.Role.Communications);
        await model.Mixer.ApplyRefreshResultsAsync(model.Mixer.GetActiveRefreshGeneration(), null,
            [("master", master), ("mic", microphone)], null, TestContext.Current.CancellationToken);
        window.Height = 500;
        TestWindowFactory.ShowWindowForLayoutTest(window);
        await SettleMixer(window);
        var list = (MixerListBox)window.FindName("VolumeMixer");
        int realized = WpfVisualTree.Descendants(list).OfType<ListBoxItem>().Count();
        Assert.InRange(realized, 1, 64);
        var listPeer = UIElementAutomationPeer.CreatePeerForElement(list);
        var header = Assert.Single(listPeer.GetChildren().OfType<FrameworkElementAutomationPeer>(), peer => peer.Owner is MixerGroupHeader);
        Assert.Equal(AutomationControlType.Group, header.GetAutomationControlType());
        Invoke("Select apps");
        await SettleMixer(window);
        Assert.True(model.Mixer.IsSelectingApplications);
        model.Mixer.ToggleApplicationSelection(rows[0]);
        Assert.True(model.Mixer.SelectedApplicationCount > 0);
        var balance = (Button)window.FindName("MixerBalanceButton");
        Assert.Equal(Visibility.Collapsed, balance.Visibility);
        model.Mixer.ToggleApplicationSelection(rows[1]);
        await SettleMixer(window);
        Assert.Equal(Visibility.Visible, balance.Visibility);
        model.Mixer.ToggleApplicationSelection(rows[2]);
        await SettleMixer(window);
        Assert.Equal(Visibility.Collapsed, balance.Visibility);
        Invoke("Clear");
        await SettleMixer(window);
        Assert.Equal(0, model.Mixer.SelectedApplicationCount);
        Invoke("Select apps");
        await SettleMixer(window);
        Invoke("Done");
        await SettleMixer(window);
        Assert.False(model.Mixer.IsSelectingApplications);
        Assert.Equal(realized, WpfVisualTree.Descendants(list).OfType<ListBoxItem>().Count());
        Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
        Assert.Contains(WpfVisualTree.Descendants(list).OfType<TextBlock>(), text => text.Text == "Desk speakers");
        ((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(master)).BringIntoView();
        await SettleMixer(window);
        Capture((FrameworkElement)window.Content, "mixer-endpoints-English", 440, 500);
        model.SettingsLanguageDraft = "es";
        await SettleMixer(window);
        Assert.Contains(WpfVisualTree.Descendants(list).OfType<TextBlock>(), text => text.Text == "Desk speakers");
        Assert.Equal(128, model.Mixer.Sessions.Count(item => item.IsApplication));
        Capture((FrameworkElement)window.Content, "mixer-endpoints-Spanish", 440, 500);

        void Invoke(string name)
        {
            var action = Assert.Single(header.GetChildren(), peer => peer.GetName() == name);
            Assert.IsType<IInvokeProvider>(action.GetPattern(PatternInterface.Invoke), exactMatch: false).Invoke();
        }
    });
}
