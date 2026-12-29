using AudioPilot.Logging;

namespace AudioPilot.Services.Audio
{
    internal sealed class RegistryPerAppAudioRoutingResetter : IPerAppAudioRoutingResetter
    {
        internal const string DefaultEndpointStorePath = @"Software\Microsoft\Multimedia\Audio\DefaultEndpoint";

        private readonly Logger _logger;
        private readonly IUserRegistryAccessor _registry;
        private readonly string _defaultEndpointStorePath;
        private readonly Func<bool> _clearPersistedRoutingPolicy;

        public RegistryPerAppAudioRoutingResetter(Logger logger)
            : this(CurrentUserRegistryAccessor.Instance, DefaultEndpointStorePath, logger, AudioPolicyConfig.TryClearAllPersistedApplicationDefaultEndpoints)
        {
        }

        internal RegistryPerAppAudioRoutingResetter(
            IUserRegistryAccessor registry,
            string defaultEndpointStorePath,
            Logger logger,
            Func<bool> clearPersistedRoutingPolicy)
        {
            _registry = registry;
            _defaultEndpointStorePath = defaultEndpointStorePath;
            _logger = logger;
            _clearPersistedRoutingPolicy = clearPersistedRoutingPolicy;
        }

        public PerAppAudioRoutingResetResult TryResetAll()
        {
            bool hadAssignments = false;
            try
            {
                hadAssignments = _registry.HasValuesOrSubKeys(_defaultEndpointStorePath);
                if (!hadAssignments)
                {
                    _logger.Info("RegistryPerAppAudioRoutingResetter", "No persisted per-app audio assignments found to reset");
                    return new PerAppAudioRoutingResetResult(Success: true, HadAssignments: false);
                }

                // Windows owns this store. Remaining entries may be newly assigned routes or
                // unrelated metadata. A failed or unconfirmed reset never authorizes deleting them.
                bool accepted = _clearPersistedRoutingPolicy();
                if (!accepted || _registry.HasValuesOrSubKeys(_defaultEndpointStorePath))
                {
                    _logger.Warning("RegistryPerAppAudioRoutingResetter", "Could not confirm per-app routing reset", nameof(TryResetAll));
                    return new PerAppAudioRoutingResetResult(Success: false, HadAssignments: true);
                }

                _logger.Info("RegistryPerAppAudioRoutingResetter", "Cleared persisted per-app audio assignments");
                return new PerAppAudioRoutingResetResult(Success: true, HadAssignments: true);
            }
            catch (Exception ex)
            {
                _logger.Warning("RegistryPerAppAudioRoutingResetter", "Failed to clear persisted per-app audio assignments", nameof(TryResetAll), ex);
                return new PerAppAudioRoutingResetResult(Success: false, HadAssignments: hadAssignments);
            }
        }
    }
}
