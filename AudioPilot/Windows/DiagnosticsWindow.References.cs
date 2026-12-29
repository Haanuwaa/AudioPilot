using System.Windows;

namespace AudioPilot;

public partial class DiagnosticsWindow
{
    internal Func<DiagnosticsWindow, CancellationToken, Task<string>>? ReviewReferences
    {
        get;
        set
        {
            field = value;
            ReviewReferencesButton.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private async void ReviewReferences_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || !ReviewReferencesButton.IsEnabled || ReviewReferences == null) return;
        ReviewReferencesButton.IsEnabled = false;
        SetStatus(new("Repair_Checking"));
        try
        {
            string result = await ReviewReferences(this, _lifetime.Token);
            if (_closed) return;
            RefreshReport();
            if (result.Length > 0) SetStatus(new(result));
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _liveLogger.Warning("DiagnosticsWindow", () => $"reference-review-failed error={ex.GetType().Name}");
            if (!_closed) SetStatus(new("Repair_Error"));
        }
        finally
        {
            if (!_closed) ReviewReferencesButton.IsEnabled = true;
        }
    }
}
