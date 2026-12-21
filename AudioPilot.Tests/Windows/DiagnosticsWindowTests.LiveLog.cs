using System.Windows;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests;

public sealed partial class DiagnosticsWindowTests
{
    [VisualIntegrationTheory]
    [Trait("Category", "Integration")]
    [Trait("Category", "VisualWpf")]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task LiveLogFiltersPausesCopiesAndReleasesRowsOnNavigation(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(theme);
            using var scope = TestLoggerScope.CreateInMemory("diagnostics.log", LogLevel.Info);
            var language = new LocalizationService("en");
            string? copy = null;
            var window = new DiagnosticsWindow(() => new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "History"),
                _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken,
                copyText: text => copy = text, localization: language, liveLogger: scope.Logger)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000,
                Width = 480,
                Height = 480,
            };
            void Tick() => TestPrivateAccess.InvokeNonPublic(window, "LiveTick", null, EventArgs.Empty);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                window.Show();
                Assert.True(window.OperationsMode.IsChecked);
                scope.Logger.Info("A", "earlier");
                Click(window.OpenLiveLog);
                Assert.True(window.LivePage.IsVisible);
                scope.Logger.Info("A", "ready");
                scope.Logger.Warning("B", "lost connection");
                Tick();
                Assert.Equal(2, window.LiveList.Items.Count);
                window.LiveLevel.SelectedIndex = 4;
                Assert.Single(window.LiveList.Items);
                window.LiveLevel.SelectedIndex = 0;
                window.LiveSource.SelectedItem = "A";
                Click(window.LiveCopy);
                Assert.Contains("ready", copy);
                Assert.DoesNotContain("connection", copy);
                window.LiveSource.SelectedIndex = 0;
                window.LiveSearch.Text = "LOST";
                Assert.Single(window.LiveList.Items);
                Click(window.LivePause);
                scope.Logger.Info("B", "lost again");
                Tick();
                language.SetLanguage("es");
                window.UpdateLayout();
                Assert.Equal(language["Ui_Resume"], window.LivePause.Content);
                Assert.Equal(0, window.DiagnosticsViewport.ScrollableHeight);
                Assert.Single(window.LiveList.Items);
                Click(window.LivePause);
                Assert.Equal(2, window.LiveList.Items.Count);
                window.LiveList.SelectedIndex = 1;
                Click(window.LiveCopy);
                Assert.Contains("again", copy);
                Assert.DoesNotContain("connection", copy);
                copy = null;
                scope.Logger.MinimumLevel = LogLevel.None;
                Click(window.LiveCopy);
                Assert.Null(copy);
                Tick();
                Assert.Empty(window.LiveList.Items);
                Assert.Equal(language["Diag_LogOff"], window.LiveEmpty.Text);
                Assert.Empty(window.LiveSearch.Text);
                Assert.False(window.LiveSearch.CanUndo);
                scope.Logger.MinimumLevel = LogLevel.Info;
                scope.Logger.Info("A", "lost");
                Tick();
                Assert.Single(window.LiveList.Items);
                Click(window.LiveClear);
                Assert.Empty(window.LiveList.Items);
                window.LiveSearch.Clear();
                for (int i = 0; i < 1100; i++) scope.Logger.Info("A", $"burst {i}");
                Tick();
                Assert.Equal(LiveLogSession.Capacity, window.LiveList.Items.Count);
                window.LiveSearch.Text = "bur";
                var changes = 0;
                ((System.Collections.Specialized.INotifyCollectionChanged)window.LiveList.Items).CollectionChanged += (_, _) => changes++;
                window.LiveList.SelectedIndex = 1;
                window.LiveSearch.Text = "burst";
                Assert.Equal(0, changes);
                Assert.Empty(window.LiveList.SelectedItems);
                window.LiveSearch.Text = "burst 10";
                Assert.Equal(1, changes);
                Assert.Equal(110, window.LiveList.Items.Count);
                window.LiveSearch.Text = language.FormatValue(LogLevel.Info);
                Assert.Equal(LiveLogSession.Capacity, window.LiveList.Items.Count);
                window.LiveSearch.Clear();
                var selected = window.LiveList.SelectedItem = window.LiveList.Items[900];
                for (int i = 0; i < 150; i++) scope.Logger.Warning("B", $"update {i}");
                Tick();
                Assert.Same(selected, window.LiveList.SelectedItem);
                Assert.Equal("update 149", Assert.IsType<LiveLogRow>(window.LiveList.Items[^1]).Message);
                window.LiveSource.SelectedItem = "B";
                for (int i = 0; i < LiveLogSession.Capacity; i++) scope.Logger.Info("A", "unrelated");
                Tick();
                Assert.Equal("B", window.LiveSource.SelectedItem);
                Assert.Empty(window.LiveList.Items);
                Assert.False(window.LiveCopy.IsEnabled);
                scope.Logger.Info("B", "returned");
                Tick();
                Assert.Equal("returned", Assert.IsType<LiveLogRow>(Assert.Single(window.LiveList.Items)).Message);
                window.LiveSearch.Text = "sensitive query";
                scope.Logger.Info("B", "sensitive query matches now");
                Tick();
                Assert.Single(window.LiveList.Items);
                window.OverviewTab.IsChecked = true;
                Assert.Null(window.LiveList.ItemsSource);
                Assert.Null(TestPrivateAccess.GetField(window, "_liveSession"));
                Assert.Null(TestPrivateAccess.GetField(window, "_liveTimer"));
                Assert.Empty(window.LiveSearch.Text);
                window.ActivityTab.IsChecked = true;
                Assert.False(window.LiveSearch.CanUndo);
                Assert.Empty(window.LiveList.Items);
                Assert.Equal(0, window.LiveSource.SelectedIndex);
                return Task.CompletedTask;
            }
            finally
            {
                window.Close();
                app.Resources = previous;
            }
        });
}
