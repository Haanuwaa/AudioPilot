using System.Collections.Concurrent;
using AudioPilot.Constants;
using Microsoft.Win32;

namespace AudioPilot.Platform
{
    public static class AppDataPaths
    {
        private const string InstallerRegistryKey = @"Software\Haanuwaa\AudioPilot";
        private const string InstallFolderRegistryValue = "InstallFolder";
        private const string DataFolderRegistryValue = "DataFolder";

        private static readonly Lock CacheSync = new();
        private static bool _installerRegistrationCached;
        private static (string? InstallFolder, string? DataFolder) _cachedInstallerRegistration;
        private static bool _portableDataRootCached;
        private static string? _cachedPortableDataRoot;
        private static readonly ConcurrentDictionary<string, bool> WritableDirectoryCache = new(StringComparer.OrdinalIgnoreCase);

        internal static Func<string>? UserDataRootProviderOverride { get; set; }
        internal static Func<string>? BaseDirectoryProviderOverride { get; set; }
        internal static Func<(string? InstallFolder, string? DataFolder)>? InstallerRegistrationProviderOverride { get; set; }

        public static string GetUserDataRoot()
        {
            if (DiagnosticSession.DataRoot is { } isolatedRoot) return isolatedRoot;
            string? overrideRoot = UserDataRootProviderOverride?.Invoke();
            if (!string.IsNullOrWhiteSpace(overrideRoot))
            {
                return overrideRoot;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                AppConstants.Identity.AppName);
        }

        public static string GetPrimaryDataRoot()
        {
            if (DiagnosticSession.DataRoot is { } isolatedRoot) return isolatedRoot;
            if (GetManagedPortableDataRoot() is { } managedRoot) return managedRoot;
            if (TryGetInstalledDataRoot(out string? installedDataRoot))
            {
                return installedDataRoot;
            }

            return GetBaseDirectory();
        }

        public static string GetFallbackDataRoot()
        {
            return GetUserDataRoot();
        }

        public static string GetWritableDataRoot()
        {
            string primaryRoot = GetPrimaryDataRoot();
            if (CanWriteToDirectory(primaryRoot))
            {
                return primaryRoot;
            }

            return GetFallbackDataRoot();
        }

        internal static bool IsManagedPortableDeployment()
        {
            if (DiagnosticSession.IsActive) return false;
            try
            {
                return GetManagedPortableDataRoot() != null;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsPortableDeployment() =>
            !DiagnosticSession.IsActive && (IsManagedPortableDeployment() || !TryGetInstalledDataRoot(out _));

        internal static bool HasOtherRegisteredInstallation()
        {
            try
            {
                (string? installFolder, _) = GetInstallerRegistration();
                if (string.IsNullOrWhiteSpace(installFolder))
                {
                    return false;
                }

                string currentBaseDirectory = NormalizeDirectoryPath(GetBaseDirectory());
                string registeredInstallFolder = NormalizeDirectoryPath(installFolder);
                return !string.Equals(currentBaseDirectory, registeredInstallFolder, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static string GetLocalStateRoot(string? localAppDataRoot = null)
        {
            return DiagnosticSession.DataRoot ?? (TryGetInstalledDataRoot(out _)
                ? Path.Combine(localAppDataRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppConstants.Identity.AppName)
                : GetWritableDataRoot());
        }

        internal static string GetWindowPlacementPath(string? localAppDataRoot = null)
            => Path.Combine(GetLocalStateRoot(localAppDataRoot), AppConstants.Files.WindowPlacementFileName);

        internal static bool TryGetInstalledDataRoot(out string dataRoot)
        {
            dataRoot = string.Empty;

            try
            {
                (string? installFolder, string? registeredDataRoot) = GetInstallerRegistration();
                if (string.IsNullOrWhiteSpace(installFolder))
                {
                    return false;
                }

                string currentBaseDirectory = NormalizeDirectoryPath(GetBaseDirectory());
                string registeredInstallFolder = NormalizeDirectoryPath(installFolder);
                if (!string.Equals(currentBaseDirectory, registeredInstallFolder, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                dataRoot = string.IsNullOrWhiteSpace(registeredDataRoot)
                    ? GetUserDataRoot()
                    : registeredDataRoot;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeDirectoryPath(string path)
        {
            return Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string GetBaseDirectory()
        {
            return BaseDirectoryProviderOverride?.Invoke() ?? AppDomain.CurrentDomain.BaseDirectory;
        }

        private static string? GetManagedPortableDataRoot()
        {
            if (BaseDirectoryProviderOverride != null)
            {
                return AudioPilot.UpdateProtocol.PortableLayout.GetDataRoot(GetBaseDirectory(), null);
            }

            lock (CacheSync)
            {
                if (_portableDataRootCached)
                {
                    return _cachedPortableDataRoot;
                }
            }

            string? resolved = AudioPilot.UpdateProtocol.PortableLayout.GetDataRoot(AppDomain.CurrentDomain.BaseDirectory, null);
            lock (CacheSync)
            {
                _cachedPortableDataRoot = resolved;
                _portableDataRootCached = true;
            }

            return resolved;
        }

        private static (string? InstallFolder, string? DataFolder) GetInstallerRegistration()
        {
            if (InstallerRegistrationProviderOverride != null)
            {
                return InstallerRegistrationProviderOverride();
            }

            lock (CacheSync)
            {
                if (_installerRegistrationCached)
                {
                    return _cachedInstallerRegistration;
                }
            }

            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(InstallerRegistryKey);
            (string? InstallFolder, string? DataFolder) resolved = (
                key?.GetValue(InstallFolderRegistryValue) as string,
                key?.GetValue(DataFolderRegistryValue) as string);
            lock (CacheSync)
            {
                _cachedInstallerRegistration = resolved;
                _installerRegistrationCached = true;
            }

            return resolved;
        }

        private static bool CanWriteToDirectory(string directory)
        {
            bool useCache = BaseDirectoryProviderOverride == null
                && InstallerRegistrationProviderOverride == null
                && UserDataRootProviderOverride == null;
            string? cacheKey = null;
            if (useCache)
            {
                try
                {
                    cacheKey = NormalizeDirectoryPath(directory);
                    if (WritableDirectoryCache.TryGetValue(cacheKey, out bool cached))
                    {
                        return cached;
                    }
                }
                catch
                {
                    useCache = false;
                }
            }

            bool writable = ProbeDirectoryWritable(directory);
            if (useCache && cacheKey != null && writable)
            {
                WritableDirectoryCache[cacheKey] = true;
            }

            return writable;
        }

        private static bool ProbeDirectoryWritable(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probePath = Path.Combine(directory, $".audiopilot-write-test-{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probePath, string.Empty);
                File.Delete(probePath);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
