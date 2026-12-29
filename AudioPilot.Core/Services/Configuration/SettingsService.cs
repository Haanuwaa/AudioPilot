using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Configuration
{
    public class SettingsService
    {
        private const int ErrorSharingViolation = 32;
        private const int ErrorLockViolation = 33;
        private string _primarySettingsPath;
        private string _primaryDevicesPath;
        private string _fallbackSettingsPath;
        private string _fallbackDevicesPath;
        private string _activeSettingsPath;
        private string _activeDevicesPath;
        private bool _useFallback;
        private bool _useLocalDeviceReferences;
        private readonly bool _preferPrimaryOverUnmarkedFallback;
        private (string MutexName, string MarkerPath) _profileIdentity;
        private readonly Logger _logger;
        private LocalizedText? _lastLoadUserWarning;
        private byte[]? _writableSettingsHash;
        private readonly DeviceReferenceFileWriter _deviceReferenceWriter;
        private sealed record SaveAttempt(DateTimeOffset CompletedUtc, bool Succeeded, string? Error);
        private SaveAttempt? _lastSaveAttempt;

        internal SettingsHealthSnapshot CaptureHealth(bool autoSaveEnabled, bool savePending)
        {
            SaveAttempt? attempt = Volatile.Read(ref _lastSaveAttempt);
            return new(autoSaveEnabled, savePending, _useFallback, attempt?.CompletedUtc,
                attempt?.Succeeded, attempt?.Error, _lastLoadUserWarning != null);
        }

        internal void RecordSaveFailure(Exception error) =>
            Volatile.Write(ref _lastSaveAttempt, new(DateTimeOffset.UtcNow, false, error.GetType().Name));

        public string? LastLoadUserWarning => _lastLoadUserWarning == null ? null : LocalizationService.English.Format(_lastLoadUserWarning);
        internal LocalizedText? LastLoadWarningResource => _lastLoadUserWarning;

        public SettingsService()
            : this(null, null)
        {
        }

        public SettingsService(string? primaryBaseDir, string? fallbackBaseDir)
            : this(primaryBaseDir, fallbackBaseDir, logger: null)
        {
        }

        internal SettingsService(string? primaryBaseDir, string? fallbackBaseDir, Logger? logger, string? deviceReferenceRoot = null)
        {
            _logger = logger ?? Logger.Instance;
            _deviceReferenceWriter = new DeviceReferenceFileWriter((path, text) => ExecuteWithSettingsLock(() =>
            {
                // A different process can reset the profile while we format the inventory.
                if (!IsCurrentDeviceReferencePath(path)) throw new IOException("Device reference location changed.");
                WriteFileAtomic(path, Encoding.UTF8.GetBytes(text), createBackup: false, deviceReference: true);
                return 0;
            }));
            bool defaultProfile = string.IsNullOrWhiteSpace(primaryBaseDir) && string.IsNullOrWhiteSpace(fallbackBaseDir);
            var profile = string.IsNullOrWhiteSpace(primaryBaseDir) || string.IsNullOrWhiteSpace(fallbackBaseDir)
                ? AppDataPaths.ResolveProfile() : default;
            string baseDir = string.IsNullOrWhiteSpace(primaryBaseDir) ? profile.Primary : primaryBaseDir;
            string fallbackRoot = string.IsNullOrWhiteSpace(fallbackBaseDir) ? profile.Fallback : fallbackBaseDir;
            if (deviceReferenceRoot == null && defaultProfile && profile.Installed)
                deviceReferenceRoot = AppDataPaths.GetLocalStateRoot();
            _useLocalDeviceReferences = deviceReferenceRoot != null;
            _primarySettingsPath = Path.Combine(baseDir, AppConstants.Files.SettingsFileName);
            _primaryDevicesPath = Path.Combine(deviceReferenceRoot ?? baseDir, AppConstants.Files.DeviceReferenceFileName);
            _fallbackSettingsPath = Path.Combine(fallbackRoot, AppConstants.Files.SettingsFileName);
            _fallbackDevicesPath = Path.Combine(deviceReferenceRoot ?? fallbackRoot, AppConstants.Files.DeviceReferenceFileName);

            _activeSettingsPath = _primarySettingsPath;
            _activeDevicesPath = _primaryDevicesPath;
            _preferPrimaryOverUnmarkedFallback = defaultProfile && profile.Portable;
            _profileIdentity = BuildProfileIdentity(_primarySettingsPath, _fallbackSettingsPath);
            if (HasFallbackLocationMarker())
            {
                _useFallback = true;
                SetActivePath(_fallbackSettingsPath);
            }

            _logger.Debug("SettingsService", "Initialized settings paths");
            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.Trace("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.InitPaths} | primarySettingsPath=configured fallbackSettingsPath=configured");
            }
        }

        internal void OverrideWriteTargetsForTests(string primarySettingsPath, string fallbackSettingsPath, bool useFallback = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(primarySettingsPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(fallbackSettingsPath);

            _primarySettingsPath = primarySettingsPath;
            _useLocalDeviceReferences = false;
            _primaryDevicesPath = Path.Combine(Path.GetDirectoryName(primarySettingsPath) ?? string.Empty, AppConstants.Files.DeviceReferenceFileName);
            _fallbackSettingsPath = fallbackSettingsPath;
            _profileIdentity = BuildProfileIdentity(primarySettingsPath, fallbackSettingsPath);
            _fallbackDevicesPath = Path.Combine(Path.GetDirectoryName(fallbackSettingsPath) ?? string.Empty, AppConstants.Files.DeviceReferenceFileName);
            _useFallback = useFallback;
            SetActivePath(useFallback ? _fallbackSettingsPath : _primarySettingsPath);
        }

        public string GetSettingsPath() => _activeSettingsPath;

        private static Func<bool>? _updateStartupBlockedCheck;

        internal static void RegisterUpdateStartupBlockedCheck(Func<bool> check) => _updateStartupBlockedCheck = check;

        public Settings LoadSettings() => LoadSettingsCore(persistOnLoad: _updateStartupBlockedCheck?.Invoke() != true);

        /// <summary>Loads normalized or recovered settings in memory without creating or repairing settings files.</summary>
        internal Settings LoadSettingsReadOnly(bool allowRecovery = true) => LoadSettingsCore(persistOnLoad: false, allowRecovery);

        // An unreadable profile or a backup may specify None. Stay silent until full recovery.
        internal static LogLevel ReadStartupLogLevel() =>
            TryReadDiagnosticsLogPolicyFast(out string? level, out _, out bool hasSettings)
                ? Logger.ParseLogLevel(level)
                : hasSettings ? LogLevel.None : LogLevel.Info;

        /// <summary>
        /// Reads only <c>Diagnostics.LogLevel</c> and <c>Diagnostics.RedactLogContent</c> using <see cref="Utf8JsonReader"/>,
        /// avoiding full <see cref="Settings"/> deserialization and reflection metadata on short-lived CLI startup.
        /// Returns <c>false</c> when the file is missing, non-UTF-8, malformed, or contains duplicate/invalid diagnostics keys.
        /// </summary>
        internal static bool TryReadDiagnosticsLogPolicyFast(
            out string? logLevel,
            out bool redactLogContent,
            out bool hasAnySettingsOrBackup) =>
            TryReadProfileHeader(false, out logLevel, out redactLogContent, out hasAnySettingsOrBackup, out _);

        // Interactive help must not create, recover, or rewrite a profile.
        internal static string? ReadCliLanguage() =>
            TryReadProfileHeader(true, out _, out _, out _, out string? language) ? language : null;

        private static bool TryReadProfileHeader(bool languageOnly, out string? logLevel,
            out bool redactLogContent, out bool hasAnySettingsOrBackup, out string? language)
        {
            language = null;
            logLevel = null;
            redactLogContent = true;
            // Only a successful lookup can establish that this is a new profile.
            hasAnySettingsOrBackup = true;
            try
            {
                var profile = AppDataPaths.ResolveProfile();
                string primaryPath = Path.Combine(profile.Primary, AppConstants.Files.SettingsFileName);
                string fallbackPath = Path.Combine(profile.Fallback, AppConstants.Files.SettingsFileName);
                var (_, markerPath) = BuildProfileIdentity(primaryPath, fallbackPath);
                var (settingsPath, exists, marked) = LocateSettings(primaryPath, fallbackPath, markerPath, profile.Portable);
                hasAnySettingsOrBackup = exists
                    || (marked && File.Exists(primaryPath))
                    || HasBackupSettingsFile(primaryPath)
                    || ((!profile.Portable || marked) && HasBackupSettingsFile(fallbackPath));
                if (!exists) return false;

                using var stream = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length <= 0 || stream.Length > AppConstants.Limits.MaxSettingsImportFileBytes) return false;

                int length = (int)stream.Length;
                byte[] rented = ArrayPool<byte>.Shared.Rent(length);
                try
                {
                    int totalRead = 0;
                    while (totalRead < length)
                    {
                        int read = stream.Read(rented, totalRead, length - totalRead);
                        if (read <= 0) break;
                        totalRead += read;
                    }

                    ReadOnlySpan<byte> utf8 = rented.AsSpan(0, totalRead);
                    if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
                    {
                        utf8 = utf8[3..];
                    }

                    var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
                    if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;

                    if (languageOnly) return TryReadAppLanguage(ref reader, out language);

                    bool seenDiagnostics = false;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject)
                        {
                            // Reject trailing garbage after the root JSON object.
                            return !reader.Read();
                        }

                        if (reader.TokenType != JsonTokenType.PropertyName) return false;

                        bool isDiagnostics = reader.ValueTextEquals("Diagnostics"u8)
                            || string.Equals(reader.GetString(), "Diagnostics", StringComparison.OrdinalIgnoreCase);
                        if (!reader.Read()) return false;

                        if (!isDiagnostics)
                        {
                            reader.Skip();
                            continue;
                        }

                        if (seenDiagnostics) return false;
                        seenDiagnostics = true;

                        if (reader.TokenType == JsonTokenType.Null)
                        {
                            continue;
                        }

                        if (reader.TokenType != JsonTokenType.StartObject) return false;

                        bool seenLogLevel = false;
                        bool seenRedact = false;
                        while (reader.Read())
                        {
                            if (reader.TokenType == JsonTokenType.EndObject) break;
                            if (reader.TokenType != JsonTokenType.PropertyName) return false;

                            if (reader.ValueTextEquals("LogLevel"u8)
                                || string.Equals(reader.GetString(), "LogLevel", StringComparison.OrdinalIgnoreCase))
                            {
                                if (seenLogLevel || !reader.Read()) return false;
                                seenLogLevel = true;
                                if (reader.TokenType == JsonTokenType.String)
                                {
                                    logLevel = reader.GetString();
                                }
                                else if (reader.TokenType == JsonTokenType.Null)
                                {
                                    logLevel = null;
                                }
                                else
                                {
                                    return false;
                                }
                            }
                            else if (reader.ValueTextEquals("RedactLogContent"u8)
                                || string.Equals(reader.GetString(), "RedactLogContent", StringComparison.OrdinalIgnoreCase))
                            {
                                if (seenRedact || !reader.Read()) return false;
                                seenRedact = true;
                                if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
                                {
                                    redactLogContent = reader.GetBoolean();
                                }
                                else
                                {
                                    return false;
                                }
                            }
                            else
                            {
                                if (!reader.Read()) return false;
                                reader.Skip();
                            }
                        }
                    }

                    return false;
                }
                finally
                {
                    // Even this narrow policy read buffers the full profile, including private paths and window titles.
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryReadAppLanguage(ref Utf8JsonReader reader, out string? language)
        {
            language = null;
            bool seenApp = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool app = reader.ValueTextEquals("App"u8) || "App".Equals(reader.GetString(), StringComparison.OrdinalIgnoreCase);
                if (!reader.Read()) return false;
                if (!app)
                {
                    reader.Skip();
                    continue;
                }
                if (seenApp || reader.TokenType != JsonTokenType.StartObject) return false;
                seenApp = true;
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    bool match = reader.ValueTextEquals("Language"u8) || "Language".Equals(reader.GetString(), StringComparison.OrdinalIgnoreCase);
                    if (!reader.Read()) return false;
                    if (!match) reader.Skip();
                    else if (language != null || reader.TokenType != JsonTokenType.String || reader.ValueSpan.Length > 128) return false;
                    else language = reader.GetString();
                }
                if (reader.TokenType != JsonTokenType.EndObject) return false;
            }
            return reader.TokenType == JsonTokenType.EndObject && !reader.Read();
        }

        private Settings LoadSettingsCore(bool persistOnLoad, bool allowRecovery = true)
        {
            return ExecuteWithSettingsLock(() =>
            {
                _lastLoadUserWarning = null;

                var (settingsPath, exists, _) = LocateSettings();
                SetActivePath(settingsPath);
                _useFallback = string.Equals(settingsPath, _fallbackSettingsPath, StringComparison.OrdinalIgnoreCase);

                try
                {
                    if (!exists)
                    {
                        if (!allowRecovery) throw SettingsFailure.WithPresentation(
                            new FileNotFoundException("Settings file is unavailable.", settingsPath), "Validation_SettingsUnavailable");
                        _logger.Info("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.LoadDefaults} | reason=file-missing");
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.Trace("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.LoadDefaultsPath} | origin={(_useFallback ? "fallback" : "primary")}");
                        }

                        Settings? recoveredFromBackup = TryLoadSettingsFromAnyBackup(settingsPath);
                        if (recoveredFromBackup != null)
                        {
                            if (persistOnLoad && !SettingsSchema.IsNewerVersion(recoveredFromBackup.SchemaVersion))
                                TryPersistSettingsOnLoad(recoveredFromBackup, "restore-missing-from-backup");
                            _lastLoadUserWarning ??= new("Recovery_SettingsMissingRestored");
                            return recoveredFromBackup;
                        }

                        var defaults = new Settings();
                        if (persistOnLoad) TryPersistSettingsOnLoad(defaults, "create-defaults-on-missing");
                        _lastLoadUserWarning = null;
                        return defaults;
                    }

                    ReadOnlyMemory<byte> json = ReadActiveSettings(settingsPath);
                    using JsonDocument document = JsonDocument.Parse(json);
                    JsonElement root = document.RootElement;
                    if (GetNewerSchemaVersion(root) is { } newerSchema)
                        return LoadNewerSettings(root, newerSchema, settingsPath, allowRecovery);

                    var settings = ReadCurrentSettings(root) ?? throw SettingsFailure.WithPresentation(
                        new JsonException("Settings file must contain a settings object."), "Validation_SettingsObject");
                    if (persistOnLoad)
                    {
                        _writableSettingsHash = SHA256.HashData(json.Span);
                    }

                    CanonicalRewriteAnalysis rewriteAnalysis = persistOnLoad ? AnalyzeCanonicalRewrite(json, root, settings) : CanonicalRewriteAnalysis.None;
                    if (rewriteAnalysis.RequiresRewrite)
                    {
                        _logger.Info(
                            "SettingsService",
                            () => $"{AppConstants.Audio.LogEvents.Settings.SaveOnLoad} | reason=canonical-rewrite unknownKeys={rewriteAnalysis.UnknownKeyCount} missingKeys={rewriteAnalysis.MissingKeyCount} valueChanges={rewriteAnalysis.HasValueOnlyChanges}");

                        TryPersistSettingsOnLoad(settings, "canonical-rewrite");
                    }

                    _logger.Debug("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.LoadSuccess} | outputCycleCount={settings.DeviceSwitching.Output.CycleDevices.Count} inputCycleCount={settings.DeviceSwitching.Input.CycleDevices.Count} runAtStartup={settings.Startup.Enabled} theme={settings.App.Theme}");

                    return settings;
                }
                catch (Exception ex) when (allowRecovery && ex is JsonException or InvalidDataException { InnerException: DecoderFallbackException })
                {
                    _logger.Error("SettingsService", "JSON deserialization error - file may be corrupted", nameof(LoadSettings), ex);
                    Settings? fallbackRecovered = TryLoadSettingsFromFallbackFile(settingsPath);
                    if (fallbackRecovered != null)
                    {
                        _lastLoadUserWarning ??= new("Recovery_SettingsInvalidFallback");
                        return fallbackRecovered;
                    }

                    Settings? recovered = TryLoadSettingsFromAnyBackup(settingsPath);
                    if (recovered != null)
                    {
                        _lastLoadUserWarning ??= new("Recovery_SettingsInvalidRestored");
                        return recovered;
                    }

                    _lastLoadUserWarning = new("Recovery_SettingsFileUnreadableDefaults");
                    return new Settings();
                }
                catch (JsonException ex) when (ex.GetType() != typeof(JsonException))
                {
                    throw new JsonException(ex.Message, ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
                }
                catch (InvalidDataException ex) when (allowRecovery)
                {
                    _logger.Error("SettingsService", "Settings file schema is unsupported", nameof(LoadSettings), ex);
                    Settings? fallbackRecovered = TryLoadSettingsFromFallbackFile(settingsPath);
                    if (fallbackRecovered != null)
                    {
                        _lastLoadUserWarning ??= new("Recovery_SettingsSchemaFallback");
                        return fallbackRecovered;
                    }

                    Settings? recovered = TryLoadSettingsFromAnyBackup(settingsPath);
                    if (recovered != null)
                    {
                        _lastLoadUserWarning ??= new("Recovery_SettingsSchemaRestored");
                        return recovered;
                    }

                    _lastLoadUserWarning = new("Recovery_SettingsSchemaDefaults");
                    return new Settings();
                }
            });
        }

        public void SaveSettings(Settings settings)
        {
            try
            {
                ExecuteWithSettingsLock(() =>
                {
                    SaveSettingsInternal(settings);
                    Volatile.Write(ref _lastSaveAttempt, new(DateTimeOffset.UtcNow, true, null));
                    return 0;
                });
            }
            catch (Exception ex) { RecordSaveFailure(ex); throw; }
        }

        internal string ReadTextFileWithSettingsLock(string path)
        {
            return ExecuteWithSettingsLock(() => SettingsTransferService.ReadTextFile(path));
        }

        private void SaveSettingsInternal(Settings settings)
        {
            try
            {
                SettingsSchema.EnsureWritableVersion(settings.SchemaVersion);
                SettingsValidationService.Normalize(settings);
                bool fallbackIsAuthoritative = HasFallbackLocationMarker();
                // Another process may have reset this profile since we loaded it.
                // Preserve an unmarked recovery file only for profiles that allow it.
                _useFallback = fallbackIsAuthoritative
                    || (_useFallback && !_preferPrimaryOverUnmarkedFallback && File.Exists(_fallbackSettingsPath));
                _logger.Debug("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveStart} | outputCycleCount={settings.DeviceSwitching.Output.CycleDevices.Count} inputCycleCount={settings.DeviceSwitching.Input.CycleDevices.Count} runAtStartup={settings.Startup.Enabled} theme={settings.App.Theme}");
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    string targetPath = _useFallback ? _fallbackSettingsPath : _primarySettingsPath;
                    _logger.Trace("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveTargetPath} | target={GetSettingsFileLogTarget(targetPath)}");
                }

                byte[] json = JsonSerializer.SerializeToUtf8Bytes(settings, SettingsJson.Options);
                EnsureSaveSizeAllowed(json.Length);

                if (!_useFallback)
                {
                    try
                    {
                        WriteFileAtomic(_primarySettingsPath, json, createBackup: true);
                        SetActivePath(_primarySettingsPath);
                        _logger.Debug("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveSuccess} | mode=primary");
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.Trace("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveSuccessPath} | target={GetSettingsFileLogTarget(_primarySettingsPath)}");
                        }
                        return;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.Warning(
                            "SettingsService",
                            () => $"settings-save-primary-access-denied-fallback | target={GetSettingsFileLogTarget(_primarySettingsPath)} error={ex.GetType().Name}",
                            nameof(SaveSettingsInternal),
                            ex);
                    }
                    catch (IOException ex) when (ex is not EndOfStreamException && (ex.HResult & 0xFFFF) is not (ErrorSharingViolation or ErrorLockViolation))
                    {
                        _logger.Warning(
                            "SettingsService",
                            () => $"settings-save-primary-io-fallback | target={GetSettingsFileLogTarget(_primarySettingsPath)} error={ex.GetType().Name}",
                            nameof(SaveSettingsInternal),
                            ex);
                    }
                }

                if (!fallbackIsAuthoritative && File.Exists(_primarySettingsPath))
                {
                    // An older fallback may have been loaded before the primary file changed.
                    ReadOnlyMemory<byte>? primaryContent = null;
                    try { primaryContent = ReadBoundedSettings(_primarySettingsPath); }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException ex) when (ex is not EndOfStreamException && (ex.HResult & 0xFFFF) is not (ErrorSharingViolation or ErrorLockViolation)) { }
                    if (primaryContent != null) EnsureFileSchemaIsWritable(_primarySettingsPath, primaryContent.Value);
                }

                WriteFileAtomic(_fallbackSettingsPath, json, createBackup: true);
                string markerPath = _profileIdentity.MarkerPath;
                if (!File.Exists(markerPath)) WriteFileAtomic(markerPath, "fallback\n"u8, createBackup: false);
                _useFallback = true;
                SetActivePath(_fallbackSettingsPath);
                _logger.Debug("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveSuccess} | mode=fallback");
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveSuccessPath} | target={GetSettingsFileLogTarget(_fallbackSettingsPath)}");
                }
            }
            catch (InvalidDataException ex)
            {
                _logger.Warning("SettingsService", () => $"settings-save-refused | reason={ex.Message}", nameof(SaveSettings), ex);
                throw;
            }
            catch (IOException ex)
            {
                _logger.Error("SettingsService", "IO error saving settings file", nameof(SaveSettings), ex);
                throw SettingsFailure.WithPresentation(new IOException("Failed to save settings.", ex),
                    "Dialog_GuidanceAndDetails", new LocalizedText("Message_FailedToSaveSettings"), ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.Error("SettingsService", "Access denied when saving settings file", nameof(SaveSettings), ex);
                throw SettingsFailure.WithPresentation(new IOException("Failed to save settings.", ex),
                    "Dialog_GuidanceAndDetails", new LocalizedText("Message_FailedToSaveSettings"), ex.Message);
            }
            catch (Exception ex)
            {
                _logger.Error("SettingsService", "Unexpected error saving settings", nameof(SaveSettings), ex);
                throw SettingsFailure.WithPresentation(new IOException("Failed to save settings.", ex),
                    "Dialog_GuidanceAndDetails", new LocalizedText("Message_FailedToSaveSettings"), ex.Message);
            }
        }

        public bool SettingsFileExists()
        {
            return ExecuteWithSettingsLock(() =>
            {
                var (settingsPath, exists, marked) = LocateSettings();
                // A primary backup can supply recovery data without changing the marked save location.
                if (!exists) exists = HasBackupSettingsFile(_primarySettingsPath);
                if (!exists && (!_preferPrimaryOverUnmarkedFallback || marked) && HasBackupSettingsFile(_fallbackSettingsPath))
                {
                    exists = true;
                    settingsPath = _fallbackSettingsPath;
                }
                SetActivePath(settingsPath);
                _useFallback = string.Equals(settingsPath, _fallbackSettingsPath, StringComparison.OrdinalIgnoreCase);

                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.ExistsCheck} | exists={exists} activeTarget={GetSettingsFileLogTarget(_activeSettingsPath)} useFallback={_useFallback}");
                }
                return exists;
            });
        }

        public void GenerateDeviceReferenceFile(
            IEnumerable<CycleDevice> outputDevices,
            IEnumerable<CycleDevice> inputDevices,
            bool anonymizeIds = false)
        {
            try
            {
                string path = _activeDevicesPath;
                if (!IsCurrentDeviceReferencePath(path)) return;
                bool written = _deviceReferenceWriter.WriteIfChanged(path, outputDevices, inputDevices, anonymizeIds);
                _logger.Debug("SettingsService", () => written
                    ? $"{AppConstants.Audio.LogEvents.Settings.GenerateDeviceReferenceSuccess} | target={GetDevicesFileLogTarget()}"
                    : $"{AppConstants.Audio.LogEvents.ViewModel.App.DeviceReferenceSkip} | reason=content-unchanged");
            }
            catch (Exception ex)
            {
                _logger.Warning("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.GenerateDeviceReferenceFailed} | target={GetDevicesFileLogTarget()}", nameof(GenerateDeviceReferenceFile), ex);
            }
        }

        private string GetDevicesFileLogTarget()
        {
            string fileName = GetFileNameForLog(_activeDevicesPath);
            string origin = _useLocalDeviceReferences ? "local" : GetPathOrigin(_activeDevicesPath, _fallbackDevicesPath);
            return $"{origin}:{fileName}";
        }

        private string GetSettingsFileLogTarget(string path)
        {
            string fileName = GetFileNameForLog(path);
            string origin = GetPathOrigin(path, _fallbackSettingsPath);
            return $"{origin}:{fileName}";
        }

        private static string GetPathOrigin(string path, string fallbackPath)
        {
            return string.Equals(path, fallbackPath, StringComparison.OrdinalIgnoreCase)
                ? "fallback"
                : "primary";
        }

        private static string GetFileNameForLog(string path)
        {
            string? fileName = Path.GetFileName(path);
            return string.IsNullOrWhiteSpace(fileName) ? "<unknown>" : fileName;
        }

        private bool CanAccessFallbackStorage() => !_preferPrimaryOverUnmarkedFallback || HasFallbackLocationMarker();

        private bool IsCurrentDeviceReferencePath(string path) =>
            !_preferPrimaryOverUnmarkedFallback
            || string.Equals(path, HasFallbackLocationMarker() ? _fallbackDevicesPath : _primaryDevicesPath, StringComparison.OrdinalIgnoreCase);

        private string[] GetAccessibleSettingsPaths() => CanAccessFallbackStorage()
            ? [.. new[] { _primarySettingsPath, _fallbackSettingsPath }.Distinct(StringComparer.OrdinalIgnoreCase)]
            : [_primarySettingsPath];

        private IEnumerable<string> GetAccessibleDeviceReferencePaths()
        {
            yield return _primaryDevicesPath;
            if (CanAccessAlternateDeviceReference()) yield return _fallbackDevicesPath;
        }

        private bool CanAccessAlternateDeviceReference() =>
            !string.Equals(_primaryDevicesPath, _fallbackDevicesPath, StringComparison.OrdinalIgnoreCase)
                && CanAccessFallbackStorage();

        internal bool HasDeviceReferenceFiles() =>
            File.Exists(_primaryDevicesPath) || (CanAccessAlternateDeviceReference() && File.Exists(_fallbackDevicesPath));

        internal bool DeleteDeviceReferenceFiles(bool plaintextOnly = false)
        {
            return ExecuteWithSettingsLock(() =>
            {
                bool succeeded = true;
                foreach (string path in GetAccessibleDeviceReferencePaths())
                {
                    try
                    {
                        if (DeviceReferenceFileWriter.ReadMode(path) is { } mode
                            && (!plaintextOnly || mode == DeviceReferenceFileMode.Plaintext))
                            File.Delete(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        succeeded = false;
                        _logger.Warning("SettingsService", () => $"device-reference-delete-failed | error={ex.GetType().Name}", nameof(DeleteDeviceReferenceFiles));
                    }
                }
                return succeeded;
            });
        }

        public void DeleteSettingsFiles()
        {
            ExecuteWithSettingsLock(() =>
            {
                string[] settingsPaths = GetAccessibleSettingsPaths();
                string[] deviceReferencePaths = [.. GetAccessibleDeviceReferencePaths()
                    .Where(static path => DeviceReferenceFileWriter.ReadMode(path) != null)];
                List<(string Original, string Recovery)> snapshots = [];
                bool deletionStarted = false;
                bool committed = false;
                try
                {
                    foreach (string path in settingsPaths.SelectMany(path => new[] { path }.Concat(EnumerateBackupCandidates(path)))
                        .Append(_profileIdentity.MarkerPath)
                        .Concat(deviceReferencePaths)
                        .Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!File.Exists(path)) continue;
                        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                            throw SettingsFailure.WithPresentation(new UnauthorizedAccessException("A settings file is read-only."),
                                "Validation_SettingsReadOnly");
                        string recoveryPath = path + $".reset-{Guid.NewGuid():N}.tmp";
                        snapshots.Add((path, recoveryPath));
                        File.Copy(path, recoveryPath);
                    }

                    deletionStarted = true;
                    foreach ((string original, _) in snapshots) File.Delete(original);
                    committed = true;
                    _useFallback = false;
                    SetActivePath(_primarySettingsPath);
                    return 0;
                }
                catch (Exception ex)
                {
                    List<Exception> failures = [ex];
                    foreach ((string original, string recovery) in snapshots)
                    {
                        try
                        {
                            if (deletionStarted && !File.Exists(original) && File.Exists(recovery)) File.Move(recovery, original);
                        }
                        catch (Exception restoreException)
                        {
                            failures.Add(restoreException);
                            _logger.Warning("SettingsService", () => $"settings-reset-restore-failed | target={GetSettingsFileLogTarget(original)} recovery={GetSettingsFileLogTarget(recovery)}", nameof(DeleteSettingsFiles), restoreException);
                        }
                    }
                    throw SettingsFailure.WithPresentation(new AggregateException("Settings reset failed; removed files were restored where possible.", failures),
                        "Recovery_SettingsResetFailed");
                }
                finally
                {
                    foreach ((string original, string recovery) in snapshots)
                    {
                        if (!committed && !File.Exists(original)) continue;
                        try { File.Delete(recovery); }
                        catch (Exception ex)
                        {
                            _logger.Warning("SettingsService", () => $"settings-reset-recovery-cleanup-failed | target={GetSettingsFileLogTarget(recovery)}", nameof(DeleteSettingsFiles), ex);
                        }
                    }
                    foreach (string path in settingsPaths) RemoveEmptySettingsBackupDirectory(path);
                }
            });
        }

        // Startup logging and normal loads must agree on ownership, even when the
        // marked file is missing. Never probe an unmarked portable fallback.
        private (string Path, bool Exists, bool Marked) LocateSettings() =>
            LocateSettings(_primarySettingsPath, _fallbackSettingsPath, _profileIdentity.MarkerPath, _preferPrimaryOverUnmarkedFallback);

        private static (string Path, bool Exists, bool Marked) LocateSettings(
            string primaryPath, string fallbackPath, string markerPath, bool requireMarker)
        {
            if (File.Exists(markerPath))
                return (fallbackPath, ProfileFileExists(fallbackPath), true);
            if (ProfileFileExists(primaryPath))
                return (primaryPath, true, false);
            if (!requireMarker && ProfileFileExists(fallbackPath))
                return (fallbackPath, true, false);
            return (primaryPath, false, false);

            // File.Exists also returns false for access errors, which must never
            // authorize creating a new profile over an inaccessible one.
            static bool ProfileFileExists(string path)
            {
                try { return (File.GetAttributes(path) & FileAttributes.Directory) == 0; }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
            }
        }

        /// <summary>Scopes fallback authority to this pair of locations without persisting either directory path.</summary>
        private bool HasFallbackLocationMarker() => File.Exists(_profileIdentity.MarkerPath);

        private Settings? TryLoadSettingsFromBackup(string failedPath)
        {
            foreach (string backupPath in EnumerateBackupCandidates(failedPath))
            {
                if (!File.Exists(backupPath))
                {
                    continue;
                }

                try
                {
                    Settings? settings = ReadRecoverySettings(backupPath);
                    if (settings == null)
                    {
                        continue;
                    }

                    _logger.Warning("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.RecoveredFromBackup} | source={GetSettingsFileLogTarget(backupPath)}");
                    return settings;
                }
                catch (Exception ex)
                {
                    _logger.Warning(
                        "SettingsService",
                        () => $"settings-backup-candidate-failed | source={GetSettingsFileLogTarget(backupPath)} error={ex.GetType().Name}",
                        nameof(TryLoadSettingsFromBackup),
                        ex);
                }
            }

            return null;
        }

        private Settings? TryLoadSettingsFromAnyBackup(string failedPath)
        {
            Settings? recovered = TryLoadSettingsFromBackup(failedPath);
            if (recovered != null)
            {
                return recovered;
            }

            if (_preferPrimaryOverUnmarkedFallback && !HasFallbackLocationMarker()
                && string.Equals(failedPath, _primarySettingsPath, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string alternatePath = string.Equals(failedPath, _primarySettingsPath, StringComparison.OrdinalIgnoreCase)
                ? _fallbackSettingsPath
                : _primarySettingsPath;

            return TryLoadSettingsFromBackup(alternatePath);
        }

        private static bool HasBackupSettingsFile(string baseSettingsPath)
        {
            foreach (string backupPath in EnumerateBackupCandidates(baseSettingsPath))
            {
                if (File.Exists(backupPath))
                {
                    return true;
                }
            }

            return false;
        }

        private Settings? TryLoadSettingsFromFallbackFile(string failedPath, bool activate = true)
        {
            if ((_preferPrimaryOverUnmarkedFallback && !HasFallbackLocationMarker())
                || !string.Equals(failedPath, _primarySettingsPath, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!File.Exists(_fallbackSettingsPath))
            {
                return null;
            }

            try
            {
                Settings? settings = ReadRecoverySettings(_fallbackSettingsPath);
                if (settings == null || !activate) return settings;

                _useFallback = true;
                SetActivePath(_fallbackSettingsPath);
                _logger.Warning("SettingsService", () => $"settings-load-fallback-used | reason=primary-load-failed target={GetSettingsFileLogTarget(_fallbackSettingsPath)}");
                return settings;
            }
            catch (Exception ex)
            {
                _logger.Warning("SettingsService", () => $"settings-load-fallback-failed | target={GetSettingsFileLogTarget(_fallbackSettingsPath)} error={ex.GetType().Name}", nameof(TryLoadSettingsFromFallbackFile), ex);
                return null;
            }
        }

        private void TryPersistSettingsOnLoad(Settings settings, string reason)
        {
            try
            {
                SaveSettingsInternal(settings);
                _logger.Info("SettingsService", () => $"settings-persisted-during-load | reason={reason} target={GetSettingsFileLogTarget(_activeSettingsPath)}");
            }
            catch (Exception ex)
            {
                _logger.Warning("SettingsService", () => $"settings-persist-during-load-failed | reason={reason} error={ex.GetType().Name}", nameof(TryPersistSettingsOnLoad), ex);
            }
        }

        // A locked file can be valid. Never activate stale routines or give a caller
        // a backup/default model it could save over the original once the lock clears.
        private static ReadOnlyMemory<byte> ReadActiveSettings(string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return ReadBoundedSettings(path); }
                catch (IOException ex) when (attempt < 2 && (ex.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
                catch (IOException ex)
                {
                    throw SettingsFailure.WithPresentation(new IOException("Settings file is unavailable.", ex),
                        "Validation_SettingsUnavailable");
                }
            }
        }

        // Read one bounded snapshot. Keep the normal UTF-8 path in bytes for parsing,
        // comparison and hashing. Never trust a partial read as a writable profile.
        private static ReadOnlyMemory<byte> ReadBoundedSettings(string path, byte[]? scratch = null)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long fileLength = stream.Length;
            if (fileLength > AppConstants.Limits.MaxSettingsImportFileBytes) throw SettingsFileTooLarge();

            int length = (int)fileLength;
            byte[] buffer = scratch != null && scratch.Length >= length ? scratch : new byte[length];
            ReadOnlyMemory<byte> content = buffer.AsMemory(0, length);
            if (stream.ReadAtLeast(buffer.AsSpan(0, length), length, throwOnEndOfStream: false) != length || stream.ReadByte() != -1)
                throw SettingsFailure.WithPresentation(new EndOfStreamException("The settings file changed during the read."), "Validation_SettingsUnavailable");

            // JsonDocument decodes strings lazily, even in fields that may be discarded.
            // All UTF-16/32 BOMs are invalid UTF-8. The strict import decoder accepts
            // those encodings and rejects malformed text without substituting characters.
            if (!System.Text.Unicode.Utf8.IsValid(content.Span))
                return Encoding.UTF8.GetBytes(SettingsTransferService.DecodeText(content.Span));

            return content.Span.StartsWith(Encoding.UTF8.Preamble) ? content[Encoding.UTF8.Preamble.Length..] : content;
        }

        private static InvalidDataException SettingsFileTooLarge()
        {
            const int limitMiB = AppConstants.Limits.MaxSettingsImportFileBytes / (1024 * 1024);
            return SettingsFailure.WithPresentation(
                new InvalidDataException($"The existing settings file exceeds {limitMiB} MiB and cannot be safely replaced."),
                "Message_SettingsFileTooLarge", limitMiB);
        }

        private Settings? ReadRecoverySettings(string sourcePath)
        {
            using JsonDocument document = JsonDocument.Parse(ReadBoundedSettings(sourcePath));
            JsonElement root = document.RootElement;
            if (GetNewerSchemaVersion(root) is { } newerSchema)
                return LoadNewerSettings(root, newerSchema, sourcePath, allowRecovery: true);

            return ReadCurrentSettings(root);
        }

        private static Settings? ReadCurrentSettings(JsonElement root)
        {
            Settings? settings = root.Deserialize<Settings>(SettingsJson.Options);
            if (settings != null) NormalizeCurrentSettings(settings);
            return settings;
        }

        private Settings LoadNewerSettings(JsonElement root, string schemaVersion, string sourcePath, bool allowRecovery)
        {
            var warning = new LocalizedText("Recovery_SettingsNewerSchema", schemaVersion);
            if (!allowRecovery)
                throw SettingsFailure.WithPresentation(new InvalidDataException(LocalizationService.English.Format(warning)),
                    warning.Key, schemaVersion);

            _lastLoadUserWarning = warning;
            _logger.Warning("SettingsService",
                () => $"settings-schema-newer-than-supported | source={GetSettingsFileLogTarget(sourcePath)} sourceSchema={schemaVersion} supported={Settings.CurrentSchemaVersion}");

            Settings? settings = null;
            try { settings = SettingsJson.ReadNewerProfile(root); }
            catch (JsonException) { }
            settings ??= new Settings();
            settings.SchemaVersion = schemaVersion;
            SettingsValidationService.EnsureRequiredStructure(settings);
            return settings;
        }

        private static void NormalizeCurrentSettings(Settings settings)
        {
            SettingsSchema.EnsureWritableVersion(settings.SchemaVersion);
            SettingsValidationService.Normalize(settings);
        }

        private void SetActivePath(string settingsPath)
        {
            _activeSettingsPath = settingsPath;
            _activeDevicesPath = string.Equals(settingsPath, _primarySettingsPath, StringComparison.OrdinalIgnoreCase)
                ? _primaryDevicesPath
                : _fallbackDevicesPath;
        }

        /// <summary>
        /// Commits settings with a fixed pending recovery snapshot before rotating history. A blocked rotation
        /// leaves that snapshot recoverable without failing an already committed save or creating unbounded files.
        /// </summary>
        private void WriteFileAtomic(string path, ReadOnlySpan<byte> content, bool createBackup, bool deviceReference = false)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            if (createBackup && File.Exists(path))
            {
                // Most edits leave the file close to its previous size. Borrow storage
                // only for the comparison and clear the entire buffer before returning it.
                byte[] scratch = ArrayPool<byte>.Shared.Rent(content.Length);
                try
                {
                    ReadOnlyMemory<byte> currentContent = ReadBoundedSettings(path, scratch);
                    if (currentContent.Span.SequenceEqual(content))
                    {
                        _logger.Debug("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SaveSkipped} | reason=content-unchanged target={GetSettingsFileLogTarget(path)}");
                        return;
                    }
                    EnsureFileSchemaIsWritable(path, currentContent);
                }
                finally { ArrayPool<byte>.Shared.Return(scratch, clearArray: true); }
            }
            else if (createBackup)
            {
                EnsureRecoverySchemaIsWritable(path);
            }

            byte[]? savedHash = createBackup ? SHA256.HashData(content) : null;
            string fileName = Path.GetFileName(path);
            string tempPath = Path.Combine(directory ?? string.Empty, $"{fileName}.{Guid.NewGuid():N}.tmp");
            string backupPath = GetBackupPath(path);
            string? backupDirectory = Path.GetDirectoryName(backupPath);
            if (createBackup && !string.IsNullOrWhiteSpace(backupDirectory))
            {
                Directory.CreateDirectory(backupDirectory);
            }

            try
            {
                using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(content);
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    if (createBackup)
                    {
                        string pendingBackupPath = backupPath + ".pending";
                        File.Replace(tempPath, path, pendingBackupPath, true);
                        try
                        {
                            RotateBackups(path, AppConstants.Files.SettingsBackupRetentionCount);
                            File.Move(pendingBackupPath, backupPath, overwrite: true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            _logger.Warning("SettingsService", "settings-backup-rotation-failed | recoverySnapshot=pending settingsCommitted=true", nameof(WriteFileAtomic), ex);
                        }
                    }
                    else
                    {
                        // The destination may have changed since the inventory comparison.
                        if (deviceReference && DeviceReferenceFileWriter.ReadMode(path) == null)
                            throw new IOException("Refusing to replace an unrelated device reference file.");
                        File.Replace(tempPath, path, null, true);
                    }
                }
                else
                {
                    File.Move(tempPath, path);
                }

                if (savedHash != null) _writableSettingsHash = savedHash;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch (Exception cleanupEx)
                    {
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.Trace("SettingsService", () => $"Failed to delete temp settings file '{Path.GetFileName(tempPath)}': {cleanupEx.GetType().Name}");
                        }
                    }
                }
            }
        }

        // A writer with a fresh model must not hide the only readable profile or
        // replace its pending backup. Follow the same ownership and precedence as load.
        private void EnsureRecoverySchemaIsWritable(string path)
        {
            LocalizedText? warning = _lastLoadUserWarning;
            try
            {
                Settings? recovered = TryLoadSettingsFromFallbackFile(path, activate: false) ?? TryLoadSettingsFromAnyBackup(path);
                if (recovered != null) SettingsSchema.EnsureWritableVersion(recovered.SchemaVersion);
            }
            finally { _lastLoadUserWarning = warning; }
        }

        private void EnsureFileSchemaIsWritable(string path, ReadOnlyMemory<byte> json)
        {
            // Always re-read under the lock. Skip binding only for the exact document
            // already validated or saved, without retaining the private JSON text.
            if (_writableSettingsHash != null)
            {
                Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
                SHA256.HashData(json.Span, hash);
                if (hash.SequenceEqual(_writableSettingsHash)) return;
            }

            string? newerSchema;
            try
            {
                using var document = JsonDocument.Parse(json);
                newerSchema = GetNewerSchemaVersion(document.RootElement);
                if (newerSchema == null && ReadCurrentSettings(document.RootElement) != null) return;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                newerSchema = null;
            }

            if (newerSchema != null) SettingsSchema.EnsureWritableVersion(newerSchema);
            else EnsureRecoverySchemaIsWritable(path);
        }

        private static string? GetNewerSchemaVersion(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) return null;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.Name.Equals(nameof(Settings.SchemaVersion), StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    SettingsSchema.IsNewerVersion(property.Value.GetString()))
                    return property.Value.GetString();
            }
            return null;
        }

        internal static IEnumerable<string> EnumerateBackupCandidates(string path)
        {
            yield return GetBackupPath(path) + ".pending";
            yield return GetBackupPath(path);

            for (int index = 1; index < AppConstants.Files.SettingsBackupRetentionCount; index++)
            {
                yield return GetBackupPath(path, index);
            }
        }

        private static void RotateBackups(string path, int retentionCount)
        {
            if (retentionCount <= 1)
            {
                return;
            }

            for (int index = retentionCount - 2; index >= 1; index--)
            {
                MoveIfExists(GetBackupPath(path, index), GetBackupPath(path, index + 1));
            }

            MoveIfExists(GetBackupPath(path), GetBackupPath(path, 1));
        }

        private static string GetBackupPath(string path, int? index = null)
        {
            string? directory = Path.GetDirectoryName(path);
            string fileName = Path.GetFileName(path);
            string backupDirectory = Path.Combine(directory ?? string.Empty, AppConstants.Files.BackupFolderName);

            return index is null
                ? Path.Combine(backupDirectory, fileName + ".bak")
                : Path.Combine(backupDirectory, fileName + $".bak.{index.Value}");
        }

        private static void MoveIfExists(string source, string destination)
        {
            if (!File.Exists(source))
            {
                return;
            }

            File.Move(source, destination, overwrite: true);
        }

        private void RemoveEmptySettingsBackupDirectory(string baseSettingsPath)
        {
            string? directory = Path.GetDirectoryName(baseSettingsPath);
            string backupDirectory = Path.Combine(directory ?? string.Empty, AppConstants.Files.BackupFolderName);
            try
            {
                if (Directory.Exists(backupDirectory)
                    && !Directory.EnumerateFileSystemEntries(backupDirectory).Any())
                    Directory.Delete(backupDirectory, recursive: false);
            }
            catch (Exception ex)
            {
                _logger.Warning("SettingsService", "Failed to remove empty settings backup directory", nameof(DeleteSettingsFiles), ex);
            }
        }

        private static void EnsureSaveSizeAllowed(int byteCount)
        {
            const int limit = AppConstants.Limits.MaxSettingsImportFileBytes;
            if (byteCount <= limit) return;

            const int limitMiB = limit / (1024 * 1024);
            throw SettingsFailure.WithPresentation(
                new InvalidDataException($"Saving would exceed the {limitMiB} MiB settings limit. Remove some routines or settings entries and try again."),
                "Message_SettingsSaveSizeLimit", limitMiB);
        }

        private static CanonicalRewriteAnalysis AnalyzeCanonicalRewrite(ReadOnlyMemory<byte> originalJson, JsonElement originalToken, Settings settings)
        {
            try
            {
                byte[] canonicalJson = JsonSerializer.SerializeToUtf8Bytes(settings, SettingsJson.Options);

                if (originalJson.Span.SequenceEqual(canonicalJson))
                {
                    return CanonicalRewriteAnalysis.None;
                }

                using JsonDocument canonicalDocument = JsonDocument.Parse(canonicalJson);
                JsonElement canonicalToken = canonicalDocument.RootElement;

                bool requiresRewrite = !JsonElement.DeepEquals(originalToken, canonicalToken);
                if (!requiresRewrite)
                {
                    return CanonicalRewriteAnalysis.None;
                }

                if (originalToken.ValueKind != JsonValueKind.Object || canonicalToken.ValueKind != JsonValueKind.Object)
                {
                    return new CanonicalRewriteAnalysis(
                        RequiresRewrite: true,
                        UnknownKeyCount: 0,
                        MissingKeyCount: 0,
                        HasValueOnlyChanges: true);
                }

                var originalKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in originalToken.EnumerateObject())
                {
                    originalKeys.Add(property.Name);
                }

                var canonicalKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in canonicalToken.EnumerateObject())
                {
                    canonicalKeys.Add(property.Name);
                }

                int unknownKeyCount = 0;
                foreach (var key in originalKeys)
                {
                    if (!canonicalKeys.Contains(key))
                    {
                        unknownKeyCount++;
                    }
                }

                int missingKeyCount = 0;
                foreach (var key in canonicalKeys)
                {
                    if (!originalKeys.Contains(key))
                    {
                        missingKeyCount++;
                    }
                }

                return new CanonicalRewriteAnalysis(
                    RequiresRewrite: true,
                    UnknownKeyCount: unknownKeyCount,
                    MissingKeyCount: missingKeyCount,
                    HasValueOnlyChanges: unknownKeyCount == 0 && missingKeyCount == 0);
            }
            catch
            {
                return CanonicalRewriteAnalysis.None;
            }
        }

        private T ExecuteWithSettingsLock<T>(Func<T> operation)
        {
            bool lockAcquired = false;
            using var mutex = new Mutex(initiallyOwned: false, _profileIdentity.MutexName);

            try
            {
                try
                {
                    lockAcquired = mutex.WaitOne(AppConstants.Timing.SettingsIoCrossProcessLockTimeoutMs);
                }
                catch (AbandonedMutexException)
                {
                    lockAcquired = true;
                    _logger.Warning("SettingsService", () => $"{AppConstants.Audio.LogEvents.Settings.SettingsLockAbandoned} | recovered=true");
                }

                if (!lockAcquired)
                {
                    _logger.Warning(
                        "SettingsService",
                        () => $"{AppConstants.Audio.LogEvents.Settings.SettingsLockTimeout} | timeoutMs={AppConstants.Timing.SettingsIoCrossProcessLockTimeoutMs}");
                    throw SettingsFailure.WithPresentation(new IOException("Timed out waiting for settings file lock."),
                        "Validation_SettingsLockTimeout");
                }

                return operation();
            }
            finally
            {
                if (lockAcquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        private static (string MutexName, string MarkerPath) BuildProfileIdentity(string primarySettingsPath, string fallbackSettingsPath)
        {
            string input = $"{primarySettingsPath.Trim().ToUpperInvariant()}|{fallbackSettingsPath.Trim().ToUpperInvariant()}";
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(Encoding.UTF8.GetBytes(input), hash);
            string suffix = Convert.ToHexString(hash[..8]);
            return ($"Local\\AudioPilot.Settings.{suffix}", $"{fallbackSettingsPath}.{suffix}.location");
        }

        private readonly record struct CanonicalRewriteAnalysis(
            bool RequiresRewrite,
            int UnknownKeyCount,
            int MissingKeyCount,
            bool HasValueOnlyChanges)
        {
            internal static CanonicalRewriteAnalysis None => new(
                RequiresRewrite: false,
                UnknownKeyCount: 0,
                MissingKeyCount: 0,
                HasValueOnlyChanges: false);
        }

    }
}
