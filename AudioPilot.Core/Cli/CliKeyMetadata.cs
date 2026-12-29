namespace AudioPilot.Cli
{
    public sealed record CliKeyMetadata(
        string Key,
        string ValueType,
        string? Range,
        string Scope,
        string Description,
        string? DefaultValue = null,
        string? CurrentValue = null);

    internal static class CliKeyMetadataFactory
    {
        public static CliKeyMetadata Create(
            string key,
            string valueType,
            string? range,
            string scope,
            string? defaultValue = null,
            string? currentValue = null)
        {
            return new CliKeyMetadata(
                key,
                valueType,
                range,
                scope,
                Describe(key),
                defaultValue,
                currentValue);
        }

        // Key entries are cached process-wide and also form part of the JSON contract.
        // Resolve presentation text only while formatting a human-readable list.
        internal static string DescribeForDisplay(CliKeyMetadata detail)
        {
            if (CliLanguage.Code == "en") return detail.Description;
            string? label = detail.Key switch
            {
                "push-to-talk-enabled" => "Ui_EnablePushToTalk",
                "check-for-updates" => "Ui_CheckAutomatically",
                "theme" => "Settings_ApplicationThemeLabel",
                "auto-save-enabled" => "Settings_AutoSave",
                "play-app-sounds" => "Settings_Sounds",
                "use-scheduled-startup" => "Settings_Scheduler",
                "run-at-startup" => "Ui_RunAtStartup",
                "start-in-tray" => "Settings_StartInTrayName",
                "preserve-audio-levels" => "Ui_PreserveAudioLevels",
                "keep-mute-state-when-switching" => "Ui_KeepMuteStateWhenSwitching",
                "picker-show-all-available-devices" => "Import_PickerShowAllDevices",
                "auto-scroll-to-mixer-on-restore" => "Settings_AutoScroll",
                "close-button-behavior" => "Settings_CloseButtonName",
                "minimize-button-behavior" => "Settings_MinimizeButtonName",
                "tray-left-click-action" => "Settings_TrayLeftClickName",
                "tray-double-click-action" => "Settings_TrayDoubleClickName",
                "tray-middle-click-action" => "Settings_TrayMiddleClickName",
                "show-tray-input-status" => "Settings_TrayMicrophone",
                "suppress-device-startup-warnings" => "Settings_SuppressDeviceStartupWarnings",
                "log-level" => "Settings_LogName",
                "redact-log-content" => "Settings_Redaction",
                "overlay-position" => "Settings_PositionName",
                "overlay-monitor" => "Settings_OverlayMonitorName",
                "overlay-enabled" => "Settings_EnableOverlay",
                "overlay-hotplug-enabled" => "Settings_OverlayHotplugName",
                "overlay-check-routing-after-switch" => "Settings_CheckRoutingAfterSwitch",
                "overlay-hide-media-details" => "Settings_HideMediaDetails",
                "overlay-duration-seconds" => "Settings_DurationName",
                "output-switch-hotkey" => "Ui_OutputSwitchingHotkey",
                "output-reverse-switch-hotkey" => "Ui_OutputReverseHotkey",
                "output-hotkeys-enabled" => "Ui_EnableOutputSwitchingHotkey",
                "output-mute-all-defaults" => "Ui_OutputMuteScope",
                "output-switch-roles" => "Ui_OutputRoles",
                "input-switch-hotkey" => "Ui_InputSwitchingHotkey",
                "input-reverse-switch-hotkey" => "Ui_InputReverseHotkey",
                "input-hotkeys-enabled" => "Ui_EnableInputSwitchingHotkey",
                "input-mute-all-defaults" => "Ui_InputMuteScope",
                "input-switch-roles" => "Ui_InputRoles",
                "toggle-app-visibility-hotkey" => "Ui_ShowOrHideAppHotkey",
                "show-audio-status-hotkey" => "Ui_ShowAudioStatusHotkey",
                "quick-device-picker-hotkey" => "Ui_QuickDevicePickerHotkey",
                "volume-mixer-hotkey" => "Ui_VolumeMixerHotkey",
                "show-current-track-hotkey" => "Ui_ShowCurrentTrackHotkey",
                "cycle-player-hotkey" => "Ui_CyclePlayerHotkey",
                "now-playing-hotkey" => "Ui_NowPlayingHotkey",
                "cycle-seek-step-hotkey" => "Ui_CycleSeekStepHotkey",
                "play-pause-hotkey" => "Ui_PlayOrPauseHotkey",
                "next-track-hotkey" => "Ui_NextTrackHotkey",
                "previous-track-hotkey" => "Ui_PreviousTrackHotkey",
                "seek-forward-hotkey" => "Ui_SeekForwardHotkey",
                "seek-backward-hotkey" => "Ui_SeekBackwardHotkey",
                "media-preferred-player" => "Settings_PreferredPlayerLabel",
                "media-player-fallback" => "Ui_PlayerFallback",
                "media-seek-cycle-steps" => "Ui_SeekCycleSteps",
                "media-seek-step-seconds" => "Ui_MediaSeekStepDuration",
                "mute-input-hotkey" => "Ui_ToggleInputMuteHotkey",
                "mute-output-hotkey" => "Ui_ToggleOutputMuteHotkey",
                "deafen-hotkey" => "Ui_ToggleDeafenHotkey",
                "listen-to-input-hotkey" => "Ui_ListenHotkeyText",
                "output-volume-up-hotkey" => "Ui_OutputVolumeUpHotkey",
                "output-volume-down-hotkey" => "Ui_OutputVolumeDownHotkey",
                "input-volume-up-hotkey" => "Ui_InputVolumeUpHotkey",
                "foreground-volume-up-hotkey" => "Ui_ForegroundAppVolumeUpHotkey",
                "foreground-volume-down-hotkey" => "Ui_ForegroundAppVolumeDownHotkey",
                "foreground-mute-hotkey" => "Ui_ForegroundAppMuteHotkey",
                "push-to-talk-hotkey" => "Ui_PushToTalkHotkey",
                "hold-to-mute-hotkey" => "Ui_HoldToMuteHotkey",
                "input-volume-down-hotkey" => "Ui_InputVolumeDownHotkey",
                "output-volume-step-percent" => "Ui_OutputVolumeStepPercent",
                "input-volume-step-percent" => "Ui_InputVolumeStepPercent",
                "foreground-volume-step-percent" => "Ui_ForegroundAppVolumeStepPercent",
                "listen-monitor-output-device-id" => "Ui_ListenMonitorOutputText",
                "listen-monitor-output-device-name" => "Ui_ListenMonitorOutputText",
                "bluetooth-reconnect-enabled" => "Ui_EnableReconnectPreflight",
                "fallback-output" => "Priority_Output",
                "fallback-input" => "Priority_Input",
                "fallback-communications" => "Priority_Communications",
                "fallback-return" => "Priority_Return",
                "fallback-skip-recording" => "Priority_Recording",
                "generate-device-reference-file" => "Settings_ReferenceName",
                "schedule-timezone" => "Settings_ScheduleTimeZoneName",
                _ => null,
            };
            if (label != null) return CliLanguage.Localization[label].TrimEnd(':', '：', ' ');
            return CliLanguage.KeyText(detail.Key) ?? detail.Description;
        }

        internal static string ScopeForDisplay(CliKeyMetadata detail) => detail.Scope switch
        {
            "persisted" or "runtime-only" => CliLanguage.KeyText(detail.Scope) ?? detail.Scope,
            "runtime override; persisted via config" => CliLanguage.KeyText("runtime-override") ?? detail.Scope,
            _ => detail.Scope,
        };

        internal static string? RangeForDisplay(CliKeyMetadata detail) => detail.Key switch
        {
            "midi-included-ports" or "midi-excluded-ports" => CliLanguage.KeyText("range-ports") ?? detail.Range,
            "midi-volume-controls" => CliLanguage.KeyText("range-mappings") ?? detail.Range,
            _ => detail.Range,
        };

        private static string Describe(string key)
        {
            return key switch
            {
                "output-mute-all-defaults" => "Apply mute output to every default output. When false, use only output-switch-roles.",
                "input-mute-all-defaults" => "Apply mute input to every default input. When false, use only input-switch-roles.",
                "language" => "Display language for the desktop app. System follows Windows. Interactive CLI text follows the saved language unless --lang is used.",
                "midi-included-ports" => "Optional comma-separated MIDI input port name substrings to open. Empty opens all non-excluded MIDI input ports.",
                "midi-excluded-ports" => "Optional comma-separated MIDI input port name substrings to ignore. Exclusions take precedence over inclusions.",
                "midi-volume-controls" => "JSON array of continuous MIDI fader/knob volume mappings (Control, TargetKind, TargetAppName, Mode, MinPercent, MaxPercent, RelativeStepPercent, SoftTakeover, FeedbackPort, MuteNote). Use [] or an empty value to clear.",
                "listen-monitor-output-device-stable-id" => "Optional opaque Windows audio endpoint identity for the listen monitoring output. Preserve its exact case and spacing. Changing the endpoint ID clears this identity.",
                "process-monitor-fallback-interval-ms" => "Process polling interval when event monitoring is unavailable. Updates active polling without resetting its baseline; has no effect in event-driven mode. Short-lived processes can still be missed.",
                "auto-save-debounce-ms" => "Waits after the last edit before auto-saving. Larger values reduce writes but delay persistence.",
                "output-switch-debounce-ms" => "Coalesces repeated output-switch requests. Smaller values respond sooner but allow more switching.",
                "input-switch-debounce-ms" => "Coalesces repeated input-switch requests. Smaller values respond sooner but allow more switching.",
                "switch-retry-delay-ms" => "Delay before retrying an unverified device-role switch. Larger values give Windows more time to settle.",
                "switch-retry-max-delay-ms" => "Delay after a COM failure during device-role switching; this is not a total switch timeout.",
                "switch-max-retries" => "Maximum device-role switch attempts, including the first. More attempts can increase failure latency.",
                "bluetooth-reconnect-max-attempts" => "Maximum reconnect attempts per eligible Bluetooth endpoint. More attempts may help intermittent devices but take longer.",
                "bluetooth-reconnect-attempt-timeout-ms" => "Time budget for each Bluetooth reconnect attempt. This is separate from waiting for the audio endpoint afterward.",
                "bluetooth-reconnect-cooldown-ms" => "Minimum spacing between reconnect attempts for the same endpoint across requests.",
                "bluetooth-reconnect-only-likely" => "Restricts reconnect attempts to endpoints identified as likely Bluetooth. Disable only to diagnose a misidentified endpoint.",
                "bluetooth-reconnect-success-stabilize-window-ms" => "Maximum foreground wait for an audio endpoint after Bluetooth reconnects. Longer windows accommodate slow drivers but delay failure feedback.",
                "bluetooth-reconnect-post-attempt-recheck-delay-ms" => "Fallback delay before checking devices after a reconnect attempt.",
                "bluetooth-reconnect-post-attempt-quick-recheck-delay-ms" => "Short delay used for the quick device check after a reconnect attempt.",
                "bluetooth-reconnect-success-recheck-initial-interval-ms" => "Audio-endpoint check interval early in reconnect recovery. Smaller values increase checking work.",
                "bluetooth-reconnect-success-recheck-mid-interval-ms" => "Audio-endpoint check interval during the middle of reconnect recovery.",
                "bluetooth-reconnect-success-recheck-interval-ms" => "Audio-endpoint check interval later in reconnect recovery and during deferred recovery.",
                "bluetooth-reconnect-success-observed-recheck-interval-ms" => "Audio-endpoint check interval after a Bluetooth connection has been observed.",
                "bluetooth-reconnect-success-active-stable-ms" => "How long an observed active endpoint must remain stable in recovery paths that require stability.",
                "bluetooth-reconnect-success-timeout-grace-ms" => "Extra endpoint-observation grace period used when reconnect recovery reaches its timeout.",
                "bluetooth-reconnect-deferred-auto-switch-window-ms" => "How long deferred recovery watches for a late audio endpoint after foreground recovery finishes.",
                "bluetooth-reconnect-timeout-circuit-threshold" => "Repeated reconnect timeouts needed to temporarily stop retrying an endpoint.",
                "bluetooth-reconnect-timeout-circuit-open-ms" => "How long retries pause after an endpoint repeatedly times out.",
                "hotplug-refresh-debounce-ms" => "Coalesces device-change notifications before refreshing. Larger values reduce refresh work but delay updates.",
                "hotplug-refresh-fast-path-debounce-ms" => "Short refresh delay while the app is hidden or for the first pending device-change signal.",
                "hotplug-connected-overlay-suppress-ms" => "Suppresses redundant connected-device overlays shortly after switching. Zero removes this suppression.",
                "mixer-session-refresh-debounce-ms" => "Coalesces audio-session refresh work. Smaller values update sooner but can increase CPU use during session churn.",
                "show-window-mixer-refresh-debounce-ms" => "Delay before refreshing mixer sessions when showing the app.",
                "visible-mixer-activation-refresh-debounce-ms" => "Delay before refreshing an already-visible mixer when the app is activated.",
                "mixer-snapshot-cache-interactive-ms" => "How long an interactive mixer snapshot may be reused. Zero disables reuse; larger values can show older data.",
                "mixer-snapshot-cache-background-ms" => "How long a background mixer snapshot may be reused. Larger values reduce enumeration work but allow older data.",
                "mixer-diagnostics-summary-window-seconds" => "Time window for aggregated mixer diagnostic summaries. Smaller values produce more frequent logs.",
                "mixer-cache-window-diagnostics-log-every-n-refreshes" => "Refreshes between mixer cache diagnostic entries. Smaller values produce more logging.",
                "resume-hotkey-retry-delay-ms" => "Delay before retrying hotkey registration after resume.",
                "media-overlay-browser-same-source-playing-near-start-window-seconds" => "Treats playing browser candidates within this many seconds of the start as newly started during media-session selection.",
                "media-overlay-same-source-paused-candidate-near-start-window-seconds" => "Near-start threshold for paused media candidates from the same app; affects ambiguous-session selection.",
                "media-overlay-ambiguous-same-source-near-start-window-seconds" => "Near-start threshold when resolving ambiguous media candidates from the same app.",
                "media-overlay-browser-pending-convergence-position-bucket-seconds" => "Groups browser playback positions into buckets while reconciling conflicting session observations.",
                "media-overlay-same-source-metadata-fallback-max-position-delta-seconds" => "Largest playback-position difference allowed for same-app metadata fallback. Larger values permit looser matches.",
                "media-overlay-preferred-source-single-candidate-trace-throttle-ms" => "Minimum spacing between repeated preferred-media-source trace messages. Zero disables throttling.",
                "media-overlay-telemetry-flush-every-events" => "Media events between diagnostic summary flushes. Smaller values increase logging.",
                "media-overlay-telemetry-flush-interval-seconds" => "Elapsed-time threshold checked during media activity for flushing diagnostic summaries; does not add an idle timer.",
                "media-overlay-state-trim-command-cadence" => "Media commands between stale-state cleanup checks.",
                "media-overlay-state-trim-interval-seconds" => "Elapsed-time threshold checked during media activity for stale-state cleanup; does not add an idle timer.",
                "steam-big-picture-monitor-debounce-ms" => "Coalesces bursts of Steam window events before verifying Big Picture state.",
                "steam-big-picture-confirmation-delay-ms" => "Waits before the confirmation pass when Steam Big Picture may be closing.",
                "bluetooth-reconnect-cached-endpoint-probe-attempts" => "Connection checks after Windows reports a Bluetooth endpoint is already paired. More checks can extend the wait.",
                "bluetooth-reconnect-cached-endpoint-probe-delay-ms" => "Delay between post-pair Bluetooth connection checks. Smaller values check more often.",
                _ => $"Controls {key.Replace('-', ' ')}.",
            };
        }
    }
}
