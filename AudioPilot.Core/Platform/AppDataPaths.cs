using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AudioPilot.Constants;
using AudioPilot.UpdateProtocol;
using Microsoft.Win32;

namespace AudioPilot.Platform
{
    internal enum DeploymentKind { WindowsInstaller, Portable, Packaged, Diagnostic }

    public static partial class AppDataPaths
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
        internal static (string Family, string LocalRoot)? PackageOverride { get; set; }

        // Package identity is stable for the process. A versioned WindowsApps path and stale MSI
        // registration cannot establish whether Windows owns this installation.
        private static readonly string? CurrentPackageFamily = DetectPackageFamily();
        private static readonly Lazy<string> PackageLocalRoot = new(static () =>
            Windows.Storage.ApplicationData.Current.LocalFolder.Path);

        [LibraryImport("kernel32.dll")]
        private static unsafe partial int GetCurrentPackageFamilyName(ref uint length, char* familyName);

        private static unsafe string? DetectPackageFamily()
        {
            const int AppModelErrorNoPackage = 15700;
            Span<char> family = stackalloc char[128];
            uint length = (uint)family.Length;
            int status;
            fixed (char* pointer = family)
                status = GetCurrentPackageFamilyName(ref length, pointer);
            if (status == AppModelErrorNoPackage) return null;
            // Fail closed. Never fall through to portable writes or the external updater on error.
            if (status != 0 || length <= 1 || length > family.Length)
                throw new InvalidOperationException($"Windows package identity unavailable ({status}).");
            return new string(family[..((int)length - 1)]);
        }

        internal static string? PackageFamily => PackageOverride?.Family ?? CurrentPackageFamily;
        internal static bool IsPackagedDeployment() => PackageFamily != null;

        internal static DeploymentKind GetDeploymentKind()
        {
            if (IsPackagedDeployment()) return DeploymentKind.Packaged;
            if (DiagnosticSession.IsActive) return DeploymentKind.Diagnostic;
            return TryGetInstalledDataRoot(out _) ? DeploymentKind.WindowsInstaller : DeploymentKind.Portable;
        }

        public static string GetUserDataRoot()
        {
            if (DiagnosticSession.DataRoot is { } isolatedRoot) return isolatedRoot;
            if (IsPackagedDeployment()) return PackageOverride?.LocalRoot ?? PackageLocalRoot.Value;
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
            if (IsPackagedDeployment()) return GetUserDataRoot();
            if (GetManagedPortableDataRoot() is { } managedRoot) return managedRoot;
            if (TryGetInstalledDataRoot(out string? installedDataRoot))
            {
                return installedDataRoot;
            }

            return GetBaseDirectory();
        }

        internal readonly record struct StorageProfile(string Primary, string Fallback, bool Installed, bool Portable);

        // The CLI, GUI and backup/reset code must agree about who owns both locations.
        // Scope portable storage to data/ (not the replaceable version inside app/versions).
        internal static StorageProfile ResolveProfile()
        {
            if (DiagnosticSession.DataRoot is { } isolated) return new(isolated, isolated, false, false);
            if (IsPackagedDeployment())
            {
                string local = GetUserDataRoot();
                return new(local, local, false, false);
            }
            if (TryGetInstalledDataRoot(out string installed)) return new(installed, GetUserDataRoot(), true, false);
            string primary = GetManagedPortableDataRoot() ?? GetBaseDirectory();
            return new(primary, PortableFallback(primary), false, true);
        }

        private static string PortableFallback(string primary)
        {
            string path = NormalizeDirectoryPath(primary).ToUpperInvariant();
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)).AsSpan(0, 16));
            // Keep this outside both MSI-owned trees, including when uninstall removes local state.
            string parent = UserDataRootProviderOverride == null
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(GetUserDataRoot())))!;
            if (string.IsNullOrWhiteSpace(parent)) throw new IOException("Local profile directory unavailable.");
            string container = Path.Combine(parent, AppConstants.Identity.AppName + ".Portable");
            string directory = Path.Combine(container, key);
            if (UpdatePathSecurity.IsReparsePoint(container) || UpdatePathSecurity.IsReparsePoint(directory))
                throw new InvalidDataException("Redirected portable fallback directory.");
            return directory;
        }

        public static string GetFallbackDataRoot() => ResolveProfile().Fallback;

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
            if (DiagnosticSession.IsActive || IsPackagedDeployment()) return false;
            try
            {
                return GetManagedPortableDataRoot() != null;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsPortableDeployment() => GetDeploymentKind() == DeploymentKind.Portable;

        internal static string GetLocalStateRoot(string? localAppDataRoot = null)
        {
            if (IsPackagedDeployment()) return GetUserDataRoot();
            return DiagnosticSession.DataRoot ?? (TryGetInstalledDataRoot(out _)
                ? Path.Combine(localAppDataRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppConstants.Identity.AppName)
                : GetWritableDataRoot());
        }

        internal static string GetWindowPlacementPath(string? localAppDataRoot = null)
            => Path.Combine(GetLocalStateRoot(localAppDataRoot), AppConstants.Files.WindowPlacementFileName);

        internal static bool TryGetInstalledDataRoot(out string dataRoot)
        {
            dataRoot = string.Empty;
            if (IsPackagedDeployment()) return false;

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

                // An old InstallFolder can point into a reused directory. The managed layout still
                // owns its notification history, window placement and device references.
                if (DiagnosticSession.IsActive || GetManagedPortableDataRoot() != null) return false;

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
