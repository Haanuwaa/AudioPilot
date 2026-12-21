using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Models;

namespace AudioPilot.Tests.Helpers;

internal static class WpfWindowLayout
{
    internal static async Task WithResources(AppTheme theme, Func<Task> action)
    {
        Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        Window? previousMain = app.MainWindow;
        var resources = new ResourceDictionary
        {
            ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
            ["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter(),
        };
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative) });
        TestMenuResources.AddIcons(resources);
        app.Resources = resources;
        try { await action(); }
        finally { app.Resources = previous; app.MainWindow = previousMain; }
    }

    internal static async Task CompleteAndWaitForEnabledAsync(Button button, Action complete)
    {
        var enabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (button.IsEnabled) enabled.TrySetResult();
        }
        button.IsEnabledChanged += OnEnabledChanged;
        try
        {
            complete();
            await enabled.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally { button.IsEnabledChanged -= OnEnabledChanged; }
    }

    internal static void Layout(Window window, double width, double height)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
    }

    internal static void AssertFieldsWithin(FrameworkElement body, ScrollViewer viewer)
    {
        foreach (FrameworkElement field in WpfVisualTree.Descendants(body).OfType<FrameworkElement>()
            .Where(element => element is TextBox or ComboBox or CheckBox && element.ActualWidth > 0 && element.ActualHeight > 0))
        {
            // A collapsed ancestor can leave its child with the previous viewport's render size.
            if (!ParticipatesInLayout(field, body)) continue;
            Rect bounds = field.TransformToAncestor(body).TransformBounds(new Rect(field.RenderSize));
            Assert.True(bounds.Left >= -1 && bounds.Right <= viewer.ViewportWidth + 1, $"{field.GetType().Name}: {bounds}, viewport={viewer.ViewportWidth}");
        }
    }

    private static bool ParticipatesInLayout(DependencyObject field, FrameworkElement body)
    {
        for (DependencyObject? current = field; current != null && current != body; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    internal static void Capture(FrameworkElement content, string name, string variable = "AUDIOPILOT_TEST_CAPTURE_DIR")
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        int width = (int)Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
        int height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (DrawingContext drawing = background.RenderOpen())
            drawing.DrawRectangle((Brush)content.FindResource("WindowBackgroundBrush"), null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name)); encoder.Save(file);
    }
}
