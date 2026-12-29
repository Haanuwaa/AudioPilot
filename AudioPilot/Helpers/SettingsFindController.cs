using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Helpers;

/// <summary>Finds settings by their labels and explanations without hiding controls or changing their values.</summary>
internal sealed class SettingsFindController(FrameworkElement scope, ScrollViewer viewer, bool includeReadOnlyValues = false,
    SettingsFindController.SearchableList? searchableList = null) : IDisposable
{
    internal sealed record SearchableList(ListBox List, Func<object, string> Text);
    private readonly record struct Match(FrameworkElement Element, object? Item = null);
    private readonly Dictionary<Expander, bool> _expansion = [];
    private string? _cachedSearchLanguage;
    private ConditionalWeakTable<FrameworkElement, string> _searchTextCache = [];
    private readonly List<Match> _matches = [];
    private int _index = -1;
    private bool _revealed;
    private bool _restoringExpansion;
    private AdornerLayer? _layer;
    private MatchAdorner? _adorner;
    private DispatcherOperation? _pending;
    private bool _disposed;

    internal string Status => _matches.Count == 0
        ? LocalizationContext.GetService(scope)["Settings_FindNoMatches"]
        : LocalizationContext.GetService(scope).FormatKey("Settings_FindPosition", _index + 1, _matches.Count);
    internal bool HasMatches => _matches.Count > 0;
    internal FrameworkElement? CurrentMatch => _index >= 0 && _index < _matches.Count ? _matches[_index].Element : null;

    internal void Search(string query, bool revealMatch = true)
    {
        if (_disposed || string.IsNullOrWhiteSpace(query))
        {
            Clear();
            return;
        }

        DismissHighlight();
        string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var localization = LocalizationContext.GetService(scope);
        string effectiveLanguage = localization.EffectiveLanguage;
        if (!string.Equals(_cachedSearchLanguage, effectiveLanguage, StringComparison.Ordinal))
        {
            _cachedSearchLanguage = effectiveLanguage;
            _searchTextCache = [];
        }

        bool Matches(string text)
        {
            foreach (string word in words)
                if (!localization.ContainsForSearch(text, word)) return false;
            return true;
        }

        _matches.Clear();
        bool foundSection = false;
        foreach (var element in Descendants(scope).OfType<FrameworkElement>())
        {
            if (searchableList != null && ReferenceEquals(element, searchableList.List))
            {
                // Search the displayed data, including offscreen items, without realizing every row.
                foreach (object item in searchableList.List.Items)
                    if (Matches(searchableList.Text(item))) _matches.Add(new(element, item));
            }
            else if (IsCandidate(element) && Matches(GetCachedSearchText(element)))
            {
                // Prefer a matching section title over incidental mentions in earlier help text.
                if (!foundSection && !includeReadOnlyValues && searchableList == null &&
                    element is TextBlock { Parent: Expander } heading && Matches(heading.Text))
                {
                    _matches.Insert(0, new(element));
                    foundSection = true;
                }
                else _matches.Add(new(element));
            }
        }
        if (_matches.Count > 0)
        {
            _index = 0;
            _revealed = false;
            if (revealMatch)
            {
                HashSet<Expander> keepExpanded = CollectAncestorExpanders(_matches[0].Element);
                RestoreTrackedExpanders(keepExpanded);
                Reveal();
            }
            else
            {
                RestoreTrackedExpanders(keepExpanded: null);
            }
        }
        else
        {
            RestoreTrackedExpanders(keepExpanded: null);
            _index = -1;
            _revealed = false;
        }
    }

    internal void Move(int direction)
    {
        if (_disposed || _matches.Count == 0) return;
        if (!_revealed && direction > 0)
        {
            Reveal();
            return;
        }
        _index = (_index + direction + _matches.Count) % _matches.Count;
        Reveal();
    }

    internal void Clear()
    {
        DismissHighlight();
        RestoreTrackedExpanders(keepExpanded: null);
        _searchTextCache = [];
        _cachedSearchLanguage = null;
        _matches.Clear();
        _index = -1;
        _revealed = false;
    }

    private void RestoreTrackedExpanders(HashSet<Expander>? keepExpanded)
    {
        if (_expansion.Count == 0) return;
        _restoringExpansion = true;
        try
        {
            if (keepExpanded == null || keepExpanded.Count == 0)
            {
                foreach (var (expander, expanded) in _expansion)
                {
                    expander.Expanded -= OnTrackedExpanderToggled;
                    expander.Collapsed -= OnTrackedExpanderToggled;
                    ExpanderScrollBehavior.SetExpandedWithoutScrolling(expander, expanded);
                }
                _expansion.Clear();
            }
            else
            {
                List<Expander>? toRestore = null;
                foreach (Expander expander in _expansion.Keys)
                {
                    if (!keepExpanded.Contains(expander))
                    {
                        toRestore ??= [];
                        toRestore.Add(expander);
                    }
                }
                if (toRestore != null)
                {
                    foreach (Expander expander in toRestore)
                    {
                        bool expanded = _expansion[expander];
                        _expansion.Remove(expander);
                        expander.Expanded -= OnTrackedExpanderToggled;
                        expander.Collapsed -= OnTrackedExpanderToggled;
                        ExpanderScrollBehavior.SetExpandedWithoutScrolling(expander, expanded);
                    }
                }
            }
        }
        finally { _restoringExpansion = false; }
    }

    private HashSet<Expander> CollectAncestorExpanders(FrameworkElement target)
    {
        HashSet<Expander> ancestors = [];
        for (DependencyObject? parent = target; parent != null && !ReferenceEquals(parent, scope); parent = GetParent(parent))
        {
            if (parent is Expander expander) ancestors.Add(expander);
        }
        return ancestors;
    }

    private static DependencyObject? GetParent(DependencyObject element) =>
        LogicalTreeHelper.GetParent(element) ?? (element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : null);

    private string GetCachedSearchText(FrameworkElement element)
    {
        // Diagnostics values can change between snapshots even when the label and language stay the same.
        if (includeReadOnlyValues && element is TextBox { IsReadOnly: true } box)
            return AutomationProperties.GetName(box) + " " + box.Text;
        if (includeReadOnlyValues && element is TextBlock heading) return heading.Text;
        if (!_searchTextCache.TryGetValue(element, out string? cached))
        {
            cached = GetSearchText(element);
            _searchTextCache.AddOrUpdate(element, cached);
        }
        return cached;
    }

    public void Dispose() { if (_disposed) return; Clear(); _disposed = true; }

    internal void DismissHighlight()
    {
        _pending?.Abort();
        _pending = null;
        RemoveAdorner();
    }

    private void OnTrackedExpanderToggled(object sender, RoutedEventArgs e)
    {
        if (_restoringExpansion || sender is not Expander expander || !ReferenceEquals(e.OriginalSource, expander)) return;
        expander.Expanded -= OnTrackedExpanderToggled;
        expander.Collapsed -= OnTrackedExpanderToggled;
        _expansion.Remove(expander);
    }

    private void Reveal()
    {
        DismissHighlight();
        if (CurrentMatch is not { } target || scope.Dispatcher.HasShutdownStarted) return;
        _revealed = true;
        _restoringExpansion = true;
        try
        {
            for (DependencyObject? parent = target; parent != null && !ReferenceEquals(parent, scope); parent = GetParent(parent))
            {
                if (parent is not Expander expander) continue;
                if (_expansion.TryAdd(expander, expander.IsExpanded))
                {
                    expander.Expanded += OnTrackedExpanderToggled;
                    expander.Collapsed += OnTrackedExpanderToggled;
                }
                ExpanderScrollBehavior.SetExpandedWithoutScrolling(expander, true);
            }
        }
        finally { _restoringExpansion = false; }
        _pending = scope.Dispatcher.BeginInvoke(() =>
        {
            _pending = null;
            if (_disposed || !ReferenceEquals(CurrentMatch, target)) return;
            if (target is ListBox list && _matches[_index].Item is { } item)
            {
                list.ScrollIntoView(item);
                list.UpdateLayout();
                if (list.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem row) return;
                target = row;
            }
            viewer.UpdateLayout();
            if (viewer.Content is Visual content && content.IsAncestorOf(target)
                && double.IsFinite(viewer.ViewportHeight) && viewer.ViewportHeight > 0)
            {
                Rect bounds = target.TransformToAncestor(content).TransformBounds(new Rect(target.RenderSize));
                double offset = target is TextBlock { Parent: Expander }
                    ? bounds.Top - 8
                    : bounds.Top + bounds.Height / 2 - viewer.ViewportHeight / 2;
                viewer.ScrollToVerticalOffset(Math.Clamp(offset, 0, viewer.ScrollableHeight));
            }
            _layer = AdornerLayer.GetAdornerLayer(target);
            if (_layer != null)
            {
                _adorner = new MatchAdorner(target);
                _layer.Add(_adorner);
                if (target is ListBoxItem highlighted) highlighted.DataContextChanged += OnRowRecycled;
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnRowRecycled(object sender, DependencyPropertyChangedEventArgs e) => RemoveAdorner();

    private void RemoveAdorner()
    {
        if (_adorner?.AdornedElement is ListBoxItem row) row.DataContextChanged -= OnRowRecycled;
        if (_adorner != null) _layer?.Remove(_adorner);
        _adorner = null;
        _layer = null;
    }

    private static bool IsCandidate(FrameworkElement element) => (element is Controls.SettingsHotkeyRow or Button { IsTabStop: true } or CheckBox or ToggleButton { IsTabStop: true } or ComboBox or TextBox or PasswordBox)
        || element is TextBlock { FontWeight: var weight, Text.Length: > 0 } && weight >= FontWeights.SemiBold;

    private static string GetSearchText(FrameworkElement element)
    {
        var parts = new List<string>
        {
            AutomationProperties.GetName(element), AutomationProperties.GetHelpText(element),
        };
        if (element is Controls.SettingsHotkeyRow shortcut)
        {
            parts.Add(shortcut.Label);
            parts.Add(shortcut.FieldName);
            if (shortcut.SearchAliasKey is { } key) parts.Add(LocalizationContext.GetService(shortcut)[key]);
            if (shortcut.Hotkey?.HoverText is { Length: > 0 } help)
                parts.Add(AppMessages.Translate(help, LocalizationContext.GetService(shortcut)));
        }
        if (element is ContentControl { Content: string content }) parts.Add(content);
        if (element is TextBlock text) parts.Add(text.Text);
        if (LogicalTreeHelper.GetParent(element) is Expander parentExpander)
        {
            parts.Add(AutomationProperties.GetName(parentExpander));
            parts.Add(AutomationProperties.GetHelpText(parentExpander));
        }
        foreach (var help in Interaction.GetBehaviors(element).OfType<HoverInfoPopupBehavior>()) parts.Add(help.Text ?? string.Empty);
        if (element.Parent is Panel panel)
        {
            foreach (Label label in panel.Children.OfType<Label>())
                if (label.Content is string caption) parts.Add(caption);
            if (LogicalTreeHelper.GetParent(panel) is Controls.HotkeyCaptureBox { Parent: Panel outerPanel })
                foreach (Label label in outerPanel.Children.OfType<Label>())
                    if (label.Content is string caption) parts.Add(caption);
        }
        return string.Join(' ', parts);
    }

    private IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        if (ReferenceEquals(root, searchableList?.List)) yield break;
        if (root is ItemsControl itemsControl and not ComboBox && itemsControl.Items.Count > 0)
        {
            for (int index = 0; index < itemsControl.Items.Count; index++)
            {
                if (itemsControl.ItemContainerGenerator.ContainerFromIndex(index) is not DependencyObject container) continue;
                if (container is UIElement { Visibility: not Visibility.Visible }) continue;
                foreach (var visualChild in VisualDescendants(container)) yield return visualChild;
            }
            yield break;
        }

        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependency) continue;
            if (dependency is UIElement { Visibility: not Visibility.Visible }) continue;
            yield return dependency;
            foreach (var descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            yield return child;
            foreach (var descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private sealed class MatchAdorner(FrameworkElement target) : Adorner(target)
    {
        private Brush? _cachedBrush;
        private Pen? _cachedPen;

        protected override void OnRender(DrawingContext drawingContext)
        {
            var bounds = new Rect(AdornedElement.RenderSize);
            bounds.Inflate(3, 3);
            var brush = target.TryFindResource("AccentTextBrush") as Brush ?? SystemColors.HighlightBrush;
            if (!ReferenceEquals(_cachedBrush, brush) || _cachedPen == null)
            {
                _cachedBrush = brush;
                var pen = new Pen(brush, 2);
                if (pen.CanFreeze) pen.Freeze();
                _cachedPen = pen;
            }
            drawingContext.DrawRoundedRectangle(null, _cachedPen, bounds, 4, 4);
        }

        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
    }
}
