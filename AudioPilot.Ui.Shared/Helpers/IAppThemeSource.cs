using AudioPilot.Models;

namespace AudioPilot.Helpers;

/// <summary>Exposes the current application theme for window theme resolution without coupling to AppViewModel.</summary>
public interface IAppThemeSource
{
    AppTheme Theme { get; }
}
