using System.Windows;

namespace AudioPilot;

public partial class DiagnosticsWindow
{
    internal Action<bool, string?>? ReviewAudioState { get; set; }
    internal Func<string, bool>? CanReviewUndo { get; set; }

    private void ExplainAudio_Click(object sender, RoutedEventArgs e) => ReviewAudioState?.Invoke(false, null);
    private void RecentChanges_Click(object sender, RoutedEventArgs e) => ReviewAudioState?.Invoke(true, null);
    private void ReviewUndo_Click(object sender, RoutedEventArgs e)
    {
        if (OperationsList.SelectedItem is not DiagnosticsOperation selected) return;
        ReviewAudioState?.Invoke(true, selected.Id);
        if (CanReviewUndo?.Invoke(selected.Id) != true) ReviewUndo.Visibility = Visibility.Collapsed;
    }
}
