using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class OverlayWindowTests
{
    [Theory]
    [InlineData(AppTheme.Dark, OverlayActionStateKind.Enabled, "OverlaySuccessTextBrush")]
    [InlineData(AppTheme.Dark, OverlayActionStateKind.Disabled, "OverlayErrorDeviceBrush")]
    [InlineData(AppTheme.Dark, OverlayActionStateKind.Neutral, "OverlayPrimaryTextBrush")]
    [InlineData(AppTheme.Light, OverlayActionStateKind.Enabled, "OverlaySuccessTextBrush")]
    [InlineData(AppTheme.Light, OverlayActionStateKind.Disabled, "OverlayErrorDeviceBrush")]
    [InlineData(AppTheme.Light, OverlayActionStateKind.Neutral, "OverlayPrimaryTextBrush")]
    public void ActionDetail_UsesStateColorAndNeutralHeadingInBothThemes(AppTheme theme, OverlayActionStateKind kind, string brushKey)
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();
            try
            {
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative),
                });
                window.UpdateContent(kind, "Push-to-talk", "Microphone state");
                var state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Push-to-talk", state.Header);
                Assert.Equal("Microphone state", Assert.Single(state.Rows, row => row.Visibility == Visibility.Visible).Value);
                var value = (TextBlock)window.FindName("StructuredRow1ValueText");
                var run = Assert.IsType<Run>(Assert.Single(value.Inlines));
                Assert.Equal(((SolidColorBrush)window.FindResource(brushKey)).Color, ((SolidColorBrush)run.Foreground).Color);
                var header = (TextBlock)window.FindName("StructuredHeaderText");
                var headingRun = Assert.IsType<Run>(Assert.Single(header.Inlines));
                Assert.Equal(((SolidColorBrush)window.FindResource("OverlayPrimaryTextBrush")).Color, ((SolidColorBrush)headingRun.Foreground).Color);
            }
            finally { window.Cleanup(); }
        });
    }

    [Theory]
    [InlineData(1, 360)]
    [InlineData(1.25, 450)]
    [InlineData(1.5, 540)]
    [InlineData(2, 720)]
    [InlineData(3, 1080)]
    public void LayoutConstraints_PreserveLogicalWidthAcrossDisplayScales(double scale, int expectedWidthPx)
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();
            try
            {
                window.UpdateContent("Current track", "LONG FIXTURE STREAM TITLE", "Fixture streamer");
                int width = window.ApplyLayoutConstraints(3792, 1968, scale, scale);
                Assert.Equal(expectedWidthPx, width);
                Assert.Equal(360, window.Width);

                window.ApplyLayoutConstraints(2544, 1376, 1, 1);
                Assert.Equal(360, window.Width);
                Assert.Equal(100, window.MinHeight);
            }
            finally { window.Cleanup(); }
        });
    }

    [Fact]
    public void LayoutConstraints_ConstrainSmallWorkAreaAndRestoreNormalMinimumHeight()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();
            try
            {
                Assert.Equal(240, window.ApplyLayoutConstraints(240, 150, 3, 3));
                Assert.Equal(80, window.Width);
                Assert.Equal(50, window.MinHeight);
                Assert.Equal(50, window.MaxHeight);
                window.ApplyLayoutConstraints(3792, 1968, 3, 3);
                Assert.Equal(360, window.Width);
                Assert.Equal(100, window.MinHeight);
            }
            finally { window.Cleanup(); }
        });
    }

    [Fact]
    public void UpdateAudioStatusContent_ShowsDeviceLevelsAndIndependentMuteStates()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();
            try
            {
                var language = new LocalizationService("en");
                LocalizationContext.SetService(window, language);
                window.UpdateAudioStatusContent(new(
                    new(AudioEndpointStatusKind.Available, "Unmuted", 0, false),
                    new(AudioEndpointStatusKind.Available, "USB microphone", 75.5f, true)));

                var state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Audio status", state.Header);
                Assert.Equal(Visibility.Visible, state.StructuredPanelVisibility);
                Assert.Equal(Visibility.Collapsed, state.MediaPanelVisibility);
                Assert.Equal(["Unmuted", "0% · Unmuted", "USB microphone", "75.5% · Muted"], state.Rows.Select(row => row.Value));
                Assert.All(state.Rows, row => Assert.Equal(Visibility.Visible, row.Visibility));

                language.SetLanguage("es");
                state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal(["Unmuted", $"0% · {language["Overlay_Unmuted"]}", "USB microphone", $"75.5% · {language["Overlay_Muted"]}"],
                    state.Rows.Select(row => row.Value));

                language.SetLanguage("en");
                window.UpdateAudioStatusContent(new(new(AudioEndpointStatusKind.NoDevice), new(AudioEndpointStatusKind.Unavailable)));
                state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal(["No default device", "Status unavailable"], state.Rows.Where(row => row.Visibility == Visibility.Visible).Select(row => row.Value));
                language.SetLanguage("es");
                state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal([language["Overlay_NoDefaultDevice"], "Estado no disponible"],
                    state.Rows.Where(row => row.Visibility == Visibility.Visible).Select(row => row.Value));
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void TrySplitListenOverlayDeviceLines_ReturnsTrue_ForExpectedInput()
    {
        bool result = OverlayWindow.TrySplitListenOverlayDeviceLinesForTests(
            "Desk Mic\nTo: Headphones",
            out string inputLine,
            out string outputLine);

        Assert.True(result);
        Assert.Equal("Desk Mic", inputLine);
        Assert.Equal("To: Headphones", outputLine);
    }

    [Fact]
    public void TrySplitListenOverlayDeviceLines_ReturnsFalse_ForInvalidOutputPrefix()
    {
        bool result = OverlayWindow.TrySplitListenOverlayDeviceLinesForTests(
            "Desk Mic\nHeadphones",
            out string inputLine,
            out string outputLine);

        Assert.False(result);
        Assert.Equal("Desk Mic", inputLine);
        Assert.Equal("Headphones", outputLine);
    }

    [Theory]
    [InlineData(OverlayMonitorMode.Cursor, 100, 200, 300, 100, "cursor")]
    [InlineData(OverlayMonitorMode.Cursor, 0, 200, 300, 200, "foreground-window")]
    [InlineData(OverlayMonitorMode.ActiveWindow, 100, 200, 300, 200, "foreground-window")]
    [InlineData(OverlayMonitorMode.ActiveWindow, 100, 0, 300, 100, "cursor")]
    [InlineData(OverlayMonitorMode.Primary, 100, 200, 300, 300, "primary")]
    public void ResolveTargetMonitor_FollowsConfiguredMonitorModeWithFallback(
        OverlayMonitorMode mode,
        long cursorMonitor,
        long foregroundMonitor,
        long primaryMonitor,
        long expectedMonitor,
        string expectedSource)
    {
        (nint monitor, string source) = OverlayWindow.ResolveTargetMonitor(
            mode,
            getCursorMonitor: () => (nint)cursorMonitor,
            getForegroundMonitor: () => (nint)foregroundMonitor,
            getPrimaryMonitor: () => (nint)primaryMonitor,
            getOverlayWindowMonitor: () => nint.Zero);

        Assert.Equal((nint)expectedMonitor, monitor);
        Assert.Equal(expectedSource, source);
    }

    [Theory]
    [InlineData(OverlayPosition.TopLeft, 0.2, -3, 0.5, 0)]
    [InlineData(OverlayPosition.BottomCenter, 12.0, 4, 10.0, 4)]
    public void ApplyDisplayOptions_ClampsDurationAndStackIndex(
        OverlayPosition position,
        double durationSeconds,
        int stackIndex,
        double expectedDurationSeconds,
        int expectedStackIndex)
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.ApplyDisplayOptions(position, durationSeconds, stackIndex);
                OverlayWindow.OverlayDisplayStateForTests displayState = window.GetDisplayStateForTests();

                Assert.Equal(position, displayState.Position);
                Assert.Equal(expectedStackIndex, displayState.StackIndex);
                Assert.Equal(expectedDurationSeconds, displayState.DurationSeconds);
                Assert.Equal(TimeSpan.FromSeconds(expectedDurationSeconds), displayState.CloseTimerInterval);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void BeginFadeOutAndClose_AttachesCompletionHandlerIdempotently()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                Assert.True(window.GetDisplayStateForTests().HasFadeOutStoryboard);

                window.BeginFadeOutAndCloseForTests();
                Assert.True(window.GetDisplayStateForTests().IsFadeOutCompletionHooked);

                window.BeginFadeOutAndCloseForTests();
                Assert.True(window.GetDisplayStateForTests().IsFadeOutCompletionHooked);

                window.StopFadeOutForTests();
                Assert.False(window.GetDisplayStateForTests().IsFadeOutCompletionHooked);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void StopFadeOut_DetachesFadeInCompletionHandler_AndClearsRunningState()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.BeginFadeInForTests();
                Assert.True(window.GetDisplayStateForTests().IsFadeInRunning);
                Assert.True(window.GetDisplayStateForTests().IsFadeInCompletionHooked);

                window.StopFadeOutForTests();

                Assert.False(window.GetDisplayStateForTests().IsFadeInRunning);
                Assert.False(window.GetDisplayStateForTests().IsFadeInCompletionHooked);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void MediaSeekDetailIsShownAndClearedWhenOverlayIsReused()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();
            try
            {
                window.UpdateContent("Seek forward", "Song", "Artist", "1:24 → 1:34");
                OverlayWindow.MediaOverlayTextStateForTests state = window.GetMediaOverlayTextStateForTests();
                Assert.Equal("Song", state.Title);
                Assert.Equal("Artist", state.Artist);
                Assert.Equal("1:24 → 1:34", state.Detail);
                Assert.Equal(Visibility.Visible, state.DetailVisibility);

                window.UpdateContent("Next track", "Other song", null);
                state = window.GetMediaOverlayTextStateForTests();
                Assert.Equal(string.Empty, state.Detail);
                Assert.Equal(Visibility.Collapsed, state.DetailVisibility);
                Assert.Equal(Visibility.Collapsed, state.ArtistVisibility);

                window.UpdateContent("Seek backward", "Other song", null, "1:34 → 1:24");
                window.UpdateContent("Player timeline unavailable");
                state = window.GetMediaOverlayTextStateForTests();
                Assert.Equal(Visibility.Collapsed, state.MediaPanelVisibility);
                Assert.Equal(Visibility.Visible, state.OverlayTextVisibility);
            }
            finally { window.Cleanup(); }
        });
    }

    [Fact]
    public void UpdateContent_ForMediaTrack_UsesDedicatedWrappedTextBlocks()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.UpdateContent("Next track", "A very long title that should stay in the title text block", "Artist");

                OverlayWindow.MediaOverlayTextStateForTests state = window.GetMediaOverlayTextStateForTests();
                Assert.Equal(Visibility.Collapsed, state.OverlayTextVisibility);
                Assert.Equal(Visibility.Collapsed, state.StructuredPanelVisibility);
                Assert.Equal(Visibility.Visible, state.MediaPanelVisibility);
                Assert.Equal("Next track", state.Header);
                Assert.Equal("A very long title that should stay in the title text block", state.Title);
                Assert.Equal("Artist", state.Artist);
                Assert.Equal(Visibility.Visible, state.ArtistVisibility);
                Assert.Equal(63, state.TitleMaxHeight);
                Assert.Equal("MediaOverlayInlineTextBlock", state.TitleElementType);
                Assert.Equal(3, state.TitleMaxLines);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void UpdateContent_AfterMediaTrack_RestoresPlainOverlayText()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.UpdateContent("Current track", "Song", null);
                window.UpdateContent("Plain message");

                OverlayWindow.MediaOverlayTextStateForTests state = window.GetMediaOverlayTextStateForTests();
                Assert.Equal(Visibility.Visible, state.OverlayTextVisibility);
                Assert.Equal(Visibility.Collapsed, state.StructuredPanelVisibility);
                Assert.Equal(Visibility.Collapsed, state.MediaPanelVisibility);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void ReusedOverlayDropsStatusGlyphsAndLabelsBeforeShowingASingleDevice()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var window = CreateOverlayWindow();
            try
            {
                window.UpdateAudioStatusContent(new(
                    new(AudioEndpointStatusKind.Available, "Speakers", 45, false),
                    new(AudioEndpointStatusKind.Available, "Mic", 75, true)));
                window.UpdateContent(OverlayDeviceKind.Input, "Switched input device", "Desk microphone");
                var state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Desk microphone", Assert.Single(state.Rows, row => row.Visibility == Visibility.Visible).Value);
                Assert.All(state.Rows, row => Assert.Empty(row.Label));
                Assert.All(state.Rows.Skip(1), row => Assert.Empty(row.Value));
                Assert.Empty(((TextBlock)window.FindName("StructuredRow1LabelText")).Inlines);

                window.UpdateContent("Done");
                state = window.GetStructuredOverlayTextStateForTests();
                Assert.Empty(state.Header);
                Assert.All(state.Rows, row => Assert.Empty(row.Value));
            }
            finally { window.Cleanup(); }
        });
    }

    [Fact]
    public void UpdateContent_ForDevice_UsesStructuredTrimmedRows()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.UpdateContent(OverlayDeviceKind.Output, "Switched output device", "Very Long Speakers Device Name");

                OverlayWindow.StructuredOverlayTextStateForTests state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal(Visibility.Collapsed, state.OverlayTextVisibility);
                Assert.Equal(Visibility.Visible, state.StructuredPanelVisibility);
                Assert.Equal(Visibility.Collapsed, state.MediaPanelVisibility);
                Assert.Equal("Switched output device", state.Header);
                Assert.Equal(Visibility.Visible, state.Rows[0].Visibility);
                Assert.Equal(Visibility.Collapsed, state.Rows[0].LabelVisibility);
                Assert.Equal("Very Long Speakers Device Name", state.Rows[0].Value);
                Assert.Equal(TextAlignment.Center, state.Rows[0].ValueTextAlignment);
                Assert.Equal(60, state.Rows[0].ValueMaxHeight);
                Assert.Equal(TextTrimming.CharacterEllipsis, state.Rows[0].ValueTextTrimming);
                Assert.Equal(TextWrapping.Wrap, state.Rows[0].ValueTextWrapping);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void UpdateContent_ForListenInput_SplitsInputAndOutputRows()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.UpdateContent(OverlayDeviceKind.Input, "Listen to input enabled", "Desk Mic\nTo: Headphones");

                OverlayWindow.StructuredOverlayTextStateForTests state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Listen to input enabled", state.Header);
                Assert.Equal("Desk Mic", state.Rows[0].Value);
                Assert.Equal(Visibility.Collapsed, state.Rows[0].LabelVisibility);
                Assert.Equal("To: ", state.Rows[1].Label);
                Assert.Equal("Headphones", state.Rows[1].Value);
                Assert.Equal(TextAlignment.Left, state.Rows[1].ValueTextAlignment);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void SwitchHintsFollowLanguageAndClearWhenThePresenterIsReused(AppTheme theme)
    {
        TestExecutionGuards.RunSta(() =>
        {
            var window = CreateOverlayWindow();
            try
            {
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative),
                });
                var language = new LocalizationService("en");
                LocalizationContext.SetService(window, language);
                ReadOnlySpan<int> widths = [280, 360];
                foreach (var (hint, key, image) in new[]
                {
                    (SwitchHint.CommunicationsExcluded, "Overlay_SwitchCommunicationsExcluded", "scope"),
                    (SwitchHint.Playback, "Overlay_SwitchOtherPlayback", "playback"),
                    (SwitchHint.Recording, "Overlay_SwitchOtherRecording", "recording")
                })
                {
                    bool input = hint == SwitchHint.Recording;
                    string device = input ? "USB Mic" : "Headphones";
                    window.UpdateContent(input ? OverlayDeviceKind.Input : OverlayDeviceKind.Output,
                        input ? "Switched input device" : "Switched output device", device);
                    window.SetSwitchHint(hint);
                    foreach (var option in LocalizationService.Languages.Where(item => item.Code != "System"))
                    {
                        language.SetLanguage(option.Code);
                        Assert.Equal(language[key], window.SwitchHintText.Text);
                        Assert.Equal(Visibility.Visible, window.SwitchHintPanel.Visibility);
                        Assert.False(window.CanUpdateSwitchHint);
                        var content = (FrameworkElement)window.Content;
                        foreach (int width in widths)
                        {
                            window.ApplyLayoutConstraints(width, 600, 1, 1);
                            content.Measure(new Size(width, double.PositiveInfinity));
                            content.Arrange(new Rect(0, 0, width, Math.Max(window.MinHeight, content.DesiredSize.Height)));
                            content.UpdateLayout();
                            var text = window.SwitchHintText;
                            var bounds = text.TransformToAncestor(content).TransformBounds(new Rect(text.RenderSize));
                            Assert.True(bounds.Left >= 0 && bounds.Right <= content.ActualWidth + 1 && bounds.Bottom <= content.ActualHeight + 1);
                            Assert.False(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(text));
                            if (width == 360)
                                WpfWindowLayout.Capture(content, $"switch-{image}-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                        }
                        Assert.Equal(device, window.GetStructuredOverlayTextStateForTests().Rows[0].Value);
                    }
                    if (hint == SwitchHint.CommunicationsExcluded) window.UpdateContent("Playing", "Song", "Artist");
                    else window.UpdateContent("Next");
                    Assert.Equal(Visibility.Collapsed, window.SwitchHintPanel.Visibility);
                    Assert.Empty(window.SwitchHintText.Text);
                }
            }
            finally { window.Cleanup(); }
        });
    }

    [Fact]
    public void RoutineOverlaysTranslateGeneratedTextAndPreserveUserNames()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();
            try
            {
                var language = new LocalizationService("en");
                LocalizationContext.SetService(window, language);
                window.UpdateRoutineContent("Muted - Output - Output/Input", "Input", "Muted");
                language.SetLanguage("es");
                var state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Muted - Output - Salida/Entrada", state.Header);
                Assert.Equal("Input", state.Rows[0].Value);
                Assert.Equal("Muted", state.Rows[1].Value);

                window.UpdateRoutinePartialContent("Muted - Partial", "Speakers", null, null, "Mic");
                Assert.Equal("Muted - Parcial", window.GetStructuredOverlayTextStateForTests().Header);
                window.UpdateRoutineContent("Restored audio", "Speakers", "Mic");
                Assert.Equal("Audio restaurado", window.GetStructuredOverlayTextStateForTests().Header);
                window.UpdateContent(OverlayDeviceKind.Error, "Routine action unavailable", "Input monitoring could not be changed (listen-state-read-failed).");
                Assert.Equal("No se pudo cambiar la monitorización de entrada (listen-state-read-failed).",
                    window.GetStructuredOverlayTextStateForTests().Rows[0].Value);
                window.UpdateContent(OverlayDeviceKind.Error, "Routine action unavailable",
                    "Failed to switch the default communications-output device. Failed to switch the default communications-input device.");
                Assert.Equal("No se pudo cambiar la salida predeterminada de comunicaciones. No se pudo cambiar la entrada predeterminada de comunicaciones.",
                    window.GetStructuredOverlayTextStateForTests().Rows[0].Value);
                window.UpdateContent(OverlayDeviceKind.Output, "Routine skipped", "Muted", verbatim: true);
                state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Routine skipped", state.Header);
                Assert.Equal("Muted", state.Rows[0].Value);
            }
            finally { window.Cleanup(); }
        });
    }

    [Fact]
    public void UpdateRoutinePartialContent_UsesLabeledStructuredRows()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.UpdateRoutinePartialContent(
                    "Desk - Partial",
                    "Speakers",
                    null,
                    null,
                    "Microphone With A Long Name");

                OverlayWindow.StructuredOverlayTextStateForTests state = window.GetStructuredOverlayTextStateForTests();
                Assert.Equal("Desk - Partial", state.Header);
                Assert.Equal("Output: ", state.Rows[0].Label);
                Assert.Equal("Speakers", state.Rows[0].Value);
                Assert.Equal("Input failed: ", state.Rows[1].Label);
                Assert.Equal("Microphone With A Long Name", state.Rows[1].Value);
                Assert.Equal(60, state.Rows[1].ValueMaxHeight);
                Assert.Equal(TextTrimming.CharacterEllipsis, state.Rows[1].ValueTextTrimming);
                Assert.Equal(TextWrapping.Wrap, state.Rows[1].ValueTextWrapping);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void UpdateContent_ForMediaTrack_RendersTitleThroughInlineBuilder()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                window.UpdateContent("Next track", "Launch day 😀 highlights", "Artist");

                OverlayWindow.MediaOverlayTextStateForTests state = window.GetMediaOverlayTextStateForTests();
                Assert.Contains("Launch day", state.Title, StringComparison.Ordinal);
                Assert.Contains("highlights", state.Title, StringComparison.Ordinal);
                Assert.Equal("MediaOverlayInlineTextBlock", state.TitleElementType);
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void Constructor_SharesEmojiCacheAcrossMediaTextElements()
    {
        TestExecutionGuards.RunSta(() =>
        {
            OverlayWindow window = CreateOverlayWindow();

            try
            {
                Assert.True(window.MediaEmojiFactoriesAreSharedForTests());
            }
            finally
            {
                window.Cleanup();
            }
        });
    }

    [Fact]
    public void CalculateOverlayPlacement_CentersWithinWorkArea()
    {
        OverlayWindow.OverlayPixelPlacement placement = OverlayWindow.CalculateOverlayPlacement(
            new Rect(120, 0, 880, 700),
            desiredWidthPx: 360,
            desiredHeightPx: 100,
            marginPxX: 8,
            marginPxY: 8,
            stackGapPx: 4,
            OverlayPosition.Center,
            stackIndex: 0);

        Assert.Equal(380, placement.Left);
        Assert.Equal(300, placement.Top);
        Assert.Equal(360, placement.Width);
        Assert.Equal(100, placement.Height);
    }

    [Fact]
    public void CalculateOverlayPlacement_ConstrainsOverlayToVerySmallWorkArea()
    {
        var workArea = new Rect(50, 70, 20, 15);

        OverlayWindow.OverlayPixelPlacement placement = OverlayWindow.CalculateOverlayPlacement(
            workArea,
            desiredWidthPx: 360,
            desiredHeightPx: 100,
            marginPxX: 8,
            marginPxY: 8,
            stackGapPx: 4,
            OverlayPosition.BottomRight,
            stackIndex: 3);

        Assert.True(placement.Width <= workArea.Width);
        Assert.True(placement.Height <= workArea.Height);
        Assert.InRange(placement.Left, (int)workArea.Left, (int)workArea.Right - placement.Width);
        Assert.InRange(placement.Top, (int)workArea.Top, (int)workArea.Bottom - placement.Height);
    }

    [Theory]
    [InlineData(OverlayPosition.TopRight)]
    [InlineData(OverlayPosition.BottomRight)]
    public void CalculateOverlayPlacement_ExplicitCumulativeOffsetKeepsVariableHeightCardsSeparated(OverlayPosition position)
    {
        var workArea = new Rect(0, 0, 1000, 800);
        OverlayWindow.OverlayPixelPlacement first = OverlayWindow.CalculateOverlayPlacement(
            workArea,
            desiredWidthPx: 360,
            desiredHeightPx: 140,
            marginPxX: 8,
            marginPxY: 8,
            stackGapPx: 5,
            position,
            stackIndex: 0,
            stackOffsetPx: 0);
        OverlayWindow.OverlayPixelPlacement second = OverlayWindow.CalculateOverlayPlacement(
            workArea,
            desiredWidthPx: 360,
            desiredHeightPx: 80,
            marginPxX: 8,
            marginPxY: 8,
            stackGapPx: 5,
            position,
            stackIndex: 1,
            stackOffsetPx: 145);

        if (position == OverlayPosition.TopRight)
        {
            Assert.Equal(first.Top + first.Height + 5, second.Top);
        }
        else
        {
            Assert.Equal(second.Top + second.Height + 5, first.Top);
        }
    }

    [Fact]
    public void ReusedOverlay_ClearsIconWhenNextMessageHasNoIcon()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var window = CreateOverlayWindow();
            try
            {
                window.UpdateContent(OverlayDeviceKind.Input, "Input device", "Microphone");
                var icon = (System.Windows.Shapes.Path)window.FindName("StructuredGlyph");
                Assert.Equal(Visibility.Visible, icon.Visibility);
                Assert.Same(AudioPilot.Controls.AppMenuGlyphs.Input, icon.Data);
                window.UpdateContent("Plain message");
                Assert.Equal(Visibility.Collapsed, icon.Visibility);
                Assert.Null(icon.Data);
                window.UpdateContent("Current track", "Title", "Artist");
                Assert.Same(AudioPilot.Controls.AppMenuGlyphs.Media, ((System.Windows.Shapes.Path)window.FindName("MediaGlyph")).Data);
                window.UpdateAudioStatusContent(new(new(AudioEndpointStatusKind.NoDevice), new(AudioEndpointStatusKind.NoDevice)));
                Assert.Equal(Visibility.Collapsed, icon.Visibility);
            }
            finally { window.Cleanup(); }
        });
    }

    private static OverlayWindow CreateOverlayWindow()
    {
        return new OverlayWindow("Overlay Test");
    }
}
