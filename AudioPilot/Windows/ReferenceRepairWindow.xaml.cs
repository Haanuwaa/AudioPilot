using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;
using Microsoft.Win32;

namespace AudioPilot;

public partial class ReferenceRepairWindow : Window
{
    private sealed record Entry(MissingReference Reference, string Name)
    {
        public System.Windows.Media.Geometry Icon => Reference.Kind switch
        {
            ReferenceKind.Output => AppMenuGlyphs.Output,
            ReferenceKind.Input => AppMenuGlyphs.Input,
            _ => AppMenuGlyphs.Window,
        };
    }
    private readonly LocalizationService _language;
    private readonly ReferenceRepair _scan;
    private readonly Func<MissingReference, string, Task<string?>> _apply;
    private bool _saving;
    private bool _closed;

    internal ReferenceRepairWindow(ReferenceRepair scan, IReadOnlyList<MissingReference> issues, LocalizationService language,
        Func<MissingReference, string, Task<string?>> apply)
    {
        _scan = scan;
        _language = language;
        _apply = apply;
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        Apps.TargetTextBox.TextChanged += (_, _) => UpdateApply();
        Sources.ItemsSource = issues.Select(item => new Entry(item,
            $"{language[item.Kind switch { ReferenceKind.Input => "Common_Input", ReferenceKind.Output => "Common_Output", _ => "Ui_App" }]} · {item.Name}")).ToList();
        Sources.SelectedIndex = 0;
        FocusManager.SetFocusedElement(this, Sources);
    }

    private string Target => Apps.Visibility == Visibility.Visible ? Apps.TargetPath.Trim() : (Devices.SelectedItem as CycleDevice)?.Id ?? "";

    private void Sources_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Sources.SelectedItem is not Entry entry) return;
        var item = entry.Reference;
        OldTarget.Text = item.Target;
        ReferenceStatus.Text = _language[item.Status switch
        {
            "ambiguous" => "Repair_Ambiguous",
            "unknown" => "Diag_Unknown",
            _ => "Tray_Unavailable",
        }];
        bool app = item.Kind == ReferenceKind.Application;
        Hint.Text = _language[app ? "Repair_AppHint" : "Repair_Hint"];
        Apps.Visibility = app ? Visibility.Visible : Visibility.Collapsed;
        Apps.TargetPath = "";
        Devices.Visibility = NewTarget.Visibility = app ? Visibility.Collapsed : Visibility.Visible;
        Devices.SelectedIndex = -1;
        Devices.ItemsSource = app ? null : _scan.Devices(item.Kind);
        NewTarget.Text = "";
        Affected.Text = _language.FormatKey("Repair_Impact", item.Uses.Count);
        Usages.ItemsSource = item.Uses.Select(use => "• " + use.Describe(_language)).ToList();
        UpdateApply();
    }

    private void Devices_Changed(object sender, SelectionChangedEventArgs e)
    {
        NewTarget.Text = Target;
        UpdateApply();
    }

    private void UpdateApply()
    {
        if (_saving || Sources.SelectedItem is not Entry entry) return;
        bool incomplete = entry.Reference.Kind != ReferenceKind.Application &&
            Devices.ItemsSource is AudioDeviceInventory { IsComplete: false };
        Apply.IsEnabled = !incomplete && !string.IsNullOrWhiteSpace(Target)
            && (entry.Reference.Identity != ReferenceIdentity.Id || !string.Equals(Target, entry.Reference.Target, StringComparison.OrdinalIgnoreCase));
        Error.Text = incomplete ? _language["Repair_Incomplete"]
            : entry.Reference.Kind == ReferenceKind.Application || Devices.Items.Count > 0 ? ""
            : _language[entry.Reference.Kind == ReferenceKind.Output ? "Picker_NoOutput" : "Picker_NoInput"];
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || !Apply.IsEnabled || Sources.SelectedItem is not Entry entry) return;
        _saving = true;
        Details.IsEnabled = Apply.IsEnabled = Dismiss.IsEnabled = false;
        Error.Text = _language["Diag_Saving"];
        try
        {
            string? failure = await _apply(entry.Reference, Target);
            if (_closed) return;
            if (failure == null)
            {
                _saving = false;
                DialogResult = true;
            }
            else Error.Text = _language[failure];
        }
        catch (OperationCanceledException) { if (!_closed) Error.Text = ""; }
        catch (Exception) { Error.Text = _language["Repair_Error"]; }
        finally
        {
            _saving = false;
            if (!_closed) Details.IsEnabled = Apply.IsEnabled = Dismiss.IsEnabled = true;
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_saving) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }

    private void Browse(object sender, AppTargetPickerActionEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = _language["Routine_ExecutableTitle"],
                Filter = _language["Routine_ExecutableFilter"],
                CheckFileExists = true,
                RestoreDirectory = true,
            };
            if (dialog.ShowDialog(this) == true) Apps.TargetPath = dialog.FileName;
        }
        catch (Exception) { Error.Text = _language["Repair_Error"]; }
    }

    private void PickRunning(object sender, AppTargetPickerActionEventArgs e)
    {
        try
        {
            var picker = new RunningAppPickerWindow(new RunningAppPickerViewModel([]),
                token => Task.Run(() => RunningApplicationDiscovery.Discover(), token), loadOnOpen: true, preferredTargetPath: Target);
            LocalizationContext.SetService(picker, _language);
            if (DialogWindowHelper.ShowOwnedDialog(picker, this) == true) Apps.TargetPath = picker.SelectedTargetPath;
        }
        catch (Exception) { Error.Text = _language["Repair_Error"]; }
    }

    private void PickPackaged(object sender, AppTargetPickerActionEventArgs e)
    {
        try
        {
            var picker = new PackagedAppPickerWindow(new PackagedAppPickerViewModel([]),
                () => Task.Run(() =>
                {
                    AudioDeviceHelper.ClearPackagedAppInventoryCache();
                    return AudioDeviceHelper.GetInstalledPackagedApps();
                }),
                initialLoad: () => Task.Run(AudioDeviceHelper.GetInstalledPackagedApps), preferredAppUserModelId: Target);
            LocalizationContext.SetService(picker, _language);
            if (DialogWindowHelper.ShowOwnedDialog(picker, this) == true) Apps.TargetPath = picker.SelectedAppUserModelId;
        }
        catch (Exception) { Error.Text = _language["Repair_Error"]; }
    }
}
