using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class AboutWindowTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task RendersBuildMetadata_UpdatesLiveOnLanguageChange_AndHandlesActions(AppTheme theme) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previousResources = app.Resources;
        app.Resources = CreateThemeResources(theme);

        using var baseDir = new TestScopedDirectory(nameof(AboutWindowTests));
        string licensesDir = Path.Combine(baseDir.Root, "licenses");
        Directory.CreateDirectory(licensesDir);
        File.WriteAllText(Path.Combine(baseDir.Root, "README.txt"), "AudioPilot README");

        var localization = new LocalizationService("en");
        var buildInfo = new AppBuildInformation("1.0.0", "1.0.0+abcdef1234567890", "abcdef1234567890", "Release", "Windows 11", "X64", "X64", ".NET 11.0", "Self-contained");
        string? copied = null;
        var openedTargets = new List<string>();
        int readmeOpens = 0;
        int helpOpens = 0;

        var window = new AboutWindow(
            localization,
            buildInfo,
            copyText: text => copied = text,
            openTarget: target => { openedTargets.Add(target); return true; },
            openReadme: () => { readmeOpens++; return true; },
            openHelp: () => { helpOpens++; return true; },
            baseDirectory: baseDir.Root,
            shutdownToken: TestContext.Current.CancellationToken);
        try
        {
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(470, 560));
            content.Arrange(new Rect(0, 0, 470, 560));
            content.UpdateLayout();
            WpfVisualAssertions.NoBindingErrors(content);

            Assert.Equal("About AudioPilot", window.Title);
            Assert.Contains("1.0.0", ((TextBlock)window.FindName("SubtitleText")).Text, StringComparison.Ordinal);
            Assert.Contains("x64", ((TextBlock)window.FindName("SubtitleText")).Text, StringComparison.Ordinal);
            var buildRows = ((ItemsControl)window.FindName("BuildRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            Assert.Equal(4, buildRows.Count);
            Assert.Contains(buildRows, row => row.Key == "Commit" && row.Value == "abcdef1");
            Assert.Contains(buildRows, row => row.Key == "Deployment" && row.Value == "Self-contained (x64)");
            Assert.Contains(buildRows, row => row.Key == "Build configuration" && row.Value == "Release");
            Assert.Contains(buildRows, row => row.Key == ".NET runtime" && row.Value == ".NET 11.0");

            ((Button)window.FindName("CopyBuildInfoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(copied);
            Assert.Contains("abcdef1234567890", copied, StringComparison.Ordinal);
            Assert.Contains(".NET 11.0", copied, StringComparison.Ordinal);

            ((Button)window.FindName("UserGuideButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)window.FindName("WebsiteButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)window.FindName("GitHubButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)window.FindName("LicensesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)window.FindName("OpenReadmeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible, ((Button)window.FindName("OpenReadmeButton")).Visibility);
            ApplicationCommands.Help.Execute(null, window);

            Assert.Equal(
                [AppConstants.Links.UserGuideUrl, AppConstants.Links.WebsiteUrl, AppConstants.Links.RepositoryUrl, licensesDir],
                openedTargets);
            Assert.Equal(1, readmeOpens);
            Assert.Equal(1, helpOpens);

            localization.SetLanguage("es");
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal("Acerca de AudioPilot", window.Title);
            ((Button)window.FindName("WebsiteButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(AppConstants.Links.WebsiteUrl + "es/", openedTargets[^1]);
            Assert.Contains("Versión 1.0.0", ((TextBlock)window.FindName("SubtitleText")).Text, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            app.Resources = previousResources;
        }
    });

    [Fact]
    public void ResolveLicensesTarget_FallsBackToOnlineLicenseWhenLocalDirectoryMissing()
    {
        string target = AboutWindow.ResolveLicensesTarget(@"C:\DoesNotExist\AudioPilot", static _ => false);
        Assert.Equal(AppConstants.Links.RepositoryUrl + "/blob/main/LICENSE", target);
    }

    [Fact]
    public Task OpenReadmeButton_IsCollapsedWhenLocalReadmeMissing() => SharedStaDispatcherHost.RunAsync(() =>
    {
        Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previousResources = app.Resources;
        app.Resources = CreateThemeResources(AppTheme.Dark);
        using var baseDir = new TestScopedDirectory(nameof(OpenReadmeButton_IsCollapsedWhenLocalReadmeMissing));
        var window = new AboutWindow(new LocalizationService("en"), baseDirectory: baseDir.Root, shutdownToken: TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("OpenReadmeButton")).Visibility);
        }
        finally
        {
            window.Close();
            app.Resources = previousResources;
        }
        return Task.CompletedTask;
    });

    private static ResourceDictionary CreateThemeResources(AppTheme theme)
    {
        var resources = new ResourceDictionary();
        string file = theme == AppTheme.Light ? "LightTheme.xaml" : "DarkTheme.xaml";
        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/AudioPilot;component/Themes/{file}", UriKind.Relative),
        });
        return resources;
    }
}
