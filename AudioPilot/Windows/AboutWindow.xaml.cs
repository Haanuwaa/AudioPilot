using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Services.Diagnostics;

namespace AudioPilot;

/// <summary>Minimal dialog displaying AudioPilot version, build metadata, license, and project reference links.</summary>
public partial class AboutWindow : Window
{
    private readonly LocalizationService _localization;
    private readonly AppBuildInformation _buildInformation;
    private readonly Action<string> _copyText;
    private readonly Func<string, bool> _openTarget;
    private readonly Func<bool> _openReadme;
    private readonly Func<bool> _openHelp;
    private readonly string _baseDirectory;
    private readonly CancellationTokenRegistration _shutdown;
    private bool _closed;

    internal AboutWindow(
        LocalizationService? localization = null,
        AppBuildInformation? buildInformation = null,
        Action<string>? copyText = null,
        Func<string, bool>? openTarget = null,
        Func<bool>? openReadme = null,
        Func<bool>? openHelp = null,
        string? baseDirectory = null,
        CancellationToken shutdownToken = default)
    {
        _localization = localization ?? LocalizationService.Default;
        _buildInformation = buildInformation ?? AppBuildInformation.Current;
        _copyText = copyText ?? Clipboard.SetText;
        _openTarget = openTarget ?? OpenShellTarget;
        _openReadme = openReadme ?? (() => AboutDocumentLauncher.TryOpen(Logger.Instance, nameof(AboutWindow)));
        _openHelp = openHelp ?? (() => AppHelp.TryOpen(Logger.Instance, nameof(AboutWindow), AppHelpTopic.None));
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;

        LocalizationContext.SetService(this, _localization);
        InitializeComponent();
        OpenReadmeButton.Visibility = File.Exists(Path.Combine(_baseDirectory, "README.txt"))
            ? Visibility.Visible
            : Visibility.Collapsed;
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        PropertyChangedEventManager.AddHandler(_localization, LanguageChanged, nameof(LocalizationService.Revision));
        RefreshLocalizedContent();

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

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed) return;
        RefreshLocalizedContent();
    }

    private void RefreshLocalizedContent()
    {
        SubtitleText.Text = _localization.FormatKey(
            "Ui_AboutSubtitle",
            _buildInformation.Version,
            _buildInformation.ProcessArchitecture.ToLowerInvariant());
        BuildRows.ItemsSource = _buildInformation.GetAboutSummaryRows(_localization);
    }

    private void SetStatus(LocalizedText text) => LocalizationContext.SetText(StatusText, System.Windows.Controls.TextBlock.TextProperty, text);

    private void OpenHelp_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_closed) return;
        try
        {
            if (!_openHelp())
            {
                SetStatus(new("Ui_HelpCouldNotBeOpened"));
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning(nameof(AboutWindow), "help-open-failed", nameof(OpenHelp_Executed), ex);
            SetStatus(new("Ui_HelpCouldNotBeOpened"));
        }
    }

    private void CopyBuildInfo_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        try
        {
            _copyText(_buildInformation.ToDisplayText());
            SetStatus(new("Diag_BuildInformationCopied"));
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning(nameof(AboutWindow), "build-info-copy-failed", nameof(CopyBuildInfo_Click), ex);
            SetStatus(new("Diag_BuildInformationCouldNotBeCopiedTry"));
        }
    }

    private void OpenUserGuide_Click(object sender, RoutedEventArgs e) => OpenExternalLink(AppConstants.Links.UserGuideUrl);
    private void OpenWebsite_Click(object sender, RoutedEventArgs e) => OpenExternalLink(AppConstants.Links.WebsiteFor(_localization));
    private void OpenGitHub_Click(object sender, RoutedEventArgs e) => OpenExternalLink(AppConstants.Links.RepositoryUrl);

    private void OpenLicenses_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        string target = ResolveLicensesTarget(_baseDirectory);
        try
        {
            SetStatus(new(_openTarget(target) ? "Ui_AboutLicensesOpened" : "Ui_AboutLicensesCouldNotBeOpened"));
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning(nameof(AboutWindow), "licenses-open-failed", nameof(OpenLicenses_Click), ex);
            SetStatus(new("Ui_AboutLicensesCouldNotBeOpened"));
        }
    }

    private void OpenReadme_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        try
        {
            SetStatus(new(_openReadme() ? "Diag_BuildReferenceOpened" : "Diag_TheBuildReferenceCouldNotBeOpened"));
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning(nameof(AboutWindow), "readme-open-failed", nameof(OpenReadme_Click), ex);
            SetStatus(new("Diag_TheBuildReferenceCouldNotBeOpened"));
        }
    }

    private void OpenExternalLink(string url)
    {
        if (_closed) return;
        try
        {
            if (!_openTarget(url))
            {
                SetStatus(new("Ui_AboutLinkCouldNotBeOpened"));
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning(nameof(AboutWindow), "external-link-open-failed", nameof(OpenExternalLink), ex);
            SetStatus(new("Ui_AboutLinkCouldNotBeOpened"));
        }
    }

    internal static string ResolveLicensesTarget(string baseDirectory, Func<string, bool>? directoryExists = null)
    {
        string localLicensesDirectory = Path.Combine(baseDirectory, "licenses");
        return (directoryExists ?? Directory.Exists)(localLicensesDirectory)
            ? localLicensesDirectory
            : AppConstants.Links.RepositoryUrl + "/blob/main/LICENSE";
    }

    private static bool OpenShellTarget(string target)
    {
        using Process? process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        return true;
    }
}
