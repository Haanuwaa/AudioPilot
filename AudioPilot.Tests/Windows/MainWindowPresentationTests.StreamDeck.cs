using System.Windows;
using System.Windows.Controls;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    private static readonly string[] DeckSearchTerms = ["Elgato", "Stream Deck", "Mobile", "phone"];

    [Fact]
    public void StreamDeckUsesStablePortableLauncherAndNeverSilentlyReplacesACustomChoice()
    {
        var temp = Directory.CreateTempSubdirectory("AudioPilot-Deck-");
        try
        {
            string local = temp.FullName;
            string root = Directory.CreateDirectory(Path.Combine(local, "音楽 🎧")).FullName;
            string app = Path.Combine(root, "app");
            string version = Directory.CreateDirectory(Path.Combine(app, "versions", "test")).FullName;
            File.WriteAllText(Path.Combine(app, "portable-layout.json"),
                """{"Schema":1,"DiagnosticId":"9b2699e404ea4ebcba94b2d742043978","Managed":true}""");
            string exe = Path.Combine(root, "AudioPilot.Cli.exe");
            var setup = new StreamDeckSetup(local, version, null);
            Assert.False(setup.Read().CanLink);
            File.WriteAllText(exe, "");
            var candidate = setup.Read();
            Assert.True(candidate.CanLink);
            Assert.Equal(exe, candidate.Path);
            var linked = setup.Change(candidate, true);
            Assert.True(linked.CanUndo);
            Assert.Equal("Deck_Selected", linked.Message);
            try
            {
                AppDataPaths.PackageOverride = ("AudioPilot.Test_x", local);
                Assert.Equal("Deck_Unavailable", setup.Read().Message);
                Assert.False(setup.Change(linked, false).CanUndo);
            }
            finally { AppDataPaths.PackageOverride = null; }
            Assert.Equal(linked, setup.Read());
            var other = new StreamDeckSetup(local, root, @"C:\Override.exe");
            Assert.Equal("Deck_Override", other.Change(linked, false).Message);
            File.Delete(exe);
            var stale = setup.Change(linked, false);
            Assert.Equal("Deck_Unavailable", stale.Message);
            Assert.True(stale.CanUndo);
            Assert.False(setup.Change(stale, false).CanUndo);
            // Invalid path characters should not leave the user with an unremovable selection.
            File.WriteAllText(Path.Combine(local, "AudioPilot.StreamDeck", "cli.txt"), "C:\\bad\0path\\AudioPilot.Cli.exe");
            var invalid = setup.Read();
            Assert.True(invalid.CanUndo);
            Assert.Empty(invalid.Path);
            Assert.False(setup.Change(invalid, false).CanUndo);
            var installed = Directory.CreateDirectory(Path.Combine(local, "AudioPilot")).FullName;
            File.WriteAllText(Path.Combine(installed, "AudioPilot.Cli.exe"), "");
            Assert.Equal("Deck_Default", new StreamDeckSetup(local, installed, null).Read().Message);
        }
        finally { temp.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task StreamDeckSettingsAreSearchableAndWrapAtCompactWidths(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var root = (FrameworkElement)window.Content;
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var panel = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<StreamDeckPanel>());
        var scope = (FrameworkElement)((TabControl)window.FindName("DeviceTabControl")).SelectedContent;
        using (var search = new SettingsFindController(scope, viewer))
        {
            search.Search("Stream Deck");
            Assert.Same(panel.Setup.Header, search.CurrentMatch);
            Assert.True(panel.Setup.IsExpanded);
        }
        using (var find = new SettingsFindController(panel, viewer))
        {
            foreach (string query in DeckSearchTerms)
            {
                find.Search(query);
                Assert.True(find.HasMatches, query);
            }
        }
        panel.Setup.IsExpanded = true;
        panel.Open.IsEnabled = true;
        panel.PackageError.Visibility = Visibility.Collapsed;
        foreach (var option in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            var previous = root.FlowDirection;
            model.SettingsLanguageDraft = option.Code;
            WpfWindowLayout.RemeasureIfMirrored(root, previous);
            panel.ShowState(new("Deck_Custom", @"D:\Audio Tools\音楽\AudioPilot\AudioPilot.Cli.exe", CanLink: true));
            await Layout(window, 414, 760);
            Assert.Equal(model.Localization["Deck_Open"], panel.Open.Content);
            Assert.Equal(model.Localization["Deck_Custom"], panel.Status.Text);
            AssertVisible(panel.Link, panel);
            AssertVisible(panel.Folder, panel);
            AssertVisible(panel.Open, panel);
            Assert.Equal(FlowDirection.LeftToRight, panel.Location.FlowDirection);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 40);
            await Layout(window, 414, 760);
            WpfWindowLayout.Capture(root, $"deck-{theme}-{option.Code}.png", "AUDIOPILOT_SETUP_SHOTS");
            panel.ShowState(new("Deck_Unavailable", @"D:\Missing\AudioPilot.Cli.exe", CanUndo: true));
            panel.PackageError.Visibility = Visibility.Visible;
            await Layout(window, 380, 610);
            AssertVisible(panel.Undo, panel);
            Assert.Equal(Visibility.Collapsed, panel.Link.Visibility);
            AssertVisible(panel.PackageError, panel);
            panel.PackageError.Visibility = Visibility.Collapsed;
            WpfVisualAssertions.NoBindingErrors(panel);
        }
    }, initialTab: 3);
}
