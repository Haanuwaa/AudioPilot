using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Helpers;

[Collection("WpfApplicationIsolation")]
public sealed class DialogWindowHelperTests
{
    [Theory]
    [InlineData(ResizeMode.NoResize)]
    [InlineData(ResizeMode.CanResize)]
    public void WorkAreaLimits_AdaptMinimumsAndPreserveMaximizableWindowsAtDifferentDpi(ResizeMode resizeMode)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var dialog = new Window { MinWidth = 440, MinHeight = 480, MaxWidth = 1200, MaxHeight = 1000, ResizeMode = resizeMode };
            try
            {
                DialogWindowHelper.ApplyWorkAreaConstraints(dialog, new(600, 400), dpiScale: 2);
                Assert.Equal(300, dialog.MinWidth);
                Assert.Equal(200, dialog.MinHeight);
                Assert.Equal(resizeMode == ResizeMode.NoResize ? 300 : 1200, dialog.MaxWidth);
                Assert.Equal(resizeMode == ResizeMode.NoResize ? 200 : 1000, dialog.MaxHeight);

                DialogWindowHelper.ApplyWorkAreaConstraints(dialog, new(1920, 1080), dpiScale: 1);
                Assert.Equal(440, dialog.MinWidth);
                Assert.Equal(480, dialog.MinHeight);
                Assert.Equal(1200, dialog.MaxWidth);
                Assert.Equal(1000, dialog.MaxHeight);
            }
            finally { dialog.Close(); }
        });
    }

    [VisualIntegrationFact]
    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    public void WorkAreaChangeWhileHiddenRefitsOnShowAndCancelsOnClose()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var dialog = new Window
            {
                Width = 420,
                Height = 300,
                ShowActivated = false,
                Opacity = 0,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
            };
            using var lifetime = new DialogWorkAreaLifetime(dialog);
            void Flush() => dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            try
            {
                _ = new WindowInteropHelper(dialog).EnsureHandle();
                TestPrivateAccess.InvokeNonPublic(lifetime, "QueueFit");
                Flush();
                Assert.True(double.IsPositiveInfinity(dialog.MaxWidth));
                dialog.Show();
                Flush();
                Assert.True(double.IsFinite(dialog.MaxWidth));
                Assert.True(double.IsFinite(dialog.MaxHeight));
                dialog.Hide();
                TestPrivateAccess.InvokeNonPublic(lifetime, "QueueFit");
            }
            finally { dialog.Close(); }

            Flush();
            Assert.Null(TestPrivateAccess.GetField(lifetime, "_pending"));
        });
    }

    [Fact]
    public void CenterBeforeReveal_FitsHiddenNativeWindowDespiteOversizedWpfMinimum()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            double originalMinimum = SystemParameters.WorkArea.Height + 2000;
            var dialog = new Window { MinHeight = originalMinimum, Height = originalMinimum + 100, Width = 500, ShowInTaskbar = false };
            try
            {
                _ = new WindowInteropHelper(dialog).EnsureHandle();
                Assert.True(DialogWindowHelper.TryCenterBeforeReveal(dialog, null));
                Assert.True(dialog.MinHeight < originalMinimum);
                Assert.Equal(double.PositiveInfinity, dialog.MaxHeight);
                Assert.False(dialog.IsVisible);
            }
            finally { dialog.Close(); }
        });
    }

    [Fact]
    public void CalculateCenteredPosition_CentersWithinOwnerBounds()
    {
        DialogScreenPosition position = DialogWindowHelper.CalculateCenteredPosition(
            new DialogScreenRect(100, 100, 1100, 900),
            new DialogScreenRect(0, 0, 1920, 1040),
            dialogWidth: 600,
            dialogHeight: 400);

        Assert.Equal(new DialogScreenPosition(300, 300), position);
    }

    [Fact]
    public void CalculateCenteredPosition_ClampsDialogToMonitorWorkArea()
    {
        DialogScreenPosition position = DialogWindowHelper.CalculateCenteredPosition(
            new DialogScreenRect(1750, 900, 1950, 1100),
            new DialogScreenRect(0, 0, 1920, 1040),
            dialogWidth: 620,
            dialogHeight: 520);

        Assert.Equal(new DialogScreenPosition(1300, 520), position);
    }

    [Fact]
    public void CalculateCenteredPosition_AnchorsOversizedDialogAtWorkAreaOrigin()
    {
        DialogScreenPosition position = DialogWindowHelper.CalculateCenteredPosition(
            new DialogScreenRect(-1500, 100, -500, 900),
            new DialogScreenRect(-1600, 0, 0, 900),
            dialogWidth: 1800,
            dialogHeight: 1000);

        Assert.Equal(new DialogScreenPosition(-1600, 0), position);
    }

    [Fact]
    public void CalculateBoundedSize_LeavesNormalDialogUnchanged()
    {
        DialogScreenSize size = DialogWindowHelper.CalculateBoundedSize(
            new DialogScreenRect(0, 0, 1920, 1040),
            dialogWidth: 600,
            dialogHeight: 400);

        Assert.Equal(new DialogScreenSize(600, 400), size);
    }

    [Fact]
    public void CalculateBoundedSize_ReservesMarginOnSmallWorkArea()
    {
        DialogScreenSize size = DialogWindowHelper.CalculateBoundedSize(
            new DialogScreenRect(100, 50, 740, 410),
            dialogWidth: 960,
            dialogHeight: 900,
            margin: 16);

        Assert.Equal(new DialogScreenSize(608, 328), size);
    }

    [Fact]
    public void ResolveConfirmationDecision_ReturnsShouldConfirm_WhenPackagedAppSelectionIsAvailable()
    {
        var viewModel = new PackagedAppPickerViewModel(
        [
            new AudioDeviceHelper.PackagedAppIdentity("Spotify", "Spotify.App", "Spotify.Package", "Spotify")
        ]);
        viewModel.TrySelectAppUserModelId("Spotify.App");

        DialogConfirmationDecision decision = DialogWindowHelper.ResolveConfirmationDecision<PackagedAppPickerViewModel>(
            viewModel,
            static current => current.CanConfirmSelection);

        Assert.True(decision.HasExpectedViewModel);
        Assert.True(decision.CanConfirm);
        Assert.True(decision.ShouldConfirm);
        Assert.Equal("Spotify.App", viewModel.SelectedAppUserModelId);
    }

    [Fact]
    public void ResolveConfirmationDecision_ReturnsCannotConfirm_WhenPackagedAppSelectionIsUnavailable()
    {
        var viewModel = new PackagedAppPickerViewModel([])
        {
            SelectedApp = null
        };

        DialogConfirmationDecision decision = DialogWindowHelper.ResolveConfirmationDecision<PackagedAppPickerViewModel>(
            viewModel,
            static current => current.CanConfirmSelection);

        Assert.True(decision.HasExpectedViewModel);
        Assert.False(decision.CanConfirm);
        Assert.False(decision.ShouldConfirm);
        Assert.Equal(string.Empty, viewModel.SelectedAppUserModelId);
    }

    [Fact]
    public void ResolveConfirmationDecision_ReturnsMissingViewModel_WhenDataContextTypeDoesNotMatch()
    {
        DialogConfirmationDecision decision = DialogWindowHelper.ResolveConfirmationDecision<PackagedAppPickerViewModel>(
            dataContext: new object(),
            static current => current.CanConfirmSelection);

        Assert.False(decision.HasExpectedViewModel);
        Assert.False(decision.CanConfirm);
        Assert.False(decision.ShouldConfirm);
    }
}
