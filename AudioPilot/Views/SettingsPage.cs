using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AudioPilot.Views;

/// <summary>Keep the top of Settings usable while building the sections below it.</summary>
public sealed class SettingsPage : StackPanel
{
    private DispatcherOperation? _pending;
    private UserControl[]? _prepared;
    internal bool IsComplete { get; private set; }

    public SettingsPage() => IsVisibleChanged += (_, e) => Schedule(e.NewValue is true);

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        Schedule(VisualParent != null);
    }

    private void Schedule(bool attached)
    {
        _pending?.Abort();
        _pending = null;
        if (attached && !IsComplete && !Dispatcher.HasShutdownStarted)
            _pending = Dispatcher.BeginInvoke(DispatcherPriority.Background, Prepare);
    }

    private void Prepare()
    {
        _prepared ??= CreateSections();
        // Allow input between construction and binding/layout. Attach together so the
        // scrollbar extent changes only once and the tab order is always contiguous.
        _pending = Dispatcher.BeginInvoke(DispatcherPriority.Background, AppendSections);
    }

    private static UserControl[] CreateSections() =>
        [new SettingsDeviceSwitchingPanel(), new SettingsRoutinesPanel(), new SettingsShortcutsPanel(), new SettingsSystemPanel()];

    private void AppendSections()
    {
        _pending = null;
        IsComplete = true;
        foreach (var section in _prepared ?? CreateSections())
            Children.Add(section);
        _prepared = null;
    }

    internal void EnsureComplete()
    {
        if (IsComplete) return;
        _pending?.Abort();
        AppendSections();
        UpdateLayout();
    }

    internal void BringUpdatesIntoView()
    {
        EnsureComplete();
        var panel = Children.OfType<SettingsSystemPanel>().Single();
        if (AppDataPaths.IsPackagedDeployment()) panel.UpdatesHeading.BringIntoView();
        else panel.CheckNowButton.BringIntoView();
    }
}
