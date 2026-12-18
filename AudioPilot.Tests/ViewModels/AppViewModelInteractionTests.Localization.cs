using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Fact]
    public void ChangingLanguageRefreshesSavedRoutineConflictsInPlace()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            model.SettingsLanguageDraft = "en";
            model.Routines.Add(new() { Name = "Desk", TriggerKind = RoutineTriggerKind.DeviceChange, OutputDeviceId = "speakers" });
            model.Routines.Add(new() { Name = "Game", TriggerKind = RoutineTriggerKind.DeviceChange, OutputDeviceId = "headset" });
            var desk = model.Routines[0];
            Assert.Contains("different output targets", desk.ConflictSummary);

            model.SettingsLanguageDraft = "es";
            Assert.Same(desk, model.Routines[0]);
            Assert.Contains("Cambio de dispositivo", desk.ConflictSummary);
            Assert.Contains("destinos de salida", desk.ConflictSummary);

            model.SettingsLanguageDraft = "en";
            Assert.Contains("different output targets", desk.ConflictSummary);
        });
    }

    [Fact]
    public void CliThemeUpdatePreservesDraftsUntilSavedAndAppliesToCleanFields()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var cached = BuildCachedSettings();
            cached.App.Theme = AppTheme.Dark;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            var model = harness.ViewModel;
            model.SettingsPlayAppSoundsDraft = false;
            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task<(bool Updated, string? Error)> operation;
            try
            {
                operation = model.SetConfigFromCliAsync("theme", "System", TestContext.Current.CancellationToken);
                Assert.False(operation.IsCompleted);
                model.Theme = AppTheme.Light;
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }
            TestPrivateAccess.RunTaskOnDispatcher(operation);
            Assert.True(operation.Result.Updated, operation.Result.Error);
            Assert.Equal(AppTheme.System, harness.SettingsService.LoadSettings().App.Theme);
            Assert.Equal(AppTheme.Light, model.Theme);
            Assert.Equal(AppTheme.Light, model.SettingsThemeDraft);
            Assert.False(model.SettingsPlayAppSoundsDraft);
            Task<(bool Updated, string? Error)> repeated = model.SetConfigFromCliAsync(" ThEmE ", "System", TestContext.Current.CancellationToken);
            TestPrivateAccess.RunTaskOnDispatcher(repeated);
            Assert.True(repeated.Result.Updated, repeated.Result.Error);
            Assert.Equal(AppTheme.Light, model.Theme);
            Assert.Equal(AppTheme.Light, model.SettingsThemeDraft);
            Assert.Equal(AppTheme.System, harness.SettingsService.LoadSettings().App.Theme);
            TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync());
            Assert.Equal(AppTheme.Light, harness.SettingsService.LoadSettings().App.Theme);
            repeated = model.SetConfigFromCliAsync("theme", "System", TestContext.Current.CancellationToken);
            TestPrivateAccess.RunTaskOnDispatcher(repeated);
            Assert.True(repeated.Result.Updated, repeated.Result.Error);
            Assert.Equal(AppTheme.System, model.Theme);
            Assert.Equal(AppTheme.System, model.SettingsThemeDraft);
            Assert.False(model.SettingsPlayAppSoundsDraft);
            TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(model.CleanupAsync());
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CliLanguageUpdatePreservesUnrelatedDraftsAndNewerLanguageEdits(bool newerLanguageEdit)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            var model = harness.ViewModel;
            model.SettingsPlayAppSoundsDraft = false;
            var device = new CycleDevice { Id = "draft-output", Name = "Draft device" };
            model.OutputCycleDevices.Add(device);

            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task<(bool Updated, string? Error)> operation;
            try
            {
                operation = model.SetConfigFromCliAsync("language", "es", TestContext.Current.CancellationToken);
                Assert.False(operation.IsCompleted);
                if (newerLanguageEdit) model.SettingsLanguageDraft = "en";
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }

            TestPrivateAccess.RunTaskOnDispatcher(operation);
            var (updated, error) = operation.GetAwaiter().GetResult();
            Assert.True(updated, error);
            Assert.Equal("es", harness.SettingsService.LoadSettings().App.Language);
            string expectedLanguage = newerLanguageEdit ? "en" : "es";
            Assert.Equal(expectedLanguage, model.SettingsLanguageDraft);
            Assert.Equal(expectedLanguage, model.Localization.EffectiveLanguage);
            Assert.False(model.SettingsPlayAppSoundsDraft);
            Assert.Same(device, model.OutputCycleDevices.Last());
            TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(model.CleanupAsync());
        });
    }

    [Fact]
    public void ApplyPreservesANewerLanguageSelection_AndTheNextApplyPersistsIt()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            var model = harness.ViewModel;
            model.SettingsLanguageDraft = "es";
            SemaphoreSlim gate = TestPrivateAccess.GetField<SemaphoreSlim>(model, "_settingsWriteSemaphore");
            gate.Wait(TestContext.Current.CancellationToken);
            Task operation;
            try
            {
                operation = TestPrivateAccess.InvokeNonPublicTask(model, "ApplySettingsAsync", false);
                Assert.True(model.IsApplyingSettings);
                Assert.False(operation.IsCompleted);
                model.SettingsLanguageDraft = "en";
            }
            finally { gate.Release(); }
            TestPrivateAccess.RunTaskOnDispatcher(operation);
            Assert.Equal("es", harness.SettingsService.LoadSettings().App.Language);
            Assert.Equal("en", model.SettingsLanguageDraft);
            Assert.Equal("en", model.Localization.EffectiveLanguage);
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "ApplySettingsAsync", false));
            Assert.Equal("en", harness.SettingsService.LoadSettings().App.Language);
        });
    }
}
