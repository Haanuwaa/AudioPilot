using System.Windows;
using System.Windows.Media;

namespace AudioPilot.Tests.Helpers;

// Isolated WPF tests load a theme without App.xaml. Keep the stand-ins on the test
// dispatcher and verify the keys against the application in the menu policy test.
internal static class TestMenuResources
{
    internal static IReadOnlyList<string> IconNames { get; } =
    [
        "AppGroups", "Clock", "Copy", "Cut", "Cycle", "Delete", "Duplicate", "Ducking", "Edit", "Enable",
        "Export", "Gamepad", "Headphones", "HeadphonesDisconnected", "Headset", "Input",
        "InputMuted", "Media", "MixBalance", "Moon", "Output", "Paste", "Pause", "QuickMixer", "Redo", "Routine",
        "Routing", "Search", "SelectAll", "SetDefault", "Settings", "Stop", "Undo", "Warning",
    ];

    internal static void AddIcons(ResourceDictionary resources)
    {
        foreach (string name in IconNames) resources[$"AppMenu{name}Icon"] = new DrawingImage();
    }
}
