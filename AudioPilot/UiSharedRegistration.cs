namespace AudioPilot;

internal static class UiSharedRegistration
{
    private static int _initialized;

    internal static void Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
        {
            return;
        }

        WindowThemeHelper.ConfigureThemeDictionaries(
            "/AudioPilot;component/Themes/DarkTheme.xaml",
            "/AudioPilot;component/Themes/LightTheme.xaml",
            ["ListControls.xaml", "CommonControls.xaml", "ThemeStyles.xaml"]);
        BackgroundFocusResetHelper.RegisterBeforeClearFocusHook(MainWindowInteractionHelper.ReleaseHotkeyCapture);
    }
}
