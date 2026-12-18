namespace AudioPilot.Tests.Helpers;

public sealed class QuickPanelPlacementTests
{
    [Fact]
    public void ComputeCenteredPlacement_CentersWithinPrimaryMonitorAtStandardDpi()
    {
        (double width, double height, int x, int y, int pixelsWide, int pixelsHigh) = QuickPanelPlacement.ComputeCenteredPlacement(
            workLeft: 0, workTop: 0, workRight: 1920, workBottom: 1040,
            requestedWidth: 460, requestedHeight: 500, dpiScale: 1.0);

        Assert.Equal(460d, width);
        Assert.Equal(500d, height);
        Assert.Equal(460, pixelsWide);
        Assert.Equal(500, pixelsHigh);
        Assert.Equal(730, x);
        Assert.Equal(270, y);
    }

    [Fact]
    public void ComputeCenteredPlacement_HandlesNegativeCoordinateSecondaryMonitorAndHighDpi()
    {
        // Secondary monitor to the left of primary at 150% DPI (1920x1040 physical -> 1280x693.33 DIP).
        (double width, double height, int x, int y, int pixelsWide, int pixelsHigh) = QuickPanelPlacement.ComputeCenteredPlacement(
            workLeft: -1920, workTop: -120, workRight: 0, workBottom: 920,
            requestedWidth: 460, requestedHeight: 500, dpiScale: 1.5);

        Assert.Equal(460d, width);
        Assert.Equal(500d, height);
        Assert.Equal(690, pixelsWide);
        Assert.Equal(750, pixelsHigh);
        Assert.Equal(-1920 + (1920 - 690) / 2, x);
        Assert.Equal(-120 + (1040 - 750) / 2, y);
    }

    [Fact]
    public void ComputeCenteredPlacement_ClampsOversizedPanelToWorkAreaWithMargin()
    {
        // Small 800x600 work area at 200% DPI -> 400x300 DIP -> max 376x276 DIP after 24 DIP margin.
        (double width, double height, int x, int y, int pixelsWide, int pixelsHigh) = QuickPanelPlacement.ComputeCenteredPlacement(
            workLeft: 0, workTop: 0, workRight: 800, workBottom: 600,
            requestedWidth: 500, requestedHeight: 500, dpiScale: 2.0);

        Assert.Equal(376d, width);
        Assert.Equal(276d, height);
        Assert.Equal(752, pixelsWide);
        Assert.Equal(552, pixelsHigh);
        Assert.Equal(24, x);
        Assert.Equal(24, y);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ComputeCenteredPlacement_FallsBackToUnitScaleForInvalidDpi(double invalidScale)
    {
        (double width, double height, int x, int y, _, _) = QuickPanelPlacement.ComputeCenteredPlacement(
            workLeft: 0, workTop: 0, workRight: 1000, workBottom: 800,
            requestedWidth: 400, requestedHeight: 300, dpiScale: invalidScale);

        Assert.Equal(400d, width);
        Assert.Equal(300d, height);
        Assert.Equal(300, x);
        Assert.Equal(250, y);
    }
}
