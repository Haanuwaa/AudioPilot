using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.ViewModels;

namespace AudioPilot.Controls;

/// <summary>Search a private list in the existing dropdown. Filtering the shared view would clear
/// the selected zone and could commit a different schedule before the user chooses a result.</summary>
public sealed class TimeZoneComboBox : ComboBox
{
    private TimeZoneSearch? _search;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _search = null;
    }

    protected override void OnDropDownOpened(EventArgs e)
    {
        // Most Settings visits never open this list. Only build the search UI on demand.
        if (_search == null && GetTemplateChild("DropDown") is Border { Child: ScrollViewer list } border)
        {
            border.Child = null;
            _search = new TimeZoneSearch(this, list);
            border.Child = _search;
        }
        base.OnDropDownOpened(e);
        // ComboBox focuses its selected item at input priority after opening.
        Dispatcher.InvokeAsync(() =>
        {
            if (IsDropDownOpen && IsLoaded) _search?.Query.Focus();
        }, DispatcherPriority.ContextIdle);
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        // ComboBox's default prefix matching commits the first match even while closed.
        if (IsLoaded && IsEnabled && e.OriginalSource is not TextBox &&
            !string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
        {
            e.Handled = true;
            SetCurrentValue(IsDropDownOpenProperty, true);
            if (_search != null && IsDropDownOpen)
            {
                _search.Query.AppendText(e.Text);
                _search.Query.CaretIndex = _search.Query.Text.Length;
            }
            return;
        }
        base.OnTextInput(e);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // Popup.Closed can arrive after an immediate reopen. Reset at the actual change instead.
        if (e.Property == IsDropDownOpenProperty && !IsDropDownOpen) _search?.Query.Clear();
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        if (IsDropDownOpen && _search?.Query.Text.Length > 0) _search.Filter();
    }

    internal static bool Matches(ScheduleTimeZoneOption zone, string display, string query)
    {
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;
        return CultureInfo.CurrentCulture.CompareInfo.IndexOf(display, query, options) >= 0 ||
            zone.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
