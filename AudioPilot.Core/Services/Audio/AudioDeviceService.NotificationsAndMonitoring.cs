using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio
{
    public partial class AudioDeviceService
    {
        internal event Action<DataFlow, Role, string?>? DefaultRoleChanged;
        internal event Action? DeviceDisplayNameChanged;
        internal event Action? DeviceNotificationRegistrationChanged;
        internal bool HasDeviceNotifications => _notificationRegistrationHelper.IsRegistered;

        private static readonly PropertyKey ListenEnabledKey = ToNotificationKey(AudioEndpointListenPropertyKeys.ListenEnabledPropertyKey);
        private static readonly PropertyKey ListenTargetKey = ToNotificationKey(AudioEndpointListenPropertyKeys.ListenRenderDevicePropertyKey);

        private static PropertyKey ToNotificationKey(NativePropertyKey key) => new(key.FormatId, (int)key.PropertyId);

        internal void QueueListenCheck(string deviceId)
        {
            if (_listenStateHelper.PendingRestore(deviceId) is not { } owner || !owner.TryQueueCheck()) return;
            if (!TryScheduleListenCheck(deviceId, owner)) owner.ClearQueuedCheck();
        }

        private bool TryScheduleListenCheck(string deviceId, InputListenRestore owner) =>
            TryRunBackgroundWork(token => RunListenCheckAsync(deviceId, owner, token), nameof(QueueListenCheck));

        internal async Task RunListenCheckAsync(string deviceId, InputListenRestore owner, CancellationToken token)
        {
            bool started = false;
            try
            {
                await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                {
                    // A notification during the read needs another pass.
                    started = true;
                    owner.ClearQueuedCheck();
                    _listenStateHelper.ObserveListenChange(deviceId, owner);
                }, token).ConfigureAwait(false);
            }
            finally
            {
                // A full or stopping COM worker can reject an already accepted background task.
                // Once started, the flag may belong to a newer notification.
                if (!started) owner.ClearQueuedCheck();
            }
        }

        private void NotifyAudioSessionCreated(AudioMixerMode mixerMode)
        {
            // A failing mixer observer must not suppress the routine monitor's wake-up.
            foreach (var subscriber in Delegate.EnumerateInvocationList(AudioSessionCreated))
            {
                try { subscriber(mixerMode); }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", "Audio session creation observer failed", nameof(NotifyAudioSessionCreated), ex);
                }
            }
        }

        private void NotifyAudioSessionLifecycleChanged(AudioSessionLifecycleSignal signal)
        {
            if (!_disposed && signal.MixerMode == AudioMixerMode.Output &&
                signal.Kind == AudioSessionLifecycleSignalKind.VolumeChanged &&
                signal.VolumePercent is float volume && signal.ProcessId is uint pid && pid != 0 &&
                _sessionProcessResolver.TryResolveProcessName(pid, out string processName))
            {
                _volumeService.UpdateSessionVolume(string.Empty, processName, volume);
            }

            foreach (var subscriber in Delegate.EnumerateInvocationList(AudioSessionLifecycleChanged))
            {
                try { subscriber(signal); }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", "Audio session lifecycle observer failed", nameof(NotifyAudioSessionLifecycleChanged), ex);
                }
            }
        }

        private void OnEndpointVolumeChanged(AudioMixerMode mixerMode, string endpointId, float volumePercent, bool isMuted)
        {
            _sessionMonitoringFacade.OnEndpointVolumeChanged(mixerMode, endpointId, volumePercent, isMuted);
        }

        private MMDeviceNotificationClient CreateDeviceNotificationSubscription()
        {
            _enumeratorLock.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                MMDeviceNotificationClient client = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
                client.DefaultDeviceChanged += (_, args) =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _logger.Trace("DeviceNotificationClient", () => $"Default device changed: Flow={args.Flow}, Role={args.Role}");
                    RecentChanges.DefaultChanged(args.Flow, args.Role, args.DeviceId);
                    foreach (var subscriber in DefaultRoleChanged?.GetInvocationList() ?? [])
                    {
                        try { ((Action<DataFlow, Role, string?>)subscriber)(args.Flow, args.Role, args.DeviceId); }
                        catch (Exception ex) { _logger.Warning("AudioDeviceService", "Default role observer failed", nameof(CreateDeviceNotificationSubscription), ex); }
                    }
                    OnDeviceSwitchNotification(args.Flow, args.Role);
                };
                client.DeviceAdded += (_, _) =>
                {
                    if (!_disposed)
                    {
                        _logger.Trace("DeviceNotificationClient", "Device added");
                        OnDeviceStateChange();
                    }
                };
                client.DeviceRemoved += (_, _) =>
                {
                    if (!_disposed)
                    {
                        _logger.Trace("DeviceNotificationClient", "Device removed");
                        OnDeviceStateChange();
                    }
                };
                client.DeviceStateChanged += (_, args) =>
                {
                    if (_disposed || (args.NewState != DeviceState.Active
                        && args.NewState != DeviceState.Disabled
                        && args.NewState != DeviceState.NotPresent
                        && args.NewState != DeviceState.Unplugged))
                    {
                        return;
                    }

                    _logger.Trace("DeviceNotificationClient", () => $"Device state changed: State={args.NewState}");
                    OnDeviceStateChange();
                };
                client.PropertyValueChanged += (_, args) =>
                {
                    if (_disposed) return;
                    if (_listenStateHelper.HasPendingRestores && !string.IsNullOrEmpty(args.DeviceId)
                        && (args.PropertyKey.Equals(ListenEnabledKey) || args.PropertyKey.Equals(ListenTargetKey)))
                    {
                        QueueListenCheck(args.DeviceId);
                        return;
                    }

                    if (!args.PropertyKey.Equals(PropertyKeys.PKEY_Device_FriendlyName)
                        && !args.PropertyKey.Equals(PropertyKeys.PKEY_DeviceInterface_FriendlyName))
                    {
                        return;
                    }

                    _deviceCacheAccessor()?.InvalidateCache();
                    _sessionService.InvalidateRecentMixerSnapshotState();

                    foreach (Delegate subscriber in DeviceDisplayNameChanged?.GetInvocationList() ?? [])
                    {
                        try { ((Action)subscriber)(); }
                        catch (Exception ex)
                        {
                            _logger.Warning("AudioDeviceService", "Device display-name observer failed", nameof(CreateDeviceNotificationSubscription), ex);
                        }
                    }
                };
                return client;
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        private IReadOnlyList<ISessionMonitorEndpoint> GetActivePlaybackMonitorEndpoints()
        {
            return SessionMonitorEndpointFactory.Materialize(GetActivePlaybackDevices());
        }

        private IReadOnlyList<ISessionMonitorEndpoint> GetActiveCaptureMonitorEndpoints()
        {
            return SessionMonitorEndpointFactory.Materialize(GetActiveCaptureDevices());
        }

        internal void AcquireSessionMonitoring(AudioMixerMode mixerMode)
        {
            _sessionMonitoringFacade.Acquire(mixerMode);
        }

        internal void ReleaseSessionMonitoring(AudioMixerMode mixerMode)
        {
            _sessionMonitoringFacade.Release(mixerMode);
        }

        internal void SetSessionProcessCacheActive(bool active) => _sessionService.SetProcessCacheActive(active);

        private void OnDeviceSwitchNotification(DataFlow flow, Role role)
        {
            _deviceStateMetricsTracker.TrackAndLog(_logger);
            DeviceCacheHelper? deviceCache = _deviceCacheAccessor();
            deviceCache?.InvalidateCache();

            Role relevantRole;
            AudioMixerMode mixerMode;
            if (flow == DataFlow.Render)
            {
                relevantRole = ResolveDetectionRole(GetConfiguredOutputRolesSnapshot(), Role.Multimedia);
                mixerMode = AudioMixerMode.Output;
            }
            else if (flow == DataFlow.Capture)
            {
                foreach (Delegate subscriber in DefaultMicrophoneRolesChanged?.GetInvocationList() ?? [])
                {
                    try { ((Action)subscriber)(); }
                    catch (Exception ex)
                    {
                        _logger.Warning("AudioDeviceService", "Microphone-role change subscriber failed", nameof(OnDeviceSwitchNotification), ex);
                    }
                }
                relevantRole = ResolveDetectionRole(GetConfiguredInputRolesSnapshot(), Role.Console);
                mixerMode = AudioMixerMode.Input;
            }
            else
            {
                return;
            }

            if (role != relevantRole)
            {
                return;
            }

            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.Trace("AudioDeviceService", () => $"Detected relevant default audio device change via notification | flow={flow} role={role} mode={mixerMode}");
            }

            _sessionService.InvalidateRecentMixerSnapshotState();
            UpdateSessionMonitoring();
            NotifyDefaultAudioDeviceChanged(flow, role);
        }

        private void NotifyDefaultAudioDeviceChanged(DataFlow flow, Role role)
        {
            Delegate[] subscribers = DefaultAudioDeviceChanged?.GetInvocationList() ?? [];
            foreach (Delegate subscriber in subscribers)
            {
                try
                {
                    ((Action<DataFlow, Role>)subscriber)(flow, role);
                }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", "Default-device change subscriber failed", nameof(NotifyDefaultAudioDeviceChanged), ex);
                }
            }
        }

        private void OnDeviceStateChange()
        {
            _deviceStateMetricsTracker.TrackAndLog(_logger);
            DeviceCacheHelper? deviceCache = _deviceCacheAccessor();
            deviceCache?.InvalidateCache();
            _sessionService.InvalidateRecentMixerSnapshotState();
            UpdateSessionMonitoring();
            foreach (Delegate subscriber in DeviceStateChanged?.GetInvocationList() ?? [])
            {
                try { ((Action)subscriber)(); }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", "Device-state change subscriber failed", nameof(OnDeviceStateChange), ex);
                }
            }
        }

        public void RegisterNotificationClient()
        {
            bool registered = HasDeviceNotifications;
            _notificationRegistrationHelper.Register();
            if (!registered && HasDeviceNotifications) DeviceNotificationRegistrationChanged?.Invoke();
        }

        public void UnregisterNotificationClient()
        {
            bool registered = HasDeviceNotifications;
            _notificationRegistrationHelper.Unregister();
            if (registered && !HasDeviceNotifications) DeviceNotificationRegistrationChanged?.Invoke();
        }

        private Task StopSessionMonitoringAndDrainAsync()
        {
            return _sessionMonitoringFacade.StopAndDrainAsync(_sessionMonitoringDrainOverride);
        }

        /// <summary>
        /// Reconciles audio-session monitoring against all active playback and recording endpoints.
        /// </summary>
        /// <remarks>
        /// Reconcile operations are debounced and executed in background work to absorb endpoint churn during hotplug
        /// storms. Existing endpoint subscriptions are retained when still active, new ones are attached, and stale
        /// ones are detached/disposed.
        /// </remarks>
        private void UpdateSessionMonitoring()
        {
            _sessionMonitoringFacade.Update();
        }

        /// <summary>
        /// Handles low-level session-creation notifications and restores cached playback-session volume.
        /// </summary>
        /// <remarks>
        /// Work is scheduled in background, then COM-sensitive session access is marshaled through the dedicated
        /// CoreAudio executor, with a short initialization delay for playback volume restoration. On completion it emits
        /// <see cref="AudioSessionCreated"/> so UI layers can coalesce mixer refreshes.
        /// </remarks>
        private void OnSessionCreated(AudioMixerMode mixerMode, string endpointId, ISessionMonitorSession newSession)
        {
            RunSessionCreatedErrorBoundary(() =>
            {
                ISessionMonitorSessionLease? acquiredLease = newSession.TryAcquireLease();
                if (acquiredLease == null)
                {
                    return;
                }

                ISessionMonitorSessionLease sessionLease = acquiredLease;
                bool queued = false;
                try
                {
                    queued = TryQueueSessionCreatedWork(
                        _disposed,
                        sessionLease,
                        TryRunBackgroundWork,
                        async shutdownToken =>
                        {
                            using (sessionLease)
                            {
                                await RunSessionCreatedHandlerAsync(
                                    token => TryRunSessionCreatedWorkBeforeNotifyAsync(
                                        () => _disposed,
                                        mixerMode == AudioMixerMode.Output ? _waitForSessionInitializationAsync : null,
                                        token => mixerMode == AudioMixerMode.Output ? ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                                        {
                                            sessionLease.UseNativeControl(sessionControl =>
                                            {
                                                if (sessionLease.State == AudioSessionState.AudioSessionStateExpired)
                                                {
                                                    return;
                                                }

                                                uint pid = sessionLease.ProcessId;
                                                if (pid != 0 &&
                                                    _sessionProcessResolver.TryResolveProcessName(pid, out string processName))
                                                {
                                                    _volumeService.ApplySavedVolume(sessionControl, processName, sessionLease.DisplayName, mixerMode, endpointId);
                                                }
                                            });
                                        }, token) : Task.CompletedTask,
                                        token),
                                    () =>
                                    {
                                        _sessionService.InvalidateRecentMixerSnapshotState();
                                        NotifyAudioSessionCreated(mixerMode);
                                    },
                                    ex => _logger.Error("AudioDeviceService", "Error handling new session", nameof(OnSessionCreated), ex),
                                    shutdownToken);
                            }
                        },
                        nameof(OnSessionCreated));
                }
                finally
                {
                    if (!queued)
                    {
                        sessionLease.Dispose();
                    }
                }
            }, ex => _logger.Error("AudioDeviceService", "Error in OnSessionCreated handler", nameof(OnSessionCreated), ex));
        }

        internal static void RunSessionCreatedErrorBoundary(Action body, Action<Exception> logOuterFailure)
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                logOuterFailure(ex);
            }
        }

        internal static bool TryQueueSessionCreatedWork(
            bool disposed,
            ISessionMonitorSessionLease? newSession,
            Func<Func<CancellationToken, Task>, string, bool> runBackgroundWork,
            Func<CancellationToken, Task> backgroundHandler,
            string context)
        {
            if (disposed || newSession == null)
            {
                return false;
            }

            return runBackgroundWork(backgroundHandler, context);
        }

        internal static async Task RunSessionCreatedHandlerAsync(
            Func<CancellationToken, Task<bool>> tryRunBeforeNotifyAsync,
            Action notifyAudioSessionCreated,
            Action<Exception> logBackgroundFailure,
            CancellationToken shutdownToken)
        {
            try
            {
                bool shouldNotify = await tryRunBeforeNotifyAsync(shutdownToken);
                if (shouldNotify)
                {
                    notifyAudioSessionCreated();
                }
            }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                logBackgroundFailure(ex);
            }
        }

        internal static async Task<bool> TryRunSessionCreatedWorkBeforeNotifyAsync(
            Func<bool> isDisposed,
            Func<CancellationToken, Task>? waitForInitializationAsync,
            Func<CancellationToken, Task> runRestoreAsync,
            CancellationToken shutdownToken)
        {
            if (shutdownToken.IsCancellationRequested || isDisposed())
            {
                return false;
            }

            if (waitForInitializationAsync != null) await waitForInitializationAsync(shutdownToken);

            if (shutdownToken.IsCancellationRequested || isDisposed())
            {
                return false;
            }

            await runRestoreAsync(shutdownToken);
            return true;
        }
    }
}
