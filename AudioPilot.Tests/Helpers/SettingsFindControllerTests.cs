using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Tests.Helpers;

[Collection("WpfApplicationIsolation")]
public sealed class SettingsFindControllerTests
{
    [Fact]
    public Task SearchRevealsOffscreenListMatchesWithoutChangingSelection() =>
        SharedStaDispatcherHost.RunAsync(async () =>
        {
            using var source = new HwndSource(new HwndSourceParameters("Hidden list find")
            {
                Width = 360,
                Height = 200,
                PositionX = -32000,
                PositionY = -32000,
                WindowStyle = unchecked((int)0x80000000),
            });
            var list = new ListBox { Height = 120, ItemsSource = Enumerable.Range(0, 200).ToArray(), SelectedIndex = 0 };
            var scope = new StackPanel();
            scope.Children.Add(list);
            var viewer = new ScrollViewer { Content = scope };
            source.RootVisual = viewer;
            viewer.UpdateLayout();
            using var find = new SettingsFindController(scope, viewer, searchableList: new(list, item => $"Routine {item}"));
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(199));
            find.Search("Routine 199");
            Assert.True(find.HasMatches);
            await viewer.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(199));
            Assert.Equal(0, list.SelectedIndex);
            find.Search("Routine 100");
            find.Clear();
            await viewer.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(100));
        });

    [Fact]
    public async Task SearchUsesLabelsAndHelp_RevealsCollapsedControls_AndPreservesTheirValues()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var scope = new StackPanel();
            LocalizationContext.SetService(scope, LocalizationService.English);
            var hiddenPanel = new StackPanel { Visibility = Visibility.Collapsed };
            hiddenPanel.Children.Add(new Button { Content = "Seek duration" });
            scope.Children.Add(hiddenPanel);
            scope.Children.Add(new CheckBox { Content = "Seek duration", Visibility = Visibility.Hidden });
            var row = new StackPanel();
            row.Children.Add(new Label { Content = "Seek duration" });
            var field = new TextBox { Text = "30s" };
            row.Children.Add(field);
            var help = new HoverInfoPopupBehavior { Text = "Skip forward and backward by this duration." };
            Interaction.GetBehaviors(field).Add(help);
            var expander = new Expander { Header = "Seek", Content = row };
            scope.Children.Add(expander);
            var privacy = new CheckBox { Content = "Redact sensitive log content" };
            AutomationProperties.SetHelpText(privacy, "Protect private names and paths.");
            scope.Children.Add(privacy);
            using var find = new SettingsFindController(scope, new ScrollViewer { Content = scope });
            try
            {
                find.Search("seek duration");
                Assert.Same(field, find.CurrentMatch);
                Assert.True(expander.IsExpanded);
                Assert.Equal("1 of 1", find.Status);
                await scope.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("30s", field.Text);
                find.Search("private paths");
                Assert.Same(privacy, find.CurrentMatch);
                Assert.False(expander.IsExpanded);
                find.Search("not a setting");
                Assert.False(find.HasMatches);
                Assert.Null(find.CurrentMatch);
                find.Clear();
                Assert.Equal("30s", field.Text);
                Assert.False(expander.IsExpanded);
            }
            finally { Interaction.GetBehaviors(field).Remove(help); }
        });
    }

    [Fact]
    public void TurkishSearchMatchesDottedAndDotlessIAlongsideMidi()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var scope = new StackPanel();
            LocalizationContext.SetService(scope, new LocalizationService("tr"));
            var midi = new CheckBox { Content = "MIDI giriş ve çıkış" };
            scope.Children.Add(midi);
            using var find = new SettingsFindController(scope, new ScrollViewer { Content = scope });
            find.Search("midi GİRİŞ ÇIKIŞ", revealMatch: false);
            Assert.Same(midi, find.CurrentMatch);
            find.Search("midi ses", revealMatch: false);
            Assert.False(find.HasMatches);
        });
    }

    [Fact]
    public void SpanishSearchIgnoresAccentsAndLocalizesItsStatus()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var scope = new StackPanel();
            LocalizationContext.SetService(scope, new LocalizationService("es"));
            var microphone = new CheckBox { Content = "Silenciar micrófono" };
            scope.Children.Add(microphone);
            using var find = new SettingsFindController(scope, new ScrollViewer { Content = scope });
            find.Search("SILENCIAR MICROFONO", revealMatch: false);
            Assert.Same(microphone, find.CurrentMatch);
            Assert.Equal("1 de 1", find.Status);
            find.Search("inexistente");
            Assert.Equal("Sin resultados", find.Status);
        });
    }

    [Fact]
    public async Task FindCentersExpandedMatches_AndClampsAtThePageEdges()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            using var source = new HwndSource(new HwndSourceParameters("Hidden settings find layout")
            {
                Width = 360,
                Height = 180,
                PositionX = -32000,
                PositionY = -32000,
                WindowStyle = unchecked((int)0x80000000),
            });
            var first = new CheckBox { Content = "First setting", Height = 24 };
            var middle = new TextBox { Height = 40, Margin = new Thickness(0, 100, 0, 100) };
            AutomationProperties.SetName(middle, "Middle setting");
            var expander = new Expander { Header = "Details", Content = middle };
            ExpanderScrollBehavior.SetRevealOnToggle(expander, true);
            var last = new Button { Content = "Last setting", Height = 28 };
            var scope = new StackPanel();
            scope.Children.Add(first);
            scope.Children.Add(new Border { Height = 300 });
            scope.Children.Add(expander);
            scope.Children.Add(new Border { Height = 300 });
            scope.Children.Add(last);
            var viewer = new ScrollViewer { Content = scope, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            source.RootVisual = viewer;
            using var find = new SettingsFindController(scope, viewer);
            try
            {
                await LayoutAsync();
                find.Search("setting");
                await LayoutAsync();
                Assert.Same(first, find.CurrentMatch);
                Assert.Equal(0, viewer.VerticalOffset);

                find.Move(1);
                await LayoutAsync();
                Assert.True(expander.IsExpanded);
                Assert.Same(middle, find.CurrentMatch);
                double midpoint = middle.TranslatePoint(new Point(0, middle.ActualHeight / 2), scope).Y - viewer.VerticalOffset;
                Assert.InRange(Math.Abs(midpoint - viewer.ViewportHeight / 2), 0, 1);

                find.Move(1);
                await LayoutAsync();
                Assert.Same(last, find.CurrentMatch);
                Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset);

                find.Move(1);
                await LayoutAsync();
                Assert.Same(first, find.CurrentMatch);
                Assert.Equal(0, viewer.VerticalOffset);

                find.Move(-1);
                await LayoutAsync();
                Assert.Same(last, find.CurrentMatch);
                Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset);

                find.DismissHighlight();
                viewer.ScrollToVerticalOffset(400);
                await LayoutAsync();
                double beforeClear = viewer.VerticalOffset;
                find.Clear();
                await LayoutAsync();
                Assert.False(expander.IsExpanded);
                Assert.Equal(beforeClear, viewer.VerticalOffset);
            }
            finally
            {
                ExpanderScrollBehavior.SetRevealOnToggle(expander, false);
                source.RootVisual = null;
            }

            async Task LayoutAsync()
            {
                viewer.Measure(new Size(360, 180));
                viewer.Arrange(new Rect(0, 0, 360, 180));
                viewer.UpdateLayout();
                await viewer.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                viewer.UpdateLayout();
            }
        });
    }

    [Fact]
    public async Task NextAndPreviousWrap_AndDisposalCancelsPendingReveal()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var scope = new StackPanel();
            var first = new CheckBox { Content = "Output roles" };
            var second = new CheckBox { Content = "Input roles" };
            scope.Children.Add(first); scope.Children.Add(second);
            var find = new SettingsFindController(scope, new ScrollViewer { Content = scope });
            find.Search("roles");
            Assert.Same(first, find.CurrentMatch);
            find.Move(-1);
            Assert.Same(second, find.CurrentMatch);
            find.Move(1);
            Assert.Same(first, find.CurrentMatch);
            find.Dispose();
            await scope.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Null(find.CurrentMatch);
            Assert.Equal(Visibility.Visible, first.Visibility);
            Assert.Equal(Visibility.Visible, second.Visibility);
        });
    }

    [Fact]
    public void SearchFindsToggleButtons_FirstNextRevealsIndexZeroAfterUnrevealedSearch_AndManualExpanderTogglePersists()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var scope = new StackPanel();
            LocalizationContext.SetService(scope, LocalizationService.English);
            var rolePill = new ToggleButton { Content = "Communications" };
            var hiddenInput = new TextBox();
            AutomationProperties.SetName(hiddenInput, "Communications shortcut");
            var expander = new Expander { Header = "Audio", Content = hiddenInput, IsExpanded = false };
            scope.Children.Add(rolePill);
            scope.Children.Add(expander);

            using var find = new SettingsFindController(scope, new ScrollViewer { Content = scope });
            find.Search("Communications", revealMatch: false);
            Assert.True(find.HasMatches);
            Assert.Same(rolePill, find.CurrentMatch);

            // First Move(+1) after an unrevealed search reveals index 0 instead of skipping to index 1.
            find.Move(1);
            Assert.Same(rolePill, find.CurrentMatch);
            find.Move(1);
            Assert.Same(hiddenInput, find.CurrentMatch);
            Assert.True(expander.IsExpanded);

            // Manually collapsing and re-expanding transfers ownership back to the user so Clear() preserves it.
            expander.IsExpanded = false;
            expander.IsExpanded = true;
            find.Clear();
            Assert.True(expander.IsExpanded);
        });
    }

    [Fact]
    public void ConsecutiveSearchesSharingExpander_AvoidCollapseAndReexpand()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var scope = new StackPanel();
            LocalizationContext.SetService(scope, LocalizationService.English);
            var row = new StackPanel();
            row.Children.Add(new Label { Content = "Seek duration" });
            var field = new TextBox { Text = "10s" };
            row.Children.Add(field);
            var expander = new Expander { Header = "Seek", Content = row, IsExpanded = false };
            scope.Children.Add(expander);

            int collapseCount = 0;
            expander.Collapsed += (_, _) => collapseCount++;

            using var find = new SettingsFindController(scope, new ScrollViewer { Content = scope });
            find.Search("seek");
            Assert.Same(field, find.CurrentMatch);
            Assert.True(expander.IsExpanded);
            Assert.Equal(0, collapseCount);

            find.Search("seek dur");
            Assert.Same(field, find.CurrentMatch);
            Assert.True(expander.IsExpanded);
            Assert.Equal(0, collapseCount);

            find.Search("seek duration");
            Assert.Same(field, find.CurrentMatch);
            Assert.True(expander.IsExpanded);
            Assert.Equal(0, collapseCount);

            find.Clear();
            Assert.False(expander.IsExpanded);
            Assert.Equal(1, collapseCount);
        });
    }
}
