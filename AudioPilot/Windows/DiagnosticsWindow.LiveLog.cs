using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Logging;

namespace AudioPilot;

public partial class DiagnosticsWindow
{
    private readonly Logger _liveLogger;
    private LiveLogSession? _liveSession;
    private DispatcherTimer? _liveTimer;
    private readonly SnapshotCollection<LiveLogRow> _visibleLogs = [];
    private LiveLogRow[] _liveRows = [];
    private long _liveCursor;
    private bool _livePaused;
    private bool _updatingSources;
    private LogLevel _liveMinimum;

    private void ActivityMode_Checked(object sender, RoutedEventArgs e)
    {
        bool live = sender == LiveMode;
        OperationsPage.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        LiveCount.Visibility = LivePage.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenLiveLog_Click(object sender, RoutedEventArgs e)
    {
        LiveMode.IsChecked = true;
        ActivityTab.IsChecked = true;
        LiveSearch.Focus();
    }

    private void LivePage_IsVisibleChanged(object _, DependencyPropertyChangedEventArgs e)
    {
        if (_closed || e.NewValue is not true)
        {
            StopLiveLog();
            return;
        }

        _liveSession = new(_liveLogger);
        LiveList.ItemsSource = _visibleLogs;
        _liveMinimum = _liveLogger.MinimumLevel;
        _liveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        _liveTimer.Tick += LiveTick;
        _liveTimer.Start();
        RefreshLiveView();
    }

    private void StopLiveLog()
    {
        if (_liveSession == null) return;
        _liveTimer!.Stop();
        _liveTimer.Tick -= LiveTick;
        _liveTimer = null;
        _liveSession.Dispose();
        _liveSession = null;
        _liveCursor = 0;
        _liveRows = [];
        _visibleLogs.Clear();
        _livePaused = false;
        LiveList.ItemsSource = null;
        LiveSource.SelectedIndex = LiveLevel.SelectedIndex = 0;
        while (LiveSource.Items.Count > 1) LiveSource.Items.RemoveAt(LiveSource.Items.Count - 1);
        ForgetLiveSearch();
        LiveFollow.IsChecked = true;
        LocalizationContext.SetText(LivePause, ContentControl.ContentProperty, new("Ui_Pause"));
    }

    private void LiveTick(object? sender, EventArgs e)
    {
        long previous = _liveCursor;
        // A minimized WPF window stays visible. Continue buffering, but defer layout until restore.
        bool defer = _livePaused || WindowState == WindowState.Minimized;
        if (_liveSession?.ReadChanges(ref _liveCursor, defer, out _liveMinimum) is not { } rows) return;
        _liveRows = rows;
        var sources = rows.Select(row => row.Source).ToHashSet(StringComparer.Ordinal);
        _updatingSources = true;
        try
        {
            // Aging out the last matching row must never broaden the filter or a subsequent copy.
            string? selected = rows.Length == 0 ? null : LiveSource.SelectedItem as string;
            for (int i = LiveSource.Items.Count - 1; i > 0; i--)
            {
                string item = (string)LiveSource.Items[i];
                if (!sources.Remove(item) && item != selected) LiveSource.Items.RemoveAt(i);
            }
            foreach (string source in sources.Order(StringComparer.OrdinalIgnoreCase)) LiveSource.Items.Add(source);
            if (LiveSource.SelectedIndex < 0) LiveSource.SelectedIndex = 0;
            if (_liveMinimum == LogLevel.None) ForgetLiveSearch();
        }
        finally { _updatingSources = false; }
        RefreshLiveView(previous);
    }

    private void LiveFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_updatingSources && _liveSession != null) RefreshLiveView();
    }

    private void RefreshLiveView(long previous = 0)
    {
        if (_liveSession == null) return;
        string query = LiveSearch.Text.Trim();
        string? source = LiveSource.SelectedItem as string;
        int level = LiveLevel.SelectedIndex - 1;
        // Refilter off the bound collection. A more specific query may match exactly the same rows.
        // For incoming bursts keep incremental updates while the user is inspecting older rows.
        if (previous == 0 || (_liveCursor - previous >= 128 && LiveFollow.IsChecked == true
            && LiveList.SelectedItems.Count == 0))
        {
            IReadOnlyList<LiveLogRow> matches = source == null && level < 0 && query.Length == 0
                ? _liveRows : MatchingRows(0, query, source, level).ToList();
            if (previous == 0 && LiveList.SelectedItems.Count > 0) LiveList.UnselectAll();
            if (!matches.SequenceEqual(_visibleLogs)) _visibleLogs.Replace(matches);
        }
        else
        {
            if (_liveRows.Length == 0 || (_visibleLogs.Count > 0 && _visibleLogs[^1].Sequence < _liveRows[0].Sequence))
                _visibleLogs.Clear();
            while (_visibleLogs.Count > 0 && _visibleLogs[0].Sequence < _liveRows[0].Sequence)
                _visibleLogs.RemoveAt(0);
            foreach (var row in MatchingRows(previous, query, source, level)) _visibleLogs.Add(row);
        }

        UpdateLiveControls();
    }

    private IEnumerable<LiveLogRow> MatchingRows(long previous, string query, string? source, int level)
    {
        Dictionary<LogLevel, bool>? levelMatches = null;
        // The cursor includes non-matches. Sparse searches need only examine new arrivals.
        foreach (var row in _liveRows)
        {
            if (row.Sequence <= previous || (source != null && source != row.Source) || (level >= 0 && (int)row.Level != level)) continue;
            if (query.Length > 0 && !row.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.Message.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                levelMatches ??= [];
                if (!levelMatches.TryGetValue(row.Level, out bool match))
                    levelMatches[row.Level] = match = _localization.FormatValue(row.Level).Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!match && !row.Time.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            }
            yield return row;
        }
    }

    private void UpdateLiveControls()
    {
        bool off = _liveMinimum == LogLevel.None;
        LiveCount.Text = _localization.FormatKey(_livePaused ? "Diag_LogPaused" : "Diag_LogCount", _visibleLogs.Count, _liveRows.Length);
        LiveEmpty.Text = _localization[off ? "Diag_LogOff" : _liveRows.Length == 0 ? "Diag_LogEmpty" : "Settings_FindNoMatches"];
        LiveEmpty.Visibility = _visibleLogs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        LiveCopy.IsEnabled = _visibleLogs.Count > 0;
        LiveClear.IsEnabled = _liveRows.Length > 0 || _livePaused;
        LivePause.IsEnabled = !off || _livePaused;
        FollowLatest();
    }

    private void FollowLatest()
    {
        if (LiveFollow.IsChecked == true && _visibleLogs.Count > 0) LiveList.ScrollIntoView(_visibleLogs[^1]);
    }

    private void LiveFollow_Click(object sender, RoutedEventArgs e) => FollowLatest();

    private void LiveList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportHeightChange != 0) FollowLatest();
        else if (e.VerticalChange < 0 && e.ExtentHeightChange == 0
            && e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 1)
            LiveFollow.IsChecked = false;
    }

    private void LivePause_Click(object sender, RoutedEventArgs e)
    {
        _livePaused = !_livePaused;
        LocalizationContext.SetText(LivePause, ContentControl.ContentProperty, new(_livePaused ? "Ui_Resume" : "Ui_Pause"));
        long previous = _liveCursor;
        LiveTick(null, EventArgs.Empty);
        if (previous == _liveCursor) UpdateLiveControls();
    }

    private void ForgetLiveSearch()
    {
        // Clear() alone leaves the previous session's query recoverable via Ctrl+Z.
        LiveSearch.IsUndoEnabled = false;
        LiveSearch.Clear();
        LiveSearch.IsUndoEnabled = true;
    }

    private void ClearLiveSearch_Click(object sender, RoutedEventArgs e)
    {
        LiveSearch.Clear();
        LiveSearch.Focus();
    }

    private void LiveClear_Click(object sender, RoutedEventArgs e)
    {
        _liveSession?.Clear();
        LiveTick(null, EventArgs.Empty);
    }

    private void LiveList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
        LiveCopy_Click(sender, e);
        e.Handled = true;
    }

    private void LiveCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _liveSession?.IsCurrent(_liveCursor) != true || _visibleLogs.Count == 0) return;
        try
        {
            var rows = LiveList.SelectedItems.Count == 0 ? _visibleLogs.AsEnumerable()
                : LiveList.SelectedItems.Cast<LiveLogRow>().OrderBy(row => row.Sequence);
            _copyText(string.Join(Environment.NewLine, rows.Select(row => row.DisplayText)));
            SetStatus(new("Diag_LogCopied"));
        }
        catch (Exception ex)
        {
            _liveLogger.Warning("DiagnosticsWindow", "live-copy-failed", nameof(LiveCopy_Click), ex);
            SetStatus(new("Diag_TheOperationCouldNotBeCopiedTry"));
        }
    }
}
