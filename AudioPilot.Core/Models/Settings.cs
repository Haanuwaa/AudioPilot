using System.Text.Json.Serialization;
using AudioPilot.Constants;

namespace AudioPilot.Models
{
    [JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
    public enum AppTheme
    {
        System,
        Light,
        Dark
    }

    [JsonConverter(typeof(JsonStringEnumConverter<OverlayPosition>))]
    public enum OverlayPosition
    {
        TopLeft,
        TopCenter,
        TopRight,
        BottomLeft,
        BottomCenter,
        BottomRight,
        Center
    }

    [JsonConverter(typeof(JsonStringEnumConverter<OverlayMonitorMode>))]
    public enum OverlayMonitorMode
    {
        Cursor,
        ActiveWindow,
        Primary
    }

    [JsonConverter(typeof(JsonStringEnumConverter<DeviceReferenceFileMode>))]
    public enum DeviceReferenceFileMode
    {
        Off,
        Plaintext,
        Hashed
    }

    [JsonConverter(typeof(JsonStringEnumConverter<StartupTrayBehavior>))]
    public enum StartupTrayBehavior
    {
        WindowsStartupOnly,
        Always,
        Never
    }

    [JsonConverter(typeof(JsonStringEnumConverter<CloseButtonBehavior>))]
    public enum CloseButtonBehavior
    {
        Exit,
        HideToTray
    }

    [JsonConverter(typeof(JsonStringEnumConverter<MinimizeButtonBehavior>))]
    public enum MinimizeButtonBehavior
    {
        HideToTray,
        MinimizeToTaskbar
    }

    [JsonConverter(typeof(JsonStringEnumConverter<TrayLeftClickAction>))]
    public enum TrayLeftClickAction
    {
        None,
        QuickMixer,
        QuickDevicePicker,
        ToggleWindow,
        SwitchOutput,
        SwitchInput,
        MuteOutput,
        MuteInput,
        Deafen,
        NowPlaying
    }

    public sealed class BluetoothReconnectAdvancedTuningSettings
    {
        public int MaxAttempts { get; set; } = AudioPilot.Constants.AppConstants.Bluetooth.ReconnectMaxAttemptsDefault;
        public int AttemptTimeoutMs { get; set; } = AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectAttemptTimeoutMs;
        public int CooldownMs { get; set; } = AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectCooldownMs;
        public int SuccessStabilizeWindowMs { get; set; } = AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessStabilizeWindowMs;
        public int CachedEndpointVisibilityProbeAttempts { get; set; } = AudioPilot.Constants.AppConstants.Bluetooth.CachedEndpointVisibilityProbeAttempts;
        public int CachedEndpointVisibilityProbeDelayMs { get; set; } = AudioPilot.Constants.AppConstants.Bluetooth.CachedEndpointVisibilityProbeDelayMs;
        public bool OnlyLikelyBluetoothEndpoints { get; set; } = AudioPilot.Constants.AppConstants.Bluetooth.OnlyLikelyBluetoothEndpointsDefault;

        public static BluetoothReconnectAdvancedTuningSettings Clone(BluetoothReconnectAdvancedTuningSettings? source)
        {
            if (source == null)
            {
                return new BluetoothReconnectAdvancedTuningSettings();
            }

            return new BluetoothReconnectAdvancedTuningSettings
            {
                MaxAttempts = source.MaxAttempts,
                AttemptTimeoutMs = source.AttemptTimeoutMs,
                CooldownMs = source.CooldownMs,
                SuccessStabilizeWindowMs = source.SuccessStabilizeWindowMs,
                CachedEndpointVisibilityProbeAttempts = source.CachedEndpointVisibilityProbeAttempts,
                CachedEndpointVisibilityProbeDelayMs = source.CachedEndpointVisibilityProbeDelayMs,
                OnlyLikelyBluetoothEndpoints = source.OnlyLikelyBluetoothEndpoints,
            };
        }
    }

    public sealed class SteamBigPictureAdvancedTuningSettings
    {
        public int MonitorDebounceMs { get; set; } = AudioPilot.Constants.AppConstants.Routines.SteamBigPictureMonitorDebounceMs;
        public int ConfirmationDelayMs { get; set; } = AudioPilot.Constants.AppConstants.Routines.SteamBigPictureConfirmationDelayMs;

        public static SteamBigPictureAdvancedTuningSettings Clone(SteamBigPictureAdvancedTuningSettings? source)
        {
            if (source == null)
            {
                return new SteamBigPictureAdvancedTuningSettings();
            }

            return new SteamBigPictureAdvancedTuningSettings
            {
                MonitorDebounceMs = source.MonitorDebounceMs,
                ConfirmationDelayMs = source.ConfirmationDelayMs,
            };
        }
    }

    public sealed class AdvancedTuningSettings
    {
        public int AutoSaveDebounceMs { get; set; } = AudioPilot.Constants.AppConstants.Timing.AutoSaveDebounceMs;
        public int OutputSwitchDebounceMs { get; set; } = AudioPilot.Constants.AppConstants.Timing.OutputSwitchDebounceMs;
        public int InputSwitchDebounceMs { get; set; } = AudioPilot.Constants.AppConstants.Timing.InputSwitchDebounceMs;
        public int ProcessMonitorFallbackIntervalMs { get; set; } = AudioPilot.Constants.AppConstants.Routines.ProcessMonitorFallbackIntervalMs;
        public BluetoothReconnectAdvancedTuningSettings BluetoothReconnect { get; set; } = new();
        public SteamBigPictureAdvancedTuningSettings SteamBigPicture { get; set; } = new();

        public static AdvancedTuningSettings Clone(AdvancedTuningSettings? source)
        {
            if (source == null)
            {
                return new AdvancedTuningSettings();
            }

            return new AdvancedTuningSettings
            {
                AutoSaveDebounceMs = source.AutoSaveDebounceMs,
                OutputSwitchDebounceMs = source.OutputSwitchDebounceMs,
                InputSwitchDebounceMs = source.InputSwitchDebounceMs,
                ProcessMonitorFallbackIntervalMs = source.ProcessMonitorFallbackIntervalMs,
                BluetoothReconnect = BluetoothReconnectAdvancedTuningSettings.Clone(source.BluetoothReconnect),
                SteamBigPicture = SteamBigPictureAdvancedTuningSettings.Clone(source.SteamBigPicture),
            };
        }
    }

    public sealed class DeviceSwitchingOutputSettings
    {
        public List<CycleDevice> CycleDevices { get; set; } = [];
        public List<string> SwitchRoles { get; set; } =
        [
            "Multimedia",
            "Communications",
            "Console"
        ];
        public bool MuteAllDefaults { get; set; }
        public bool HotkeysEnabled { get; set; } = true;
        public string SwitchHotkey { get; set; } = "";
        public string ReverseSwitchHotkey { get; set; } = "";

        public static DeviceSwitchingOutputSettings Clone(DeviceSwitchingOutputSettings? source)
        {
            if (source == null)
            {
                return new DeviceSwitchingOutputSettings();
            }

            return new DeviceSwitchingOutputSettings
            {
                CycleDevices = [.. source.CycleDevices.Select(d => d.Clone())],
                SwitchRoles = [.. source.SwitchRoles],
                MuteAllDefaults = source.MuteAllDefaults,
                HotkeysEnabled = source.HotkeysEnabled,
                SwitchHotkey = source.SwitchHotkey,
                ReverseSwitchHotkey = source.ReverseSwitchHotkey,
            };
        }
    }

    public sealed class DeviceSwitchingInputSettings
    {
        public List<CycleDevice> CycleDevices { get; set; } = [];
        public List<string> SwitchRoles { get; set; } =
        [
            "Multimedia",
            "Communications",
            "Console"
        ];
        public bool MuteAllDefaults { get; set; } = true;
        public bool HotkeysEnabled { get; set; } = true;
        public string SwitchHotkey { get; set; } = "";
        public string ReverseSwitchHotkey { get; set; } = "";

        public static DeviceSwitchingInputSettings Clone(DeviceSwitchingInputSettings? source)
        {
            if (source == null)
            {
                return new DeviceSwitchingInputSettings();
            }

            return new DeviceSwitchingInputSettings
            {
                CycleDevices = [.. source.CycleDevices.Select(d => d.Clone())],
                SwitchRoles = [.. source.SwitchRoles],
                MuteAllDefaults = source.MuteAllDefaults,
                HotkeysEnabled = source.HotkeysEnabled,
                SwitchHotkey = source.SwitchHotkey,
                ReverseSwitchHotkey = source.ReverseSwitchHotkey,
            };
        }
    }

    public sealed class DeviceFallbackSettings
    {
        public bool Output { get; set; }
        public bool Input { get; set; }
        public bool IncludeCommunications { get; set; }
        public bool ReturnOnReconnect { get; set; }
        public bool SkipWhileRecording { get; set; } = true;

        public static DeviceFallbackSettings Clone(DeviceFallbackSettings? source) =>
            source == null ? new() : (DeviceFallbackSettings)source.MemberwiseClone();
    }

    public sealed class DeviceSwitchingSettings
    {
        public bool PreserveAudioLevels { get; set; } = true;
        public bool KeepMuteStateWhenSwitching { get; set; } = true;
        public bool BluetoothReconnectEnabled { get; set; } = true;
        public DeviceFallbackSettings Fallback { get; set; } = new();
        public bool PickerShowAllAvailableDevices { get; set; }
        public DeviceSwitchingOutputSettings Output { get; set; } = new();
        public DeviceSwitchingInputSettings Input { get; set; } = new();

        public static DeviceSwitchingSettings Clone(DeviceSwitchingSettings? source)
        {
            if (source == null)
            {
                return new DeviceSwitchingSettings();
            }

            return new DeviceSwitchingSettings
            {
                PreserveAudioLevels = source.PreserveAudioLevels,
                KeepMuteStateWhenSwitching = source.KeepMuteStateWhenSwitching,
                BluetoothReconnectEnabled = source.BluetoothReconnectEnabled,
                Fallback = DeviceFallbackSettings.Clone(source.Fallback),
                PickerShowAllAvailableDevices = source.PickerShowAllAvailableDevices,
                Output = DeviceSwitchingOutputSettings.Clone(source.Output),
                Input = DeviceSwitchingInputSettings.Clone(source.Input),
            };
        }
    }

    public sealed class HotkeysAppSettings
    {
        public string ToggleAppVisibility { get; set; } = AppConstants.Hotkeys.DefaultToggleAppVisibility;
        public string ShowAudioStatus { get; set; } = "";
        public string QuickDevicePicker { get; set; } = "";
        public string VolumeMixer { get; set; } = "";

        public static HotkeysAppSettings Clone(HotkeysAppSettings? source)
        {
            if (source == null)
            {
                return new HotkeysAppSettings();
            }

            return new HotkeysAppSettings
            {
                ToggleAppVisibility = source.ToggleAppVisibility,
                ShowAudioStatus = source.ShowAudioStatus,
                QuickDevicePicker = source.QuickDevicePicker,
                VolumeMixer = source.VolumeMixer,
            };
        }
    }

    public sealed class HotkeysMediaSettings
    {
        public string ShowCurrentTrack { get; set; } = "";
        public string CyclePlayer { get; set; } = "";
        public string NowPlaying { get; set; } = "";
        public string CycleSeekStep { get; set; } = "";
        public string PlayPause { get; set; } = "";
        public string NextTrack { get; set; } = "";
        public string PreviousTrack { get; set; } = "";
        public string SeekForward { get; set; } = "";
        public string SeekBackward { get; set; } = "";
        public string PreferredPlayer { get; set; } = "";
        public bool AllowPlayerFallback { get; set; }
        public decimal SeekStepSeconds { get; set; } = MediaSeekStep.DefaultSeconds;
        public string SeekCycleSteps { get; set; } = MediaSeekStep.DefaultCycle;

        public static HotkeysMediaSettings Clone(HotkeysMediaSettings? source)
        {
            if (source == null)
            {
                return new HotkeysMediaSettings();
            }

            return new HotkeysMediaSettings
            {
                ShowCurrentTrack = source.ShowCurrentTrack,
                CyclePlayer = source.CyclePlayer,
                NowPlaying = source.NowPlaying,
                CycleSeekStep = source.CycleSeekStep,
                PlayPause = source.PlayPause,
                NextTrack = source.NextTrack,
                PreviousTrack = source.PreviousTrack,
                SeekForward = source.SeekForward,
                SeekBackward = source.SeekBackward,
                PreferredPlayer = source.PreferredPlayer,
                AllowPlayerFallback = source.AllowPlayerFallback,
                SeekStepSeconds = source.SeekStepSeconds,
                SeekCycleSteps = source.SeekCycleSteps,
            };
        }
    }

    public sealed class HotkeysMuteSettings
    {
        public string Input { get; set; } = "";
        public string Output { get; set; } = "";
        public string Deafen { get; set; } = "";

        public string PushToTalk { get; set; } = "";
        public bool PushToTalkEnabled { get; set; }

        public string HoldToMute { get; set; } = "";

        public static HotkeysMuteSettings Clone(HotkeysMuteSettings? source)
        {
            if (source == null)
            {
                return new HotkeysMuteSettings();
            }

            return new HotkeysMuteSettings
            {
                Input = source.Input,
                Output = source.Output,
                Deafen = source.Deafen,
                HoldToMute = source.HoldToMute,
                PushToTalk = source.PushToTalk,
                PushToTalkEnabled = source.PushToTalkEnabled,
            };
        }
    }

    public sealed class HotkeysVolumeSettings
    {
        public string OutputUp { get; set; } = "";
        public string OutputDown { get; set; } = "";
        public decimal OutputVolumeStepPercent { get; set; } = VolumePercent.DefaultStep;
        public string InputUp { get; set; } = "";
        public string InputDown { get; set; } = "";
        public decimal InputVolumeStepPercent { get; set; } = VolumePercent.DefaultStep;
        public string ForegroundUp { get; set; } = "";
        public string ForegroundDown { get; set; } = "";
        public string ForegroundMute { get; set; } = "";
        public decimal ForegroundVolumeStepPercent { get; set; } = VolumePercent.DefaultStep;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SpecificAppHotkeys>? SpecificApps { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MixBalanceSettings? MixBalance { get; set; }

        public static HotkeysVolumeSettings Clone(HotkeysVolumeSettings? source)
        {
            if (source == null)
            {
                return new HotkeysVolumeSettings();
            }

            return new HotkeysVolumeSettings
            {
                OutputUp = source.OutputUp,
                OutputDown = source.OutputDown,
                OutputVolumeStepPercent = source.OutputVolumeStepPercent,
                InputUp = source.InputUp,
                InputDown = source.InputDown,
                InputVolumeStepPercent = source.InputVolumeStepPercent,
                SpecificApps = source.SpecificApps is { Count: > 0 } apps ? [.. apps] : null,
                ForegroundUp = source.ForegroundUp,
                ForegroundDown = source.ForegroundDown,
                MixBalance = source.MixBalance,
                ForegroundMute = source.ForegroundMute,
                ForegroundVolumeStepPercent = source.ForegroundVolumeStepPercent,
            };
        }
    }

    public sealed class HotkeysListenSettings
    {
        public string ListenToInput { get; set; } = "";
        public string MonitorOutputDeviceId { get; set; } = "";
        public string MonitorOutputDeviceName { get; set; } = "";
        public string? MonitorOutputDeviceStableId { get; set; }

        public static HotkeysListenSettings Clone(HotkeysListenSettings? source)
        {
            if (source == null)
            {
                return new HotkeysListenSettings();
            }

            return new HotkeysListenSettings
            {
                ListenToInput = source.ListenToInput,
                MonitorOutputDeviceId = source.MonitorOutputDeviceId,
                MonitorOutputDeviceName = source.MonitorOutputDeviceName,
                MonitorOutputDeviceStableId = source.MonitorOutputDeviceStableId,
            };
        }
    }

    public sealed class MidiSettings
    {
        public List<MidiVolumeMapping> VolumeControls { get; set; } = [];
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<MidiIndicator>? Indicators { get; set; }
        public List<string> IncludedPorts { get; set; } = [];
        public List<string> ExcludedPorts { get; set; } = [];

        public static MidiSettings Clone(MidiSettings? source)
        {
            if (source == null)
            {
                return new MidiSettings();
            }

            return new MidiSettings
            {
                VolumeControls = [.. (source.VolumeControls ?? []).Where(static c => c != null).Select(static c => c.Clone())],
                Indicators = source.Indicators is { Count: > 0 } ? [.. source.Indicators] : null,
                IncludedPorts = source.IncludedPorts != null ? [.. source.IncludedPorts] : [],
                ExcludedPorts = source.ExcludedPorts != null ? [.. source.ExcludedPorts] : [],
            };
        }
    }

    public sealed class HotkeysSettings
    {
        public HotkeysAppSettings App { get; set; } = new();
        public HotkeysMediaSettings Media { get; set; } = new();
        public HotkeysMuteSettings Mute { get; set; } = new();
        public HotkeysVolumeSettings Volume { get; set; } = new();
        public HotkeysListenSettings Listen { get; set; } = new();

        public static HotkeysSettings Clone(HotkeysSettings? source)
        {
            if (source == null)
            {
                return new HotkeysSettings();
            }

            return new HotkeysSettings
            {
                App = HotkeysAppSettings.Clone(source.App),
                Media = HotkeysMediaSettings.Clone(source.Media),
                Mute = HotkeysMuteSettings.Clone(source.Mute),
                Volume = HotkeysVolumeSettings.Clone(source.Volume),
                Listen = HotkeysListenSettings.Clone(source.Listen),
            };
        }
    }

    public sealed class OverlaySettings
    {
        public bool Enabled { get; set; } = true;
        public OverlayPosition Position { get; set; } = OverlayPosition.TopRight;
        public OverlayMonitorMode MonitorMode { get; set; } = OverlayMonitorMode.Cursor;
        public double DurationSeconds { get; set; } = AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds;
        public bool ShowDeviceHotplugOverlays { get; set; } = true;
        public bool CheckRoutingAfterSwitch { get; set; }
        public bool HideMediaDetails { get; set; }

        public static OverlaySettings Clone(OverlaySettings? source)
        {
            if (source == null)
            {
                return new OverlaySettings();
            }

            return new OverlaySettings
            {
                Enabled = source.Enabled,
                Position = source.Position,
                MonitorMode = source.MonitorMode,
                DurationSeconds = source.DurationSeconds,
                ShowDeviceHotplugOverlays = source.ShowDeviceHotplugOverlays,
                CheckRoutingAfterSwitch = source.CheckRoutingAfterSwitch,
                HideMediaDetails = source.HideMediaDetails,
            };
        }
    }

    public sealed class RoutinesSettings
    {
        /// <summary>Default Windows time zone ID for new scheduled routines; empty string follows the Windows system time zone automatically.</summary>
        public string DefaultTimeZoneId { get; set; } = string.Empty;

        public List<AudioRoutine> Items { get; set; } = [];

        public static RoutinesSettings Clone(RoutinesSettings? source) => Clone(source, null);

        internal static RoutinesSettings Clone(RoutinesSettings? source, List<AudioRoutine>? preparedItems) => new()
        {
            DefaultTimeZoneId = source?.DefaultTimeZoneId ?? string.Empty,
            Items = preparedItems ?? (source?.Items == null ? [] : [.. source.Items.Select(static routine => routine.Clone())]),
        };
    }

    public sealed class AppSettings
    {
        public AppTheme Theme { get; set; } = AppTheme.System;
        public string Language { get; set; } = "System";
        public bool AutoSaveEnabled { get; set; }
        public bool PlayAppSounds { get; set; } = true;
        public bool AutoScrollToMixerOnRestore { get; set; } = true;
        public CloseButtonBehavior CloseButtonBehavior { get; set; } = CloseButtonBehavior.Exit;
        public MinimizeButtonBehavior MinimizeButtonBehavior { get; set; } = MinimizeButtonBehavior.HideToTray;
        public TrayLeftClickAction TrayLeftClickAction { get; set; } = TrayLeftClickAction.ToggleWindow;
        public TrayLeftClickAction TrayDoubleClickAction { get; set; } = TrayLeftClickAction.None;
        public TrayLeftClickAction TrayMiddleClickAction { get; set; } = TrayLeftClickAction.None;
        public bool ShowTrayInputStatus { get; set; }
        public static AppSettings Clone(AppSettings? source)
        {
            return source == null ? new() : new()
            {
                Theme = source.Theme,
                Language = source.Language,
                AutoSaveEnabled = source.AutoSaveEnabled,
                PlayAppSounds = source.PlayAppSounds,
                AutoScrollToMixerOnRestore = source.AutoScrollToMixerOnRestore,
                CloseButtonBehavior = source.CloseButtonBehavior,
                MinimizeButtonBehavior = source.MinimizeButtonBehavior,
                TrayLeftClickAction = source.TrayLeftClickAction,
                TrayDoubleClickAction = source.TrayDoubleClickAction,
                TrayMiddleClickAction = source.TrayMiddleClickAction,
                ShowTrayInputStatus = source.ShowTrayInputStatus,
            };
        }
    }

    public sealed class StartupSettings
    {
        public bool Enabled { get; set; }
        public bool UseTaskScheduler { get; set; }
        public StartupTrayBehavior StartInTray { get; set; } = StartupTrayBehavior.WindowsStartupOnly;
        public bool SuppressDeviceWarnings { get; set; }
        public static StartupSettings Clone(StartupSettings? source) => source == null ? new() : new()
        {
            Enabled = source.Enabled,
            UseTaskScheduler = source.UseTaskScheduler,
            StartInTray = source.StartInTray,
            SuppressDeviceWarnings = source.SuppressDeviceWarnings,
        };
    }

    public sealed class UpdateSettings
    {
        public bool CheckAutomatically { get; set; }
        public static UpdateSettings Clone(UpdateSettings? source) => new() { CheckAutomatically = source?.CheckAutomatically ?? false };
    }

    public sealed class DiagnosticsSettings
    {
        public string LogLevel { get; set; } = "Info";
        public bool RedactLogContent { get; set; } = true;
        public DeviceReferenceFileMode DeviceReferenceFileMode { get; set; } = DeviceReferenceFileMode.Off;
        public static DiagnosticsSettings Clone(DiagnosticsSettings? source) => source == null ? new() : new()
        {
            LogLevel = source.LogLevel,
            RedactLogContent = source.RedactLogContent,
            DeviceReferenceFileMode = source.DeviceReferenceFileMode,
        };
    }

    public class Settings
    {
        public const string CurrentSchemaVersion = "1.0.0";

        public string SchemaVersion { get; set; } = CurrentSchemaVersion;
        public AppSettings App { get; set; } = new();
        public StartupSettings Startup { get; set; } = new();
        public UpdateSettings Updates { get; set; } = new();

        public DeviceSwitchingSettings DeviceSwitching { get; set; } = new();
        public HotkeysSettings Hotkeys { get; set; } = new();
        public MidiSettings Midi { get; set; } = new();
        public RoutinesSettings Routines { get; set; } = new();
        public OverlaySettings Overlay { get; set; } = new();
        public DiagnosticsSettings Diagnostics { get; set; } = new();
        public AdvancedTuningSettings AdvancedTuning { get; set; } = new();

        public Settings Clone() => CloneWithRoutines(null);

        // A routine commit can transfer its isolated list instead of cloning routines it will replace.
        internal Settings CloneWithRoutines(List<AudioRoutine>? preparedRoutines)
        {
            return new Settings
            {
                SchemaVersion = SchemaVersion,
                App = AppSettings.Clone(App),
                Startup = StartupSettings.Clone(Startup),
                Updates = UpdateSettings.Clone(Updates),
                DeviceSwitching = DeviceSwitchingSettings.Clone(DeviceSwitching),
                Hotkeys = HotkeysSettings.Clone(Hotkeys),
                Midi = MidiSettings.Clone(Midi),
                Routines = RoutinesSettings.Clone(Routines, preparedRoutines),
                Overlay = OverlaySettings.Clone(Overlay),
                Diagnostics = DiagnosticsSettings.Clone(Diagnostics),
                AdvancedTuning = AdvancedTuningSettings.Clone(AdvancedTuning),
            };
        }
    }
}
