using System.Security;
using Microsoft.Win32;

namespace AudioPilot.Services.Browser;

internal enum BrowserConnection { Hidden, Off, Enabled, Partial, Conflict, Mixed, Damaged, Unavailable }

// The browser registrations are the consent record. They never travel with
// portable settings, profile resets or imported configuration.
internal sealed class BrowserRegistration(RegistryKey root, string directory)
{
    private const string Application = BrowserTransport.Application;
    private readonly string _app = Path.Combine(directory, "AudioPilot.exe");
    private string Manifest(string vendor) => Path.Combine(directory, BrowserTransport.ManifestName(vendor));

    // Status queries must not reconcile registrations or restart a listener.
    internal static BrowserConnection Inspect() => Update(null);

    internal static BrowserConnection Current(bool? enable = null)
    {
        var state = Update(enable);
        if (enable == false)
        {
            if (state != BrowserConnection.Hidden || BrowserHub.Listening) BrowserHub.Stop(keepNativePin: true);
        }
        else if (state == BrowserConnection.Enabled || BrowserHub.Listening)
        {
            // Refresh also reconciles registrations removed or replaced outside the app.
            BrowserHub.Start();
            if (state == BrowserConnection.Enabled && !BrowserHub.Listening) return BrowserConnection.Damaged;
        }
        return state;
    }

    private static BrowserConnection Update(bool? enable)
    {
        if (!AppDataPaths.TryGetInstalledDataRoot(out _)) return BrowserConnection.Hidden;
        try
        {
            string folder = AppContext.BaseDirectory;
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var installer = root.OpenSubKey(BrowserTransport.Installer);
            var registration = new BrowserRegistration(root, folder);
            string host = Path.Combine(folder, BrowserTransport.HostName);
            if (!Same(Environment.ProcessPath, registration._app) || !BrowserTransport.IsLocal(host) ||
                installer == null || !Same(BrowserTransport.Literal(installer, "BrowserHost"), host)) return BrowserConnection.Hidden;

            if (enable == false) registration.Disable();
            var state = registration.Read();
            if (state is BrowserConnection.Off or BrowserConnection.Partial or BrowserConnection.Enabled &&
                (!BrowserTransport.CompleteHost(host) ||
                 !BrowserTransport.Vendors.All(vendor => File.Exists(registration.Manifest(vendor)))))
                state = state == BrowserConnection.Off ? BrowserConnection.Unavailable : BrowserConnection.Damaged;
            if (enable == true && state is BrowserConnection.Off or BrowserConnection.Partial)
                state = registration.Enable();
            return state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return BrowserConnection.Unavailable;
        }
    }

    private static bool Same(object? value, string path) => string.Equals(value as string, path, StringComparison.OrdinalIgnoreCase);

    private bool Owned(RegistryKey key, string vendor) =>
        Same(BrowserTransport.Literal(key, Application), _app) && Same(BrowserTransport.Literal(key, ""), Manifest(vendor));

    // A crash between the two writes can leave only our application marker.
    // Never infer ownership from a default manifest value alone.
    private bool Orphaned(RegistryKey key) =>
        Same(BrowserTransport.Literal(key, Application), _app) && !key.GetValueNames().Contains("");

    internal BrowserConnection Read()
    {
        int count = 0;
        bool conflict = false, incomplete = false, inaccessible = false;
        foreach (string vendor in BrowserTransport.Vendors)
        {
            try
            {
                using var key = root.OpenSubKey(BrowserTransport.Registration(vendor));
                if (key == null) continue;
                if (Owned(key, vendor)) count++;
                else if (Orphaned(key)) incomplete = true;
                else if (key.ValueCount != 0 || key.SubKeyCount != 0) conflict = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                inaccessible = true;
            }
        }
        if (inaccessible) return count == 0 && !incomplete ? BrowserConnection.Unavailable : BrowserConnection.Damaged;
        if (conflict) return count == 0 && !incomplete ? BrowserConnection.Conflict : BrowserConnection.Mixed;
        if (incomplete) return BrowserConnection.Partial;
        if (count == 0) return BrowserConnection.Off;
        return count == BrowserTransport.Vendors.Count ? BrowserConnection.Enabled : BrowserConnection.Partial;
    }

    internal BrowserConnection Enable()
    {
        var state = Read();
        if (state is not (BrowserConnection.Off or BrowserConnection.Partial)) return state;
        List<string> added = [];
        try
        {
            foreach (string vendor in BrowserTransport.Vendors)
            {
                using var key = root.CreateSubKey(BrowserTransport.Registration(vendor));
                if (Owned(key, vendor)) continue;
                if (!Orphaned(key) && (key.ValueCount != 0 || key.SubKeyCount != 0)) throw new IOException();
                key.SetValue(Application, _app);
                try { key.SetValue("", Manifest(vendor)); }
                catch
                {
                    key.DeleteValue(Application, false);
                    throw;
                }
                added.Add(vendor);
            }
            return Read();
        }
        catch
        {
            RemoveAll(added);
            throw;
        }
    }

    internal void Disable() => RemoveAll(BrowserTransport.Vendors);

    private void RemoveAll(IEnumerable<string> vendors)
    {
        Exception? failure = null;
        foreach (string vendor in vendors)
        {
            try { Remove(vendor); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                failure ??= ex;
            }
        }
        if (failure != null) throw new IOException("Browser registration cleanup incomplete.", failure);
    }

    private void Remove(string vendor)
    {
        string path = BrowserTransport.Registration(vendor);
        using var existing = root.OpenSubKey(path);
        if (existing == null || (!Owned(existing, vendor) && !Orphaned(existing))) return;
        using (var key = root.OpenSubKey(path, writable: true))
        {
            if (key == null) return;
            if (Owned(key, vendor)) key.DeleteValue("", false);
            else if (!Orphaned(key)) return;
            key.DeleteValue(Application, false);
            if (key.ValueCount != 0 || key.SubKeyCount != 0) return;
        }
        root.DeleteSubKey(path, false);
    }
}
