using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AudioPilot.Models;

namespace AudioPilot.Controls;

/// <summary>Only complete selections reach Settings. The add field is local to the picker.</summary>
public partial class SeekStepPicker : UserControl
{
    public static readonly DependencyProperty StepsProperty = DependencyProperty.Register(
        nameof(Steps), typeof(string), typeof(SeekStepPicker),
        new FrameworkPropertyMetadata(MediaSeekStep.DefaultCycle, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, RefreshChoices));

    public static readonly DependencyProperty SavedStepProperty = DependencyProperty.Register(
        nameof(SavedStep), typeof(string), typeof(SeekStepPicker), new PropertyMetadata(null, RefreshChoices));

    public string Steps { get => (string)GetValue(StepsProperty); set => SetValue(StepsProperty, value); }
    public string SavedStep { get => (string)GetValue(SavedStepProperty); set => SetValue(SavedStepProperty, value); }

    private static readonly decimal[] Presets = [1, 5, 10, 15, 30, 60];
    private decimal[] _configured = [];
    private decimal _saved;
    private string? _configuredText;

    public SeekStepPicker()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Custom.IsChecked = false; };
    }

    private static void RefreshChoices(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((SeekStepPicker)sender).RefreshChoices();

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == VisibilityProperty && Choices != null)
            RefreshChoices();
    }

    private void RefreshChoices()
    {
        if (Visibility != Visibility.Visible || Choices == null) return;
        if (!MediaSeekStep.TryParse(NumericDraft.Normalize(SavedStep), out decimal saved, allowDecimalComma: true))
            saved = MediaSeekStep.DefaultSeconds;

        if (_configured.Length != 0 && _configuredText == Steps && _saved == saved) return;
        decimal previous = _saved;
        _saved = saved;
        if (_configured.Length == 0 || _configuredText != Steps)
        {
            _configuredText = Steps;
            _configured = MediaSeekStep.ConfiguredCycle(Steps);
        }
        bool full = _configured.Length >= MediaSeekStep.MaxCycleChoices;
        bool canRemove = _configured.Length > 2 || !_configured.Contains(saved);
        Custom.IsEnabled = !full;
        if (full) Custom.IsChecked = false;

        // Reuse the buttons when toggling common steps so keyboard focus stays put.
        int index = 0;
        foreach (decimal value in Presets.Union(_configured.Append(saved)).Order())
        {
            if (index == Choices.Children.Count - 1)
            {
                var item = new ToggleButton { Margin = new Thickness(0, 0, 5, 6), Padding = new Thickness(9, 4, 9, 4) };
                item.SetResourceReference(StyleProperty, "SettingsRolePillStyle");
                item.Click += ToggleChoice;
                Choices.Children.Insert(index, item);
            }

            var button = (ToggleButton)Choices.Children[index++];
            bool selected = value == saved || _configured.Contains(value);
            if (button.Tag is not decimal old || old != value || (value == saved) != (value == previous))
            {
                button.Tag = value;
                button.Content = (value == saved ? "✓ " : "") + MediaSeekStep.Format(value);
                // A pinned step is active. Keep its text as legible as the other selected steps.
                if (value == saved) button.Opacity = 1;
                else button.ClearValue(OpacityProperty);
            }
            button.IsChecked = selected;
            button.IsEnabled = value != saved && (selected ? canRemove : !full);
        }
        while (index < Choices.Children.Count - 1) Choices.Children.RemoveAt(index);
        AddStep.IsEnabled = CanAdd(out _);
    }

    private void ToggleChoice(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { Tag: decimal value } button) return;
        if (button.IsChecked == true) AddChoice(value);
        else
        {
            // A saved step shown implicitly must not consume a slot or become permanent
            // just because another choice changed. Keep it only to form a two-step pair.
            var remaining = _configured.Where(x => x != value);
            if (_configured.Length == 2) remaining = remaining.Append(_saved).Order();
            SetCurrentValue(StepsProperty, MediaSeekStep.FormatCycle([.. remaining]));
        }
    }

    private void OpenCustom(object sender, RoutedEventArgs args)
    {
        CustomRow.Visibility = Visibility.Visible;
        CustomRow.UpdateLayout();
        Duration.Focus();
    }

    private void CloseCustom(object sender, RoutedEventArgs args)
    {
        Duration.Clear();
        CustomRow.Visibility = Visibility.Collapsed;
    }

    private bool CanAdd(out decimal value) =>
        MediaSeekStep.TryParse(NumericDraft.Normalize(Duration.Text), out value, allowDecimalComma: true) &&
        value != _saved && !_configured.Contains(value) && _configured.Length < MediaSeekStep.MaxCycleChoices;

    private void AddChoice(decimal value) =>
        SetCurrentValue(StepsProperty, MediaSeekStep.FormatCycle([.. _configured.Append(value).Order()]));

    private void DurationChanged(object sender, TextChangedEventArgs args) => AddStep.IsEnabled = CanAdd(out _);

    private void DurationKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Enter or Key.Escape)) return;
        args.Handled = true;
        if (args.Key == Key.Enter) AddCustom(sender, args);
        else
        {
            Custom.IsChecked = false;
            Custom.Focus();
        }
    }

    private void AddCustom(object sender, RoutedEventArgs args)
    {
        if (!CanAdd(out decimal value)) return;
        AddChoice(value);
        Custom.IsChecked = false;
        Choices.Children.OfType<ToggleButton>().FirstOrDefault(item => Equals(item.Tag, value))?.Focus();
    }
}
