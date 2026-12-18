using System.Windows.Media;

namespace AudioPilot.Services.UI
{
    internal interface IAppTrayIconService : IDisposable
    {
        bool IsReady { get; }
        bool EnsureVisible(ImageSource? icon = null, bool logFailure = true);
        void SetMicrophoneStatus(string? status) { }
        void Hide();
        Task<bool> ShowBalloonAsync(string title, string message, bool warning = false, Func<bool>? canShow = null, MainWindowOpenTarget clickTarget = MainWindowOpenTarget.Default);
        void BeginShutdown();
    }
}
