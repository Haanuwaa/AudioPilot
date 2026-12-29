using System.Reflection;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialInventoryWaitsForCompleteRetryBeforeReassigningAnEndpoint(bool output)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            AppViewModel model = harness.ViewModel;
            var empty = new AudioDeviceInventory([]);
            void Refresh(string id, bool complete)
            {
                var devices = new AudioDeviceInventory([new() { Id = id, Name = "Dock", StableId = "dock" }], complete);
                TestPrivateAccess.InvokeNonPublic(model, "ApplyAvailableDeviceInventory",
                    output ? devices : empty, output ? empty : devices);
            }

            Refresh("original", true);
            if (output)
            {
                model.SelectedAvailableOutputIndex = 1;
                model.SettingsListenMonitorOutputDeviceIdDraft = "original";
            }
            else model.SelectedAvailableInputIndex = 1;

            using var editor = new RoutineEditorViewModel(model.AvailableRoutineOutputDevices, model.AvailableRoutineInputDevices);
            if (output) editor.SelectedOutputIndex = editor.SelectedCommunicationsOutputIndex = 1;
            else editor.SelectedInputIndex = editor.SelectedCommunicationsInputIndex = 1;
            void AssertTarget(string id, bool available)
            {
                Assert.Equal(available ? 1 : -1, output ? model.SelectedAvailableOutputIndex : model.SelectedAvailableInputIndex);
                if (output) Assert.Equal(id, model.SettingsListenMonitorOutputDeviceIdDraft);
                Assert.Equal(id, output ? editor.OutputDevices[editor.SelectedOutputIndex].Id : editor.InputDevices[editor.SelectedInputIndex].Id);
                Assert.Equal(id, output ? editor.CommunicationsOutputDevices[editor.SelectedCommunicationsOutputIndex].Id
                    : editor.CommunicationsInputDevices[editor.SelectedCommunicationsInputIndex].Id);
            }

            Refresh("replacement", false);
            AssertTarget("original", false);
            Refresh("original", false);
            AssertTarget("original", true);
            Refresh("replacement", false);
            AssertTarget("original", false);
            Refresh("replacement", true);
            AssertTarget("replacement", true);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeviceInventoryPublishesCompleteChoicesAndSwitchLists(bool output)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            AppViewModel model = harness.ViewModel;
            var choices = output ? model.AvailableRoutineOutputDevices : model.AvailableRoutineInputDevices;
            var names = output ? model.AvailableOutputDeviceNames : model.AvailableInputDeviceNames;
            var cycle = output ? model.OutputCycleDevices : model.InputCycleDevices;
            var selected = output ? model.SelectedOutputCycleDevices : model.SelectedInputCycleDevices;
            var empty = new AudioDeviceInventory([]);
            void Apply(params CycleDevice[] devices)
            {
                var inventory = new AudioDeviceInventory(devices);
                TestPrivateAccess.InvokeNonPublic(model, "ApplyAvailableDeviceInventory",
                    output ? inventory : empty, output ? empty : inventory);
            }

            CycleDevice a = new() { Id = "a", Name = "Same", StableId = "shared" };
            CycleDevice b = new() { Id = "b", Name = "Same", StableId = "shared" };
            CycleDevice c = new() { Id = "c", Name = "Third" };
            CycleDevice d = new() { Id = "d", Name = "Fourth" };
            Apply(a, b, c, d);
            using var editor = new RoutineEditorViewModel(model.AvailableRoutineOutputDevices, model.AvailableRoutineInputDevices);
            if (output) editor.SelectedOutputIndex = 1;
            else editor.SelectedInputIndex = 1;
            int choiceChanges = 0, nameChanges = 0, cycleChanges = 0;
            choices.CollectionChanged += (_, _) => choiceChanges++;
            names.CollectionChanged += (_, _) => nameChanges++;
            cycle.CollectionChanged += (_, _) => cycleChanges++;
            Apply(b, a, c, d);
            Apply(b.Clone(), a.Clone(), c.Clone(), d.Clone());
            Assert.Equal(1, choiceChanges);
            Assert.Equal(0, nameChanges);
            Assert.Equal("a", output ? editor.OutputDevices[editor.SelectedOutputIndex].Id : editor.InputDevices[editor.SelectedInputIndex].Id);

            var renamed = c.Clone();
            renamed.Name = "New name";
            Apply(b, a, renamed, d);
            Assert.Equal(1, nameChanges);
            Assert.Equal(2, choiceChanges);
            if (output) model.SelectedAvailableOutputIndex = 0;
            else model.SelectedAvailableInputIndex = 0;
            (output ? model.AddOutputCycleDeviceCommand : model.AddInputCycleDeviceCommand).Execute(null);
            Assert.Equal(1, cycleChanges);
            Assert.Equal(["b", "a", "c", "d"], cycle.Select(device => device.Id));
            Assert.NotSame(renamed, cycle[2]);

            selected.Add(cycle[0]);
            selected.Add(cycle[2]);
            (output ? model.RemoveOutputCycleDeviceCommand : model.RemoveInputCycleDeviceCommand).Execute(null);
            Assert.Equal(2, cycleChanges);
            Assert.Equal(["a", "d"], cycle.Select(device => device.Id));
            Assert.Equal([1, 2], cycle.Select(device => device.DisplayOrder));
            var snapshot = TestPrivateAccess.GetField<CycleDevice[]>(model, output ? "_outputCycleSnapshot" : "_inputCycleSnapshot");
            Assert.Equal(["a", "d"], snapshot.Select(device => device.Id));
            Assert.NotSame(cycle[0], snapshot[0]);
        });
    }

    [Theory]
    [InlineData(true, "none")]
    [InlineData(false, "none")]
    [InlineData(true, "device")]
    [InlineData(false, "device")]
    [InlineData(true, "all")]
    [InlineData(false, "all")]
    [InlineData(true, "device-kept")]
    [InlineData(false, "device-kept")]
    [InlineData(true, "all-kept")]
    [InlineData(false, "all-kept")]
    [InlineData(true, "none", true)]
    [InlineData(false, "none", true)]
    [InlineData(true, "device", true)]
    [InlineData(false, "all", true)]
    public void ReconnectedDropdownDeviceRestoresSelectionUnlessUserChoseAnotherOption(bool output, string userChoice, bool endpointIdChanged = false)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            AppViewModel model = harness.ViewModel;
            List<CycleDevice> devices = TestPrivateAccess.GetField<List<CycleDevice>>(model, output ? "_outputDevices" : "_inputDevices");
            var names = output ? model.AvailableOutputDeviceNames : model.AvailableInputDeviceNames;
            devices.Clear();
            devices.Add(new() { Id = "returning", Name = "Same name", StableId = "opaque" });
            names.Add(AppViewModel.AllDevicesOptionLabel);
            names.Add("Same name");
            var combo = new ComboBox { ItemsSource = names };
            combo.SetBinding(ComboBox.SelectedIndexProperty, new Binding(output ? nameof(AppViewModel.SelectedAvailableOutputIndex) : nameof(AppViewModel.SelectedAvailableInputIndex))
            {
                Source = model,
                Mode = BindingMode.TwoWay,
            });
            combo.SelectedIndex = 1;
            MethodInfo load = typeof(AppViewModel).GetMethod(output ? "LoadAvailableOutputDevices" : "LoadAvailableInputDevices", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void Refresh(List<CycleDevice> snapshot)
            {
                int current = output ? model.SelectedAvailableOutputIndex : model.SelectedAvailableInputIndex;
                int selected = (int)load.Invoke(model, [devices, names, snapshot, current])!;
                if (output) model.SelectedAvailableOutputIndex = selected;
                else model.SelectedAvailableInputIndex = selected;
            }

            Refresh([new() { Id = "other", Name = "Same name" }]);
            Assert.Equal(-1, combo.SelectedIndex);
            Assert.False((output ? model.AddOutputCycleDeviceCommand : model.AddInputCycleDeviceCommand).CanExecute(null));
            if (output) model.SelectedAvailableInputIndex = 0;
            else model.SelectedAvailableOutputIndex = 0;
            Refresh([new() { Id = "other", Name = "Same name" }]);
            Assert.Equal(-1, combo.SelectedIndex);
            if (userChoice != "none")
            {
                combo.SelectedIndex = userChoice.StartsWith("all", StringComparison.Ordinal) ? 0 : 1;
                if (!userChoice.EndsWith("kept", StringComparison.Ordinal)) combo.SelectedIndex = -1;
            }
            Refresh([new() { Id = "other", Name = "Renamed other" }]);
            int selectionBeforeReturn = userChoice == "device-kept" ? 1 : userChoice == "all-kept" ? 0 : -1;
            Assert.Equal(selectionBeforeReturn, combo.SelectedIndex);
            Refresh([new() { Id = "other", Name = "Renamed other" }, new() { Id = endpointIdChanged ? "new-id" : "returning", Name = "Returned device", StableId = "opaque" }]);
            Assert.Equal(userChoice == "none" ? 2 : selectionBeforeReturn, combo.SelectedIndex);
            object? expectedName = userChoice == "none" ? "Returned device" : userChoice == "device-kept" ? "Renamed other" : userChoice == "all-kept" ? AppViewModel.AllDevicesOptionLabel : null;
            Assert.Equal(expectedName, combo.SelectedItem);
            Assert.Equal(combo.SelectedIndex >= 0, (output ? model.AddOutputCycleDeviceCommand : model.AddInputCycleDeviceCommand).CanExecute(null));
            BindingOperations.ClearAllBindings(combo);
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void RefreshDeviceDropdown_PreservesUnchangedSelectionAndDisablesAddWhenSelectedEndpointDisappears(bool output, bool disappeared)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            AppViewModel model = harness.ViewModel;
            List<CycleDevice> devices = TestPrivateAccess.GetField<List<CycleDevice>>(model, output ? "_outputDevices" : "_inputDevices");
            var names = output ? model.AvailableOutputDeviceNames : model.AvailableInputDeviceNames;
            devices.Clear();
            devices.AddRange([new() { Id = "a", Name = "Same name" }, new() { Id = "b", Name = "Same name" }]);
            names.Clear();
            names.Add(AppViewModel.AllDevicesOptionLabel);
            names.Add("Same name");
            names.Add("Same name");
            var combo = new ComboBox { ItemsSource = names };
            combo.SetBinding(ComboBox.SelectedIndexProperty, new Binding(output ? nameof(AppViewModel.SelectedAvailableOutputIndex) : nameof(AppViewModel.SelectedAvailableInputIndex))
            {
                Source = model,
                Mode = BindingMode.TwoWay,
            });
            if (output) model.SelectedAvailableOutputIndex = 1;
            else model.SelectedAvailableInputIndex = 1;
            int notifications = 0;
            names.CollectionChanged += (_, _) => notifications++;
            List<CycleDevice> snapshot = disappeared ? [devices[1].Clone()] : [.. devices.Select(device => device.Clone())];
            MethodInfo method = typeof(AppViewModel).GetMethod(output ? "LoadAvailableOutputDevices" : "LoadAvailableInputDevices", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int selected = (int)method.Invoke(model, [devices, names, snapshot, 1])!;
            if (output) model.SelectedAvailableOutputIndex = selected;
            else model.SelectedAvailableInputIndex = selected;

            Assert.Equal(disappeared ? -1 : 1, combo.SelectedIndex);
            var add = output ? model.AddOutputCycleDeviceCommand : model.AddInputCycleDeviceCommand;
            Assert.Equal(!disappeared, add.CanExecute(null));
            if (!disappeared)
            {
                Assert.Equal(0, notifications);
                Assert.Equal("Same name", combo.SelectedItem);
            }
            BindingOperations.ClearAllBindings(combo);
        });
    }

    [Fact]
    public void SwitchListSaveRetainsOriginalIdsAndCompletesWhenPostSaveEnumerationFails()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher,
                startupService: TestDoubles.InMemoryStartupTaskStore.CreateStartupService());
            var model = harness.ViewModel;
            var settings = new Settings();
            settings.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            model.OutputHotkeysEnabled = model.InputHotkeysEnabled = false;
            model.OutputCycleDevices.Add(new() { Id = "original-out", Name = "Speaker", StableId = "dock" });
            model.InputCycleDevices.Add(new() { Id = "original-in", Name = "Mic" });
            TestPrivateAccess.InvokeNonPublic(model, "ApplyAvailableDeviceInventory",
                new AudioDeviceInventory([new() { Id = "replacement-out", Name = "Speaker", StableId = "dock" }], isComplete: false),
                new AudioDeviceInventory([new() { Id = "replacement-in", Name = "Mic" }], isComplete: false));

            using var readerLock = new ReaderWriterLockSlim();
            var previous = TestPrivateAccess.GetField<AudioDeviceEndpointQueryHelper>(harness.Audio, "_endpointQueryHelper");
            int queries = 0;
            TestPrivateAccess.SetField(harness.Audio, "_endpointQueryHelper", new AudioDeviceEndpointQueryHelper(
                null!, readerLock, Logger.Instance,
                () => { Interlocked.Increment(ref queries); throw new System.Runtime.InteropServices.COMException(); },
                static () => [Role.Multimedia], static () => [Role.Console], static (_, _) => { }));
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
                Assert.True(queries >= 2);
                Assert.Empty(harness.Messages.ErrorMessages);
                foreach (var saved in new[] { model.CurrentSettings!, harness.SettingsService.LoadSettingsReadOnly() })
                {
                    Assert.Equal("original-out", Assert.Single(saved.DeviceSwitching.Output.CycleDevices).Id);
                    Assert.Equal("original-in", Assert.Single(saved.DeviceSwitching.Input.CycleDevices).Id);
                }
            }
            finally { TestPrivateAccess.SetField(harness.Audio, "_endpointQueryHelper", previous); }
        });
    }

    [Fact]
    public void ApplyExternallyReloadedSettings_ReusesKnownEndpointsWithoutEnumeratingOrResettingDropdowns()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            AppViewModel model = harness.ViewModel;
            model.SetKnownActiveDeviceInfosForTests([new() { Id = "output", Name = "Output" }], [new() { Id = "input", Name = "Input" }]);
            model.AvailableOutputDeviceNames.Add(AppViewModel.AllDevicesOptionLabel);
            model.AvailableOutputDeviceNames.Add("Output");
            model.AvailableInputDeviceNames.Add(AppViewModel.AllDevicesOptionLabel);
            model.AvailableInputDeviceNames.Add("Input");
            model.SelectedAvailableOutputIndex = 1;
            model.SelectedAvailableInputIndex = 1;
            int notifications = 0;
            model.AvailableOutputDeviceNames.CollectionChanged += (_, _) => notifications++;
            model.AvailableInputDeviceNames.CollectionChanged += (_, _) => notifications++;
            int endpointQueries = 0;
            using var readerLock = new ReaderWriterLockSlim();
            AudioDeviceEndpointQueryHelper previous = TestPrivateAccess.GetField<AudioDeviceEndpointQueryHelper>(harness.Audio, "_endpointQueryHelper");
            TestPrivateAccess.SetField(harness.Audio, "_endpointQueryHelper", new AudioDeviceEndpointQueryHelper(
                null!, readerLock, Logger.Instance,
                () => { endpointQueries++; return true; },
                static () => [Role.Multimedia], static () => [Role.Console], static (_, _) => { }));
            var settings = new Settings();
            settings.Hotkeys.App.ToggleAppVisibility = string.Empty;
            settings.DeviceSwitching.Output.CycleDevices = [new() { Id = "output", Name = "Output" }];
            settings.DeviceSwitching.Input.CycleDevices = [new() { Id = "input", Name = "Input" }];
            try
            {
                typeof(AppViewModel).GetMethod("ApplyExternallyReloadedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(model, [settings, "test-reload"]);
                Assert.Equal(0, endpointQueries);
                Assert.Equal(0, notifications);
                Assert.Equal(1, model.SelectedAvailableOutputIndex);
                Assert.Equal(1, model.SelectedAvailableInputIndex);
                Assert.Equal("output", Assert.Single(model.OutputCycleDevices).Id);
                Assert.Equal("input", Assert.Single(model.InputCycleDevices).Id);
            }
            finally
            {
                TestPrivateAccess.SetField(harness.Audio, "_endpointQueryHelper", previous);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefreshDeviceDropdown_RechecksAddAllWhenEndpointIdsChangeWithoutChangingNames(bool output)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            AppViewModel model = harness.ViewModel;
            List<CycleDevice> devices = TestPrivateAccess.GetField<List<CycleDevice>>(model, output ? "_outputDevices" : "_inputDevices");
            var names = output ? model.AvailableOutputDeviceNames : model.AvailableInputDeviceNames;
            devices.Clear();
            devices.Add(new() { Id = "old", Name = "Same name" });
            names.Add(AppViewModel.AllDevicesOptionLabel);
            names.Add("Same name");
            (output ? model.OutputCycleDevices : model.InputCycleDevices).Add(devices[0].Clone());
            if (output) model.SelectedAvailableOutputIndex = 0;
            else model.SelectedAvailableInputIndex = 0;
            var add = output ? model.AddOutputCycleDeviceCommand : model.AddInputCycleDeviceCommand;
            var button = new Button { Command = add };
            Assert.False(button.IsEnabled);
            MethodInfo method = typeof(AppViewModel).GetMethod(output ? "LoadAvailableOutputDevices" : "LoadAvailableInputDevices", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int selected = (int)method.Invoke(model, [devices, names, new List<CycleDevice> { new() { Id = "new", Name = "Same name" } }, 0])!;
            if (output) model.SelectedAvailableOutputIndex = selected;
            else model.SelectedAvailableInputIndex = selected;
            Assert.True(button.IsEnabled);
            button.Command = null;
        });
    }
}
