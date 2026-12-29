using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Services.Configuration;

internal enum ReferenceKind { Output, Input, Application }

internal sealed record ReferenceUse(string LabelKey, string? Routine = null, int? Position = null)
{
    internal string Describe(LocalizationService language, bool redact = false)
    {
        string usage = language[LabelKey] + (Position.HasValue ? $" #{Position}" : "");
        return Routine == null || redact ? usage : $"{Routine} · {usage}";
    }
}

internal enum ReferenceIdentity { Id, StableId, Name }

internal sealed record MissingReference(ReferenceKind Kind, string Name, string Target, string Status, ReferenceIdentity Identity)
{
    internal List<ReferenceUse> Uses { get; } = [];
}

/// <summary>
/// Enumerates saved references only. A missing endpoint can simply be unplugged. Never replace
/// a reference by name or alter Windows routing preferences, the reference file or live sessions.
/// </summary>
internal sealed class ReferenceRepair(IReadOnlyList<CycleDevice> outputs, IReadOnlyList<CycleDevice> inputs,
    Func<string, bool?>? applicationProbe = null)
{
    private HashSet<string>? _packages;
    private readonly Dictionary<string, bool?> _apps = [with(StringComparer.OrdinalIgnoreCase)];
    internal bool Complete { get; private set; } =
        outputs is not AudioDeviceInventory { IsComplete: false } && inputs is not AudioDeviceInventory { IsComplete: false };

    internal IReadOnlyList<CycleDevice> Devices(ReferenceKind kind) => kind == ReferenceKind.Output ? outputs : inputs;

    internal static bool? ProbeExecutable(string path)
    {
        // A local drive can contain a junction or symbolic link to another host.
        // Stop at the first redirect. An access failure is not evidence of removal.
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return null;
        try
        {
            for (int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
                if ((File.GetAttributes(path[..i]) & FileAttributes.ReparsePoint) != 0) return null;
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0 ? null : (attributes & FileAttributes.Directory) == 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }

    private static (ReferenceIdentity Identity, string Target) Identify(RoutineDeviceReference reference) =>
        !string.IsNullOrWhiteSpace(reference.Id) ? (ReferenceIdentity.Id, reference.Id) :
        !string.IsNullOrEmpty(reference.StableId) ? (ReferenceIdentity.StableId, reference.StableId) :
        (ReferenceIdentity.Name, reference.Name);

    private bool? IsAvailable(string target)
    {
        if (_apps.TryGetValue(target, out bool? value)) return value;
        try
        {
            if (applicationProbe != null) value = applicationProbe(target);
            else if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(target, out string path, out bool executable)) value = false;
            else if (executable) value = ProbeExecutable(path);
            else
            {
                if (_packages == null)
                {
                    // If discovery fails, keep the empty snapshot for the rest of this scan.
                    _packages = [with(StringComparer.OrdinalIgnoreCase)];
                    foreach (var app in AudioDeviceHelper.GetInstalledPackagedApps())
                        _packages.Add(app.AppUserModelId);
                }
                value = _packages.Count == 0 ? null : _packages.Contains(path);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            value = null;
        }
        if (!value.HasValue) Complete = false;
        _apps[target] = value;
        return value;
    }

    internal IReadOnlyList<MissingReference> Scan(Settings settings)
    {
        var groups = new Dictionary<(ReferenceKind, ReferenceIdentity, string), MissingReference>();
        Visit(settings, (kind, reference, use, _) =>
        {
            var (identity, target) = Identify(reference);
            string? status;
            if (kind == ReferenceKind.Application)
            {
                status = IsAvailable(target) switch { true => null, false => "unavailable", _ => "unknown" };
            }
            else
            {
                var devices = Devices(kind);
                var (found, ambiguous) = reference.Resolve(devices);
                status = found != null ? null : devices is AudioDeviceInventory { IsComplete: false }
                    ? "unknown" : ambiguous ? "ambiguous" : "unavailable";
            }
            if (status == null) return;
            var key = (kind, identity, identity == ReferenceIdentity.Id ? target.ToUpperInvariant() : target);
            if (!groups.TryGetValue(key, out MissingReference? group))
            {
                string name = kind == ReferenceKind.Application ? RoutineTriggerPathHelper.GetTriggerDisplayName(target)
                    : string.IsNullOrWhiteSpace(reference.Name) ? target : reference.Name;
                groups.Add(key, group = new(kind, name, target, status, identity));
            }
            group.Uses.Add(use);
        });
        return [.. groups.Values];
    }

    internal Settings? Prepare(Settings settings, MissingReference selection, string target)
    {
        RoutineDeviceReference replacement;
        if (selection.Kind == ReferenceKind.Application)
        {
            if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(target, out string normalized, out _)
                || IsAvailable(normalized) != true) return null;
            replacement = new() { Id = normalized };
        }
        else
        {
            var devices = Devices(selection.Kind);
            if (devices is AudioDeviceInventory { IsComplete: false }) return null;
            var chosen = devices.FirstOrDefault(d => d.Id.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (chosen == null) return null;
            replacement = new() { Id = chosen.Id, Name = chosen.Name, StableId = chosen.StableId, Playback = selection.Kind == ReferenceKind.Output };
        }

        var candidate = settings.Clone();
        int changes = 0;
        Visit(candidate, (kind, reference, _, replace) =>
        {
            if (kind != selection.Kind) return;
            var (identity, value) = Identify(reference);
            if (identity != selection.Identity || !string.Equals(value, selection.Target,
                identity == ReferenceIdentity.Id ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
            if (kind != ReferenceKind.Application && reference.Resolve(Devices(kind)).Device != null) return;
            replace(replacement);
            changes++;
        });
        if (changes == 0 || changes != selection.Uses.Count) return null;
        if (selection.Kind != ReferenceKind.Application)
        {
            var order = replacement.Playback ? candidate.DeviceSwitching.Output.CycleDevices : candidate.DeviceSwitching.Input.CycleDevices;
            if (order.Count(device => string.Equals(new RoutineDeviceReference { Id = device.Id, StableId = device.StableId }
                .Resolve(Devices(selection.Kind)).Device?.Id, replacement.Id, StringComparison.OrdinalIgnoreCase)) > 1) return null;
        }
        if (!SettingsCommitValidator.TryValidateConfigMutation(settings, candidate, out _)) return null;
        var prior = AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings(settings.Routines.Items);
        return AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings(candidate.Routines.Items)
            .Except(prior, StringComparer.Ordinal).Any() ? null : candidate;
    }

    // A single traversal drives both the impact preview and the update on an isolated clone.
    private static void Visit(Settings settings, Action<ReferenceKind, RoutineDeviceReference, ReferenceUse, Action<RoutineDeviceReference>> visit)
    {
        void Device(RoutineDeviceReference? device, ReferenceUse use, Action<RoutineDeviceReference> apply)
        {
            if (device == null || (!device.IsValid && string.IsNullOrWhiteSpace(device.Name))) return;
            visit(device.Playback ? ReferenceKind.Output : ReferenceKind.Input, device, use, apply);
        }

        void Application(string path, ReferenceUse use, Action<string> apply)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            visit(ReferenceKind.Application, new() { Id = RoutineTriggerPathHelper.NormalizeTriggerTarget(path) }, use, value => apply(value.Id));
        }

        void Cycle(List<CycleDevice> devices, bool output)
        {
            for (int i = 0; i < devices.Count; i++)
            {
                CycleDevice item = devices[i];
                Device(new() { Playback = output, Id = item.Id, Name = item.Name, StableId = item.StableId },
                    new(output ? "Ui_OutputSwitchOrder" : "Ui_InputSwitchOrder", Position: i + 1), target =>
                    {
                        item.Id = target.Id;
                        item.Name = target.Name;
                        item.StableId = target.StableId;
                    });
            }
        }

        Cycle(settings.DeviceSwitching.Output.CycleDevices, true);
        Cycle(settings.DeviceSwitching.Input.CycleDevices, false);
        var listen = settings.Hotkeys.Listen;
        Device(new() { Id = listen.MonitorOutputDeviceId, StableId = listen.MonitorOutputDeviceStableId, Name = listen.MonitorOutputDeviceName },
            new("Ui_ListenMonitorOutputText"), target =>
            {
                listen.MonitorOutputDeviceId = target.Id;
                listen.MonitorOutputDeviceName = target.Name;
                listen.MonitorOutputDeviceStableId = target.StableId;
            });
        foreach (AudioRoutine routine in settings.Routines.Items)
        {
            string name = routine.Name;
            Device(new() { Id = routine.OutputDeviceId, Name = routine.OutputDeviceName, StableId = routine.OutputDeviceStableId },
                new("Ui_OutputTarget", name), target =>
                {
                    routine.OutputDeviceId = target.Id;
                    routine.OutputDeviceName = target.Name;
                    routine.OutputDeviceStableId = target.StableId;
                });
            Device(new() { Playback = false, Id = routine.InputDeviceId, Name = routine.InputDeviceName, StableId = routine.InputDeviceStableId },
                new("Ui_InputTarget", name), target =>
                {
                    routine.InputDeviceId = target.Id;
                    routine.InputDeviceName = target.Name;
                    routine.InputDeviceStableId = target.StableId;
                });
            Device(routine.CommunicationsOutput, new("RoutinePreview_CommsOutput", name), target => routine.CommunicationsOutput = target);
            Device(routine.CommunicationsInput, new("RoutinePreview_CommsInput", name), target => routine.CommunicationsInput = target);
            Device(routine.Conditions.Device, new("Ui_ConditionsAll", name), target => routine.Conditions = routine.Conditions with { Device = target });
            Device(routine.Conditions.SecondDevice, new("Ui_ConditionsAll", name), target => routine.Conditions = routine.Conditions with { SecondDevice = target });
            if (routine.Conditions.Activity is { Device: { } required } activity)
                Device(required, new("Ui_ConditionsAll", name), target => routine.Conditions = routine.Conditions with { Activity = activity with { Device = target } });
            Application(routine.Conditions.ApplicationPath, new("Ui_ConditionsAll", name), path => routine.Conditions = routine.Conditions with { ApplicationPath = path });
            Application(routine.TargetAppPath, new("Ui_Actions", name), path => routine.TargetAppPath = path);
            for (int i = 0; i < routine.Triggers.Count; i++)
            {
                var trigger = routine.Triggers[i];
                if (trigger.Kind == RoutineTriggerKind.Application)
                    Application(trigger.AppPath, new("Ui_Triggers", name, i + 1), path => routine.Triggers[i] = trigger with { AppPath = path });
                if (trigger.Speech is { MicrophoneId.Length: > 0 } speech)
                    Device(new() { Playback = false, Id = speech.MicrophoneId }, new("Ui_Triggers", name, i + 1),
                        target => routine.Triggers[i] = trigger with { Speech = speech with { MicrophoneId = target.Id } });
                if (trigger.Activity is { Device: { } observed } source)
                    Device(observed, new("Ui_Triggers", name, i + 1), target => routine.Triggers[i] = trigger with { Activity = source with { Device = target } });
                if (trigger.Kind == RoutineTriggerKind.DeviceAvailability)
                    Device(trigger.Device, new("Ui_Triggers", name, i + 1), target => routine.Triggers[i] = trigger with { Device = target });
            }
            if (routine.AppAudioRules != null)
            {
                for (int i = 0; i < routine.AppAudioRules.Count; i++)
                {
                    var rule = routine.AppAudioRules[i];
                    Device(rule.Output, new("Ui_Actions", name, i + 1), target => rule.Output = target);
                    Device(rule.Input, new("Ui_Actions", name, i + 1), target => rule.Input = target);
                    Application(rule.AppPath, new("Ui_Actions", name, i + 1), path => rule.AppPath = path);
                }
            }
        }
    }
}
