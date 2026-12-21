using System.Windows;
using System.Windows.Media;

namespace AudioPilot.Tests.Helpers;

// Synthetic key events need a source, but even a zero-sized HwndSource can show a native window.
internal sealed class TestKeyboardSource : PresentationSource
{
    public override Visual RootVisual { get; set; } = null!;
    public override bool IsDisposed => false;
    protected override CompositionTarget GetCompositionTargetCore() => null!;
}
