using System.Windows.Input;

namespace AudioPilot.Tests.Helpers;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class SectionNavigationTests
{
    [Theory]
    [InlineData(Key.Tab, ModifierKeys.Control, 2, 0)]
    [InlineData(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, 0, 2)]
    [InlineData(Key.D2, ModifierKeys.Control, 2, 1)]
    [InlineData(Key.NumPad3, ModifierKeys.Control, 0, 2)]
    [InlineData(Key.Tab, ModifierKeys.None, 1, null)]
    [InlineData(Key.Tab, ModifierKeys.Control | ModifierKeys.Alt, 0, null)]
    [InlineData(Key.D1, ModifierKeys.Control | ModifierKeys.Shift, 0, null)]
    [InlineData(Key.D4, ModifierKeys.Control, 1, null)]
    [InlineData(Key.Z, ModifierKeys.Control, 0, null)]
    public void SelectsOnlyAvailableSectionsAndPreservesOtherShortcuts(Key key, ModifierKeys modifiers, int current, int? expected) =>
        Assert.Equal(expected, SectionNavigation.Target(key, modifiers, current, 3));
}
