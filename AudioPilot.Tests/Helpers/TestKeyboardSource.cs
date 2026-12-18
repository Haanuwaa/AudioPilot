using System.Windows;
using System.Windows.Media;

namespace AudioPilot.Tests.Helpers;

internal sealed class TestKeyboardSource : PresentationSource
{
    public override Visual RootVisual { get; set; } = null!;
    public override bool IsDisposed => false;
    protected override CompositionTarget GetCompositionTargetCore() => null!;
}
