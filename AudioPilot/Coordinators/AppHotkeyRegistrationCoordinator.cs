using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;
using Hotkeys = AudioPilot.Constants.AppConstants.Hotkeys;

namespace AudioPilot.Coordinators
{
    internal readonly record struct RoutineHotkeyRegistrationResult(
        int RegisteredGroupCount,
        int FailedGroupCount,
        int ActiveRoutineCount)
    {
        public bool HasFailures => FailedGroupCount > 0;

        public IReadOnlyDictionary<string, int> AttemptedHotkeyIdsByRoutineId { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    internal readonly record struct HotkeyGroupStatus(bool Registered, bool Attempted = true)
    {
        public static readonly HotkeyGroupStatus UnchangedRegistered = new(true, false);
        public bool Failed => Attempted && !Registered;
    }

    internal readonly record struct SwitchHotkeyRegistrationResult(
        HotkeyGroupStatus Output,
        HotkeyGroupStatus Input,
        HotkeyGroupStatus OutputReverse,
        HotkeyGroupStatus InputReverse)
    {
        public static readonly SwitchHotkeyRegistrationResult AllRegistered = new(new(true), new(true), new(true), new(true));

        public bool HasFailures => Output.Failed || Input.Failed || OutputReverse.Failed || InputReverse.Failed;
    }

    internal readonly record struct HotkeyRegistrationResult(
        HotkeyGroupStatus ToggleAppVisibility,
        HotkeyGroupStatus Media,
        HotkeyGroupStatus Mute,
        HotkeyGroupStatus ListenToInput,
        HotkeyGroupStatus VolumeStep,
        SwitchHotkeyRegistrationResult Switch)
    {
        public static readonly HotkeyRegistrationResult AllRegistered = new(
            new(true), new(true), new(true), new(true), new(true), SwitchHotkeyRegistrationResult.AllRegistered);

        public HotkeyGroupStatus ShowAudioStatus { get; init; } = HotkeyGroupStatus.UnchangedRegistered;
        public HotkeyGroupStatus QuickDevicePicker { get; init; } = HotkeyGroupStatus.UnchangedRegistered;
        public HotkeyGroupStatus VolumeMixer { get; init; } = HotkeyGroupStatus.UnchangedRegistered;

        public int FailedCount =>
            (ToggleAppVisibility.Failed ? 1 : 0) +
            (ShowAudioStatus.Failed ? 1 : 0) +
            (QuickDevicePicker.Failed ? 1 : 0) +
            (VolumeMixer.Failed ? 1 : 0) +
            (Media.Failed ? 1 : 0) +
            (Mute.Failed ? 1 : 0) +
            (ListenToInput.Failed ? 1 : 0) +
            (VolumeStep.Failed ? 1 : 0) +
            (Switch.Output.Failed ? 1 : 0) +
            (Switch.Input.Failed ? 1 : 0) +
            (Switch.OutputReverse.Failed ? 1 : 0) +
            (Switch.InputReverse.Failed ? 1 : 0);
    }

    internal sealed class AppHotkeyRegistrationCoordinator(HotkeyService hotkeys, Logger logger, Action<SpecificAppBinding, Func<bool>>? changeAppAudio = null)
    {
        private readonly record struct RoutineHotkeyRegistrationState(
            int HotkeyId,
            string NormalizedHotkey,
            AudioRoutine RoutineSnapshot);

        private readonly record struct PendingRoutineHotkeyRegistration(
            string NormalizedRoutineId,
            AudioRoutine Routine,
            string NormalizedHotkey,
            RoutineHotkeyRegistrationState? PreviousState);

        private readonly HotkeyService _hotkeys = hotkeys;
        private readonly HashSet<int> _specificAppIds = [];
        private int _specificAppRevision;
        private readonly Logger _logger = logger;
        private readonly Dictionary<string, RoutineHotkeyRegistrationState> _registeredRoutineHotkeysByRoutineId = [with(StringComparer.OrdinalIgnoreCase)];

        public HotkeyRegistrationResult RegisterAll(Settings settings, bool unregisterAllFirst = false)
        {
            using IDisposable batch = _hotkeys.BeginRegistrationBatch();
            if (unregisterAllFirst)
            {
                _hotkeys.UnregisterAllHotkeys();
                _specificAppIds.Clear();
                _registeredRoutineHotkeysByRoutineId.Clear();
            }

            return RegisterChangedGlobalHotkeys(previousSettings: null, settings);
        }

        internal static IEnumerable<(int Id, string Label, string? Hotkey)> GetGlobalBindings(Settings settings, bool switchOnly = false) =>
            SettingsCommitValidator.GetGlobalBindings(settings, switchOnly);

        private void ReleaseChangedGlobalHotkeys(Settings? previousSettings, Settings settings, bool switchOnly)
        {
            var previous = previousSettings == null ? null :
                GetGlobalBindings(previousSettings, switchOnly).ToDictionary(static binding => binding.Id, static binding => binding.Hotkey);
            _hotkeys.ReleaseChangedHotkeys(GetGlobalBindings(settings, switchOnly)
                .Where(binding => previous == null || !AppViewModel.AreHotkeyStringsEquivalent(previous.GetValueOrDefault(binding.Id), binding.Hotkey))
                .Select(static binding => (binding.Id, binding.Hotkey)));

            if (switchOnly || _registeredRoutineHotkeysByRoutineId.Count == 0) return;
            var desiredRoutineHotkeys = RoutineHotkeyGroups.Representatives(settings.Routines.Items.Where(static routine => routine.Enabled)
                    .OrderBy(static routine => routine.DisplayOrder).ThenBy(static routine => routine.Name, StringComparer.OrdinalIgnoreCase))
                .Where(routine => RoutineHotkeyGroups.Validate(routine, settings.Routines.Items) == null)
                .GroupBy(RoutineHotkeyGroups.BindingKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static group => group.Key, static group => group.First().Hotkey, StringComparer.OrdinalIgnoreCase);
            _hotkeys.ReleaseChangedHotkeys(_registeredRoutineHotkeysByRoutineId.Select(entry =>
                (entry.Value.HotkeyId, desiredRoutineHotkeys.GetValueOrDefault(entry.Key))));
        }

        public HotkeyRegistrationResult RegisterChangedGlobalHotkeys(Settings? previousSettings, Settings settings)
        {
            _hotkeys.UpdateMidiPortFilter(settings.Midi.IncludedPorts, settings.Midi.ExcludedPorts);
            _hotkeys.UpdateMidiVolumeMappings(settings.Midi.VolumeControls, settings.Midi.Indicators);
            using IDisposable batch = _hotkeys.BeginRegistrationBatch();
            bool appsChanged = previousSettings == null || previousSettings.Hotkeys.Volume.MixBalance != settings.Hotkeys.Volume.MixBalance ||
                !(previousSettings.Hotkeys.Volume.SpecificApps ?? []).SequenceEqual(settings.Hotkeys.Volume.SpecificApps ?? []);
            if (appsChanged) ReleaseSpecificApps();
            ReleaseChangedGlobalHotkeys(previousSettings, settings, switchOnly: false);
            string visibilityHotkey = settings.Hotkeys.App.ToggleAppVisibility ?? Hotkeys.DefaultToggleAppVisibility;
            bool toggleAppVisibilityAttempted = previousSettings == null || !AppViewModel.AreHotkeyStringsEquivalent(
                previousSettings.Hotkeys.App.ToggleAppVisibility ?? Hotkeys.DefaultToggleAppVisibility, visibilityHotkey);
            bool showAudioStatusAttempted = previousSettings == null || !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.App.ShowAudioStatus, settings.Hotkeys.App.ShowAudioStatus);
            bool quickDevicePickerAttempted = previousSettings == null || !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.App.QuickDevicePicker, settings.Hotkeys.App.QuickDevicePicker);
            bool volumeMixerAttempted = previousSettings == null || !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.App.VolumeMixer, settings.Hotkeys.App.VolumeMixer);
            bool mediaAttempted = previousSettings == null ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.ShowCurrentTrack, settings.Hotkeys.Media.ShowCurrentTrack) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.CyclePlayer, settings.Hotkeys.Media.CyclePlayer) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.NowPlaying, settings.Hotkeys.Media.NowPlaying) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.CycleSeekStep, settings.Hotkeys.Media.CycleSeekStep) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.PlayPause, settings.Hotkeys.Media.PlayPause) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.NextTrack, settings.Hotkeys.Media.NextTrack) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.PreviousTrack, settings.Hotkeys.Media.PreviousTrack) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.SeekForward, settings.Hotkeys.Media.SeekForward) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Media.SeekBackward, settings.Hotkeys.Media.SeekBackward);
            bool muteAttempted = previousSettings == null || previousSettings.Hotkeys.Mute.PushToTalkEnabled != settings.Hotkeys.Mute.PushToTalkEnabled ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Mute.Input, settings.Hotkeys.Mute.Input) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Mute.Output, settings.Hotkeys.Mute.Output) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Mute.Deafen, settings.Hotkeys.Mute.Deafen) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Mute.PushToTalk, settings.Hotkeys.Mute.PushToTalk) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Mute.HoldToMute, settings.Hotkeys.Mute.HoldToMute);
            bool listenAttempted = previousSettings == null || !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Listen.ListenToInput, settings.Hotkeys.Listen.ListenToInput);
            bool volumeAttempted = previousSettings == null ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.OutputUp, settings.Hotkeys.Volume.OutputUp) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.OutputDown, settings.Hotkeys.Volume.OutputDown) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.InputUp, settings.Hotkeys.Volume.InputUp) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.InputDown, settings.Hotkeys.Volume.InputDown) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.ForegroundUp, settings.Hotkeys.Volume.ForegroundUp) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.ForegroundDown, settings.Hotkeys.Volume.ForegroundDown) ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.Hotkeys.Volume.ForegroundMute, settings.Hotkeys.Volume.ForegroundMute);
            SwitchHotkeyRegistrationResult switchResult = RegisterChangedSwitchHotkeysCore(
                previousSettings,
                settings);
            bool toggleAppVisibilityRegistered = toggleAppVisibilityAttempted
                ? _hotkeys.RegisterToggleAppVisibilityHotkey(visibilityHotkey)
                : IsCurrentLogicalHotkeyRegistered(visibilityHotkey, AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId);
            bool showAudioStatusRegistered = showAudioStatusAttempted
                ? _hotkeys.RegisterShowAudioStatusHotkey(settings.Hotkeys.App.ShowAudioStatus)
                : IsCurrentLogicalHotkeyRegistered(settings.Hotkeys.App.ShowAudioStatus, AppConstants.Hotkeys.ShowAudioStatusHotkeyId);
            bool quickDevicePickerRegistered = quickDevicePickerAttempted
                ? _hotkeys.RegisterQuickDevicePickerHotkey(settings.Hotkeys.App.QuickDevicePicker)
                : IsCurrentLogicalHotkeyRegistered(settings.Hotkeys.App.QuickDevicePicker, AppConstants.Hotkeys.QuickDevicePickerHotkeyId);
            bool volumeMixerRegistered = volumeMixerAttempted
                ? _hotkeys.RegisterVolumeMixerHotkey(settings.Hotkeys.App.VolumeMixer)
                : IsCurrentLogicalHotkeyRegistered(settings.Hotkeys.App.VolumeMixer, AppConstants.Hotkeys.VolumeMixerHotkeyId);
            bool mediaHotkeysRegistered = mediaAttempted
                ? _hotkeys.RegisterMediaHotkeys(
                    settings.Hotkeys.Media.ShowCurrentTrack,
                    settings.Hotkeys.Media.PlayPause,
                    settings.Hotkeys.Media.NextTrack,
                    settings.Hotkeys.Media.PreviousTrack, settings.Hotkeys.Media.SeekForward, settings.Hotkeys.Media.SeekBackward, settings.Hotkeys.Media.CyclePlayer, settings.Hotkeys.Media.CycleSeekStep, settings.Hotkeys.Media.NowPlaying)
                : AreCurrentLogicalHotkeysRegistered(
                    (settings.Hotkeys.Media.ShowCurrentTrack, AppConstants.Hotkeys.MediaShowCurrentTrackId),
                    (settings.Hotkeys.Media.CyclePlayer, AppConstants.Hotkeys.MediaCyclePlayerId),
                    (settings.Hotkeys.Media.NowPlaying, AppConstants.Hotkeys.MediaNowPlayingId),
                    (settings.Hotkeys.Media.CycleSeekStep, AppConstants.Hotkeys.MediaCycleSeekStepId),
                    (settings.Hotkeys.Media.PlayPause, AppConstants.Hotkeys.MediaPlayPauseId),
                    (settings.Hotkeys.Media.NextTrack, AppConstants.Hotkeys.MediaNextTrackId),
                    (settings.Hotkeys.Media.PreviousTrack, AppConstants.Hotkeys.MediaPrevTrackId),
                    (settings.Hotkeys.Media.SeekForward, AppConstants.Hotkeys.MediaSeekForwardId),
                    (settings.Hotkeys.Media.SeekBackward, AppConstants.Hotkeys.MediaSeekBackwardId));
            bool muteHotkeysRegistered = muteAttempted
                ? _hotkeys.RegisterMuteHotkeys(
                    settings.Hotkeys.Mute.Input,
                    settings.Hotkeys.Mute.Output,
                    settings.Hotkeys.Mute.Deafen, settings.Hotkeys.Mute.PushToTalkEnabled ? settings.Hotkeys.Mute.PushToTalk : string.Empty, settings.Hotkeys.Mute.HoldToMute)
                : AreCurrentLogicalHotkeysRegistered(
                    (settings.Hotkeys.Mute.Input, AppConstants.Hotkeys.MuteInputId),
                    (settings.Hotkeys.Mute.Output, AppConstants.Hotkeys.MuteOutputId),
                    (settings.Hotkeys.Mute.Deafen, AppConstants.Hotkeys.DeafenId),
                    (settings.Hotkeys.Mute.PushToTalkEnabled ? settings.Hotkeys.Mute.PushToTalk : string.Empty, AppConstants.Hotkeys.PushToTalkHotkeyId),
                    (settings.Hotkeys.Mute.HoldToMute, AppConstants.Hotkeys.HoldToMuteHotkeyId));
            bool listenToInputRegistered = listenAttempted
                ? _hotkeys.RegisterListenToInputHotkey(settings.Hotkeys.Listen.ListenToInput)
                : IsCurrentLogicalHotkeyRegistered(settings.Hotkeys.Listen.ListenToInput, AppConstants.Hotkeys.ListenToInputHotkeyId);
            bool volumeStepHotkeysRegistered = volumeAttempted
                ? _hotkeys.RegisterVolumeStepHotkeys(
                    settings.Hotkeys.Volume.OutputUp,
                    settings.Hotkeys.Volume.OutputDown,
                    settings.Hotkeys.Volume.InputUp,
                    settings.Hotkeys.Volume.InputDown, settings.Hotkeys.Volume.ForegroundUp, settings.Hotkeys.Volume.ForegroundDown, settings.Hotkeys.Volume.ForegroundMute)
                : AreCurrentLogicalHotkeysRegistered(
                    (settings.Hotkeys.Volume.OutputUp, AppConstants.Hotkeys.OutputVolumeUpHotkeyId),
                    (settings.Hotkeys.Volume.OutputDown, AppConstants.Hotkeys.OutputVolumeDownHotkeyId),
                    (settings.Hotkeys.Volume.InputUp, AppConstants.Hotkeys.InputVolumeUpHotkeyId),
                    (settings.Hotkeys.Volume.InputDown, AppConstants.Hotkeys.InputVolumeDownHotkeyId),
                    (settings.Hotkeys.Volume.ForegroundUp, AppConstants.Hotkeys.ForegroundVolumeUpHotkeyId),
                    (settings.Hotkeys.Volume.ForegroundDown, AppConstants.Hotkeys.ForegroundVolumeDownHotkeyId),
                    (settings.Hotkeys.Volume.ForegroundMute, AppConstants.Hotkeys.ForegroundMuteHotkeyId));

            volumeStepHotkeysRegistered &= RegisterSpecificApps(settings, appsChanged);

            return new HotkeyRegistrationResult(
                new(toggleAppVisibilityRegistered, toggleAppVisibilityAttempted),
                new(mediaHotkeysRegistered, mediaAttempted),
                new(muteHotkeysRegistered, muteAttempted),
                new(listenToInputRegistered, listenAttempted),
                new(volumeStepHotkeysRegistered, volumeAttempted || appsChanged),
                switchResult)
            {
                ShowAudioStatus = new(showAudioStatusRegistered, showAudioStatusAttempted),
                QuickDevicePicker = new(quickDevicePickerRegistered, quickDevicePickerAttempted),
                VolumeMixer = new(volumeMixerRegistered, volumeMixerAttempted),
            };
        }

        internal void RefreshSpecificApps(Settings settings)
        {
            using IDisposable batch = _hotkeys.BeginRegistrationBatch();
            ReleaseSpecificApps();
            RegisterSpecificApps(settings, appsChanged: true);
        }

        private void ReleaseSpecificApps()
        {
            Interlocked.Increment(ref _specificAppRevision);
            // A removed row can shift every following ID. Release old keys before any swaps.
            foreach (int id in _specificAppIds) _hotkeys.UnregisterHotkey(id);
            _specificAppIds.Clear();
        }

        private bool RegisterSpecificApps(Settings settings, bool appsChanged)
        {
            bool registered = true;
            int revision = Volatile.Read(ref _specificAppRevision);
            foreach (var binding in SpecificAppBinding.Enumerate(settings))
            {
                if (appsChanged)
                {
                    _specificAppIds.Add(binding.Id);
                    bool Current() => revision == Volatile.Read(ref _specificAppRevision);
                    registered &= (binding.IsBalance || (binding.Group?.HasValidTarget() ?? RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(binding.Target)))
                        && _hotkeys.RegisterSpecificAppShortcut(binding, () => changeAppAudio?.Invoke(binding, Current));
                }
                else registered &= IsCurrentLogicalHotkeyRegistered(binding.Hotkey, binding.Id);
            }
            return registered;
        }

        public SwitchHotkeyRegistrationResult RegisterChangedSwitchHotkeys(Settings? previousSettings, Settings settings)
        {
            using IDisposable batch = _hotkeys.BeginRegistrationBatch();
            ReleaseChangedGlobalHotkeys(previousSettings, settings, switchOnly: true);
            return RegisterChangedSwitchHotkeysCore(previousSettings, settings);
        }

        public RoutineHotkeyRegistrationResult RegisterRoutineHotkeys(IReadOnlyList<AudioRoutine>? routines, Action<AudioRoutine> activateRoutine)
        {
            ArgumentNullException.ThrowIfNull(activateRoutine);

            if (routines == null || routines.Count == 0)
            {
                UnregisterRoutineHotkeys();

                return new RoutineHotkeyRegistrationResult(0, 0, 0);
            }

            Dictionary<string, RoutineHotkeyRegistrationState> previousStates = new(_registeredRoutineHotkeysByRoutineId, StringComparer.OrdinalIgnoreCase);

            List<AudioRoutine> activeRoutines = [.. routines
                .Where(static routine => routine.Enabled)
                .OrderBy(static routine => routine.DisplayOrder)
                .ThenBy(static routine => routine.Name, StringComparer.OrdinalIgnoreCase)];

            int registeredGroupCount = 0;
            int failedGroupCount = 0;
            List<int> registeredRoutineIds = [];
            List<PendingRoutineHotkeyRegistration> pendingRegistrations = [];
            HashSet<string> registeredHotkeys = [with(StringComparer.OrdinalIgnoreCase)];
            Dictionary<string, int> attemptedHotkeyIdsByRoutineId = [with(StringComparer.OrdinalIgnoreCase)];
            int acceptedRoutineCount = 0;

            foreach (AudioRoutine routine in RoutineHotkeyGroups.Representatives(activeRoutines))
            {
                if (RoutineHotkeyGroups.Validate(routine, routines) is { } groupError)
                {
                    failedGroupCount++;
                    _logger.Warning("AppHotkeyRegistrationCoordinator", () => $"routine-hotkey-register-skipped | reason=invalid-cycle-group routineId={LogPrivacy.Id(routine.Id)} detail={groupError}");
                    continue;
                }
                if (!HotkeyParsingService.TryNormalizeHotkey(routine.Hotkey, out string hotkey))
                {
                    continue;
                }

                if (acceptedRoutineCount >= AppConstants.Hotkeys.RoutineHotkeyIdMaxCount)
                {
                    failedGroupCount++;
                    _logger.Warning("AppHotkeyRegistrationCoordinator", () => $"routine-hotkey-register-skipped | reason=max-routine-hotkeys-exceeded hotkey={LogPrivacy.Label(hotkey)}");
                    continue;
                }

                if (!registeredHotkeys.Add(hotkey))
                {
                    failedGroupCount++;
                    _logger.Warning("AppHotkeyRegistrationCoordinator", () => $"routine-hotkey-register-skipped | reason=duplicate-routine-hotkey hotkey={LogPrivacy.Label(hotkey)} routineId={LogPrivacy.Id(routine.Id)}");
                    continue;
                }

                acceptedRoutineCount++;
                string normalizedRoutineId = RoutineHotkeyGroups.BindingKey(routine);
                previousStates.TryGetValue(normalizedRoutineId, out RoutineHotkeyRegistrationState previousState);
                pendingRegistrations.Add(new PendingRoutineHotkeyRegistration(
                    normalizedRoutineId,
                    routine,
                    hotkey,
                    previousState.HotkeyId > 0 ? previousState : null));
            }

            Dictionary<string, RoutineHotkeyRegistrationState> nextStates = [with(StringComparer.OrdinalIgnoreCase)];
            HashSet<int> usedIds = [];

            foreach (PendingRoutineHotkeyRegistration pending in pendingRegistrations)
            {
                if (pending.PreviousState is not RoutineHotkeyRegistrationState previousState ||
                    !string.Equals(previousState.NormalizedHotkey, pending.NormalizedHotkey, StringComparison.OrdinalIgnoreCase) ||
                    !AreEquivalentRoutineHotkeyBinding(previousState.RoutineSnapshot, pending.Routine) ||
                    !IsCurrentLogicalHotkeyRegistered(previousState.NormalizedHotkey, previousState.HotkeyId))
                {
                    continue;
                }

                nextStates[pending.NormalizedRoutineId] = previousState;
                usedIds.Add(previousState.HotkeyId);
                registeredRoutineIds.Add(previousState.HotkeyId);
                attemptedHotkeyIdsByRoutineId[pending.Routine.Id] = previousState.HotkeyId;
                registeredGroupCount++;
            }

            using IDisposable batch = _hotkeys.BeginRegistrationBatch();
            foreach ((string routineId, RoutineHotkeyRegistrationState previousState) in previousStates)
            {
                if (!nextStates.ContainsKey(routineId)) _hotkeys.UnregisterHotkey(previousState.HotkeyId);
            }

            foreach (PendingRoutineHotkeyRegistration pending in pendingRegistrations)
            {
                if (nextStates.ContainsKey(pending.NormalizedRoutineId))
                {
                    continue;
                }

                int preferredId = pending.PreviousState?.HotkeyId ?? 0;
                int id = ResolveRoutineHotkeyId(preferredId, usedIds);
                attemptedHotkeyIdsByRoutineId[pending.Routine.Id] = id;

                AudioRoutine routineSnapshot = pending.Routine.Clone();
                bool registered = _hotkeys.RegisterDynamicHotkey(
                    id,
                    pending.NormalizedHotkey,
                    () => activateRoutine(routineSnapshot),
                    $"Routine ({pending.NormalizedHotkey})");

                nextStates[pending.NormalizedRoutineId] = new RoutineHotkeyRegistrationState(
                    id, pending.NormalizedHotkey, routineSnapshot);
                if (!registered)
                {
                    failedGroupCount++;
                    _logger.Warning("AppHotkeyRegistrationCoordinator", () => $"routine-hotkey-register-failed | hotkey={LogPrivacy.Label(pending.NormalizedHotkey)} routineId={LogPrivacy.Id(pending.Routine.Id)}");
                    continue;
                }

                registeredRoutineIds.Add(id);
                registeredGroupCount++;
            }

            _registeredRoutineHotkeysByRoutineId.Clear();
            foreach ((string routineId, RoutineHotkeyRegistrationState state) in nextStates)
            {
                _registeredRoutineHotkeysByRoutineId[routineId] = state;
            }

            foreach (PendingRoutineHotkeyRegistration pending in pendingRegistrations)
                if (attemptedHotkeyIdsByRoutineId.TryGetValue(pending.Routine.Id, out int attemptedId))
                    foreach (AudioRoutine member in activeRoutines)
                        if (string.Equals(RoutineHotkeyGroups.BindingKey(member), pending.NormalizedRoutineId, StringComparison.OrdinalIgnoreCase))
                            attemptedHotkeyIdsByRoutineId[member.Id] = attemptedId;

            if (registeredRoutineIds.Count > 0)
            {
                _hotkeys.LogRegistrationGroupDeliverySummary("routine", [.. registeredRoutineIds]);
            }

            return new RoutineHotkeyRegistrationResult(registeredGroupCount, failedGroupCount, activeRoutines.Count)
            {
                AttemptedHotkeyIdsByRoutineId = attemptedHotkeyIdsByRoutineId,
            };
        }

        public void UnregisterRoutineHotkeys()
        {
            using IDisposable batch = _hotkeys.BeginRegistrationBatch();
            foreach (RoutineHotkeyRegistrationState state in _registeredRoutineHotkeysByRoutineId.Values)
            {
                _hotkeys.UnregisterHotkey(state.HotkeyId);
            }

            _registeredRoutineHotkeysByRoutineId.Clear();
        }

        public bool IsCurrentRoutineHotkeyRegistered(AudioRoutine routine) =>
            _registeredRoutineHotkeysByRoutineId.TryGetValue(RoutineHotkeyGroups.BindingKey(routine), out var binding) &&
            AppViewModel.AreHotkeyStringsEquivalent(binding.NormalizedHotkey, routine.Hotkey) &&
            IsCurrentLogicalHotkeyRegistered(binding.NormalizedHotkey, binding.HotkeyId);

        public void LogApplySettingsResults(HotkeyRegistrationResult result)
        {
            if (result.ToggleAppVisibility.Attempted)
            {
                if (result.ToggleAppVisibility.Registered) _logger.Info("AppViewModel", "Show / Hide App hotkey registered");
                else _logger.Warning("AppViewModel", "Failed to register Show / Hide App hotkey");
            }

            if (result.ShowAudioStatus.Attempted)
            {
                _logger.Log(result.ShowAudioStatus.Registered ? LogLevel.Info : LogLevel.Warning, "AppViewModel", $"audio-status-hotkey-register | success={result.ShowAudioStatus.Registered}");
            }
            if (result.QuickDevicePicker.Attempted)
            {
                _logger.Log(result.QuickDevicePicker.Registered ? LogLevel.Info : LogLevel.Warning, "AppViewModel", $"quick-device-picker-hotkey-register | success={result.QuickDevicePicker.Registered}");
            }
            if (result.VolumeMixer.Attempted)
            {
                _logger.Log(result.VolumeMixer.Registered ? LogLevel.Info : LogLevel.Warning, "AppViewModel", $"volume-mixer-hotkey-register | success={result.VolumeMixer.Registered}");
            }

            LogHotkeyGroupResult(result.Media, "media");
            LogHotkeyGroupResult(result.Mute, "mute");
            LogHotkeyGroupResult(result.ListenToInput, "listen");
            LogHotkeyGroupResult(result.VolumeStep, "volume-step");
            LogSwitchOnlyFailure(result.Switch);
        }

        private void LogHotkeyGroupResult(HotkeyGroupStatus status, string group)
        {
            if (!status.Attempted) return;
            if (status.Registered)
                _logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.HotkeysRegisterSuccess} | group={group}");
            else
                _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.HotkeysRegisterFailed} | group={group}");
        }

        public void LogSwitchOnlyFailure(SwitchHotkeyRegistrationResult result, string? context = null)
        {
            if (!result.HasFailures)
            {
                return;
            }

            string contextPrefix = string.IsNullOrWhiteSpace(context)
                ? string.Empty
                : $"context={context} ";

            _logger.Warning(
                "AppViewModel",
                () => $"{AppConstants.Audio.LogEvents.ViewModel.SwitchHotkeysRegisterFailed} | {contextPrefix}output={result.Output.Registered} input={result.Input.Registered} outputReverse={result.OutputReverse.Registered} inputReverse={result.InputReverse.Registered}");
        }

        public void LogRoutineRegistrationResult(RoutineHotkeyRegistrationResult result, string? context = null)
        {
            if (!result.HasFailures)
            {
                return;
            }

            string contextPrefix = string.IsNullOrWhiteSpace(context)
                ? string.Empty
                : $"context={context} ";

            _logger.Warning(
                "AppHotkeyRegistrationCoordinator",
                () => $"routine-hotkeys-register-failed | {contextPrefix}registeredGroups={result.RegisteredGroupCount} failedGroups={result.FailedGroupCount} activeRoutines={result.ActiveRoutineCount}");
        }

        private SwitchHotkeyRegistrationResult RegisterChangedSwitchHotkeysCore(
            Settings? previousSettings,
            Settings settings)
        {
            string outputSwitchHotkey = settings.DeviceSwitching.Output.HotkeysEnabled ? settings.DeviceSwitching.Output.SwitchHotkey : string.Empty;
            string outputReverseSwitchHotkey = settings.DeviceSwitching.Output.HotkeysEnabled ? settings.DeviceSwitching.Output.ReverseSwitchHotkey : string.Empty;
            string inputSwitchHotkey = settings.DeviceSwitching.Input.HotkeysEnabled ? settings.DeviceSwitching.Input.SwitchHotkey : string.Empty;
            string inputReverseSwitchHotkey = settings.DeviceSwitching.Input.HotkeysEnabled ? settings.DeviceSwitching.Input.ReverseSwitchHotkey : string.Empty;

            bool outputSwitchAttempted = previousSettings == null ||
                previousSettings.DeviceSwitching.Output.HotkeysEnabled != settings.DeviceSwitching.Output.HotkeysEnabled ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.DeviceSwitching.Output.SwitchHotkey, settings.DeviceSwitching.Output.SwitchHotkey);
            bool inputSwitchAttempted = previousSettings == null ||
                previousSettings.DeviceSwitching.Input.HotkeysEnabled != settings.DeviceSwitching.Input.HotkeysEnabled ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.DeviceSwitching.Input.SwitchHotkey, settings.DeviceSwitching.Input.SwitchHotkey);
            bool outputReverseSwitchAttempted = previousSettings == null ||
                previousSettings.DeviceSwitching.Output.HotkeysEnabled != settings.DeviceSwitching.Output.HotkeysEnabled ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.DeviceSwitching.Output.ReverseSwitchHotkey, settings.DeviceSwitching.Output.ReverseSwitchHotkey);
            bool inputReverseSwitchAttempted = previousSettings == null ||
                previousSettings.DeviceSwitching.Input.HotkeysEnabled != settings.DeviceSwitching.Input.HotkeysEnabled ||
                !AppViewModel.AreHotkeyStringsEquivalent(previousSettings.DeviceSwitching.Input.ReverseSwitchHotkey, settings.DeviceSwitching.Input.ReverseSwitchHotkey);

            bool outputSwitchRegistered = outputSwitchAttempted
                ? _hotkeys.RegisterOutputSwitchHotkey(outputSwitchHotkey)
                : IsCurrentLogicalHotkeyRegistered(outputSwitchHotkey, AppConstants.Hotkeys.OutputSwitchHotkeyId);
            bool inputSwitchRegistered = inputSwitchAttempted
                ? _hotkeys.RegisterInputSwitchHotkey(inputSwitchHotkey)
                : IsCurrentLogicalHotkeyRegistered(inputSwitchHotkey, AppConstants.Hotkeys.InputSwitchHotkeyId);
            bool outputReverseSwitchRegistered = outputReverseSwitchAttempted
                ? _hotkeys.RegisterOutputReverseSwitchHotkey(outputReverseSwitchHotkey)
                : IsCurrentLogicalHotkeyRegistered(outputReverseSwitchHotkey, AppConstants.Hotkeys.OutputReverseSwitchHotkeyId);
            bool inputReverseSwitchRegistered = inputReverseSwitchAttempted
                ? _hotkeys.RegisterInputReverseSwitchHotkey(inputReverseSwitchHotkey)
                : IsCurrentLogicalHotkeyRegistered(inputReverseSwitchHotkey, AppConstants.Hotkeys.InputReverseSwitchHotkeyId);

            return new SwitchHotkeyRegistrationResult(
                new(outputSwitchRegistered, outputSwitchAttempted),
                new(inputSwitchRegistered, inputSwitchAttempted),
                new(outputReverseSwitchRegistered, outputReverseSwitchAttempted),
                new(inputReverseSwitchRegistered, inputReverseSwitchAttempted));
        }

        private static bool AreEquivalentRoutineHotkeyBinding(AudioRoutine left, AudioRoutine right)
        {
            return string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
                left.Enabled == right.Enabled &&
                string.Equals(left.HotkeyCycleGroup, right.HotkeyCycleGroup, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(left.OutputDeviceId, right.OutputDeviceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(left.OutputDeviceName, right.OutputDeviceName, StringComparison.Ordinal) &&
                string.Equals(left.InputDeviceId, right.InputDeviceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(left.InputDeviceName, right.InputDeviceName, StringComparison.Ordinal) &&
                left.OutputVolumePercent == right.OutputVolumePercent &&
                left.OutputVolumeLowerOnly == right.OutputVolumeLowerOnly &&
                left.AppVolumeLowerOnly == right.AppVolumeLowerOnly &&
                left.InputVolumePercent == right.InputVolumePercent &&
                left.AppVolumePercent == right.AppVolumePercent &&
                left.AppMuteAction == right.AppMuteAction &&
                AreEquivalentAppAudioRules(left.AppAudioRules, right.AppAudioRules) &&
                left.CommunicationsOutput == right.CommunicationsOutput && left.CommunicationsInput == right.CommunicationsInput &&
                left.OutputMuteAction == right.OutputMuteAction && left.InputMuteAction == right.InputMuteAction &&
                left.InputMonitoringAction == right.InputMonitoringAction &&
                left.TriggerDelaySeconds == right.TriggerDelaySeconds &&
                left.TriggerFingerprint == right.TriggerFingerprint &&
                left.Conditions == right.Conditions && left.TriggerDevice == right.TriggerDevice && left.DeviceTransition == right.DeviceTransition &&
                left.TriggerKind == right.TriggerKind &&
                string.Equals(left.TriggerAppPath, right.TriggerAppPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(left.TargetAppPath, right.TargetAppPath, StringComparison.OrdinalIgnoreCase) &&
                left.RouteToApplication == right.RouteToApplication &&
                left.RestorePreviousAudioOnDeactivate == right.RestorePreviousAudioOnDeactivate;
        }

        private static bool AreEquivalentAppAudioRules(List<RoutineAppAudioRule>? left, List<RoutineAppAudioRule>? right)
        {
            int leftCount = left?.Count ?? 0;
            int rightCount = right?.Count ?? 0;
            if (leftCount != rightCount) return false;
            for (int i = 0; i < leftCount; i++)
            {
                if (!(left![i]?.ValueEquals(right![i]) ?? right![i] == null)) return false;
            }

            return true;
        }

        private static int ResolveRoutineHotkeyId(int preferredId, HashSet<int> usedIds)
        {
            if (preferredId >= AppConstants.Hotkeys.RoutineHotkeyIdBase &&
                preferredId < AppConstants.Hotkeys.RoutineHotkeyIdBase + AppConstants.Hotkeys.RoutineHotkeyIdMaxCount &&
                usedIds.Add(preferredId))
            {
                return preferredId;
            }

            for (int offset = 0; offset < AppConstants.Hotkeys.RoutineHotkeyIdMaxCount; offset++)
            {
                int candidateId = AppConstants.Hotkeys.RoutineHotkeyIdBase + offset;
                if (usedIds.Add(candidateId))
                {
                    return candidateId;
                }
            }

            throw new InvalidOperationException("No routine hotkey ids available.");
        }

        private bool IsCurrentLogicalHotkeyRegistered(string? configuredHotkey, int id)
        {
            if (string.IsNullOrWhiteSpace(configuredHotkey))
            {
                return true;
            }

            HotkeyRegistrationOutcome outcome = _hotkeys.GetLastRegistrationOutcome(id);
            return outcome.Kind is HotkeyRegistrationOutcomeKind.Registered or HotkeyRegistrationOutcomeKind.Fallback;
        }

        private bool AreCurrentLogicalHotkeysRegistered(params (string? Hotkey, int Id)[] registrations)
        {
            foreach ((string? hotkey, int id) in registrations)
            {
                if (!IsCurrentLogicalHotkeyRegistered(hotkey, id))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
