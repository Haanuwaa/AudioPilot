using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AudioPilot.Localization;

namespace AudioPilot
{
    public partial class AppDialogWindow : Window
    {
        private static readonly Geometry InformationIcon = Geometry.Parse("M10,1 A9,9 0 1 1 9.99,1 Z M9,5 H11 V7 H9 Z M9,9 H11 V15 H9 Z");
        private static readonly Geometry SuccessIcon = Geometry.Parse("M2,10 L7,15 L18,4 L16,2 L7,11 L4,8 Z");
        private static readonly Geometry WarningIcon = Geometry.Parse("M10,1 L19,18 H1 Z M9,7 H11 V12 H9 Z M9,14 H11 V16 H9 Z");
        private static readonly Geometry ErrorIcon = Geometry.Parse("M10,1 A9,9 0 1 1 9.99,1 Z M5.8,7.2 L7.2,5.8 L10,8.6 L12.8,5.8 L14.2,7.2 L11.4,10 L14.2,12.8 L12.8,14.2 L10,11.4 L7.2,14.2 L5.8,12.8 L8.6,10 Z");
        private static readonly Geometry QuestionIcon = Geometry.Parse("M10,1 A9,9 0 1 1 9.99,1 Z M9,12.5 V11.2 C9,9.6 11.2,9.2 11.2,7.8 C11.2,7.0 10.6,6.5 9.9,6.5 C9.1,6.5 8.5,7.0 8.4,7.8 H6.6 C6.7,6.0 8.1,4.8 10.0,4.8 C11.9,4.8 13.1,6.0 13.1,7.7 C13.1,9.7 11.0,10.2 11.0,11.4 V12.5 Z M9,14 H11 V16 H9 Z");

        private bool _allowClose;
        private bool _updatingChoices;
        private IInputElement? _previousFocus;
        private readonly LocalizationService _localization;

        internal AppDialogWindow(AppDialogRequest request, LocalizationService? localization = null)
        {
            Request = request ?? throw new ArgumentNullException(nameof(request));
            _localization = localization ?? (request.Owner is { } owner ? LocalizationContext.GetService(owner) : LocalizationService.Default);
            Result = request.SafeCloseResult;
            WindowThemeResolver.EnsureApplicationThemeLoaded(request.Owner);
            InitializeComponent();
            BackgroundFocusResetHelper.Attach(this);
            LocalizationContext.SetService(this, _localization);
            ApplyRequest(request, request.RepetitionCount);
            PropertyChangedEventManager.AddHandler(_localization, OnLanguageChanged, nameof(LocalizationService.Revision));
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        internal AppDialogRequest Request { get; }
        internal AppDialogResult Result { get; private set; }
        internal event Action<AppDialogResult>? Completed;

        internal bool TryUpdateRepetitionCount(int repetitionCount)
        {
            if (!Dispatcher.CheckAccess() || _allowClose || !IsVisible || !Request.IsAcknowledgement) return false;
            // Keep the existing buttons, keyboard focus, selection and scroll position intact.
            SetRepetitionCount(repetitionCount);
            RaiseLiveRegionChanged(RepeatText);
            return true;
        }

        internal void Complete(AppDialogResult result)
        {
            if (!Dispatcher.CheckAccess())
            {
                QueueDispatcherUpdate(() => Complete(result));
                return;
            }

            if (_allowClose)
            {
                return;
            }

            Result = result;
            _allowClose = true;
            Completed?.Invoke(result);
            Close();
        }

        private void QueueDispatcherUpdate(Action update)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            try
            {
                _ = ObserveDispatcherUpdateAsync(Dispatcher.InvokeAsync(update).Task);
            }
            catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
            }
        }

        private static async Task ObserveDispatcherUpdateAsync(Task dispatcherTask)
        {
            try
            {
                await dispatcherTask;
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (Exception ex)
            {
                try
                {
                    Logging.Logger.Instance.Warning(
                        "AppDialogWindow",
                        () => $"dialog-dispatch-update-failed | exceptionType={ex.GetType().Name}");
                }
                catch (Exception)
                {
                }
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_allowClose)
            {
                Result = Request.SafeCloseResult;
                _allowClose = true;
                Completed?.Invoke(Result);
            }

            base.OnClosing(e);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Complete(Request.SafeCloseResult);
                return;
            }

            base.OnPreviewKeyDown(e);
        }

        private void ApplyRequest(AppDialogRequest request, int repetitionCount)
        {
            request = request.Localize(_localization);
            Title = request.Caption;
            CaptionText.Text = request.Caption;
            SummaryText.Text = request.Summary;
            SummaryText.Visibility = string.IsNullOrWhiteSpace(request.Summary) ? Visibility.Collapsed : Visibility.Visible;
            if (!string.Equals(MessageText.Text, request.Message, StringComparison.Ordinal))
            {
                MessageText.Text = request.Message;
                MessageText.CaretIndex = 0;
                MessageText.ScrollToHome();
            }
            AutomationProperties.SetName(this, _localization.Format(new("Dialog_AccessibleName", _localization.FormatValue(request.Kind), request.Caption)));
            AutomationProperties.SetName(MessageText, request.Message);
            AutomationProperties.SetHelpText(MessageText, request.AutomationHelpText ?? string.Empty);
            KindIcon.Data = GetIcon(request.Kind);
            KindIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, GetKindBrushKey(request.Kind));
            CopyButton.Visibility = request.AllowCopy ? Visibility.Visible : Visibility.Collapsed;
            CopyStatusText.Visibility = Visibility.Collapsed;
            SetRepetitionCount(repetitionCount);
            BuildActions(request.Actions);
            if (request.Choices.Count > 0) BuildChoices(request.Choices);
        }

        private void SetRepetitionCount(int repetitionCount)
        {
            LocalizationContext.SetText(RepeatText, TextBlock.TextProperty, new("Dialog_RepeatCount", repetitionCount));
            RepeatText.Visibility = repetitionCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildChoices(IReadOnlyList<AppDialogChoice> choices)
        {
            Width = 580;
            SummaryText.MaxHeight = Math.Ceiling(2 * SummaryText.FontFamily.LineSpacing * SummaryText.FontSize);
            SummaryText.TextTrimming = TextTrimming.CharacterEllipsis;
            SummaryText.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = SummaryText });
            SummaryText.SetBinding(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = SummaryText });
            SummaryText.Focusable = true;
            ToolTipService.SetShowsToolTipOnKeyboardFocus(SummaryText, true);
            SizeChanged += OnChoiceDialogSizeChanged;
            SummaryText.SizeChanged += OnChoiceDialogSizeChanged;
            // A refreshed preview can leave just one unapproved group. Keep it selectable.
            if (choices.Count == 1 && choices[0].InitiallySelected) return;
            ChoicesContainer.Visibility = Visibility.Visible;
            ChoicesContainer.IsExpanded = choices.Any(choice => !choice.InitiallySelected);
            SelectAllChoices.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ChoiceScroller.MaxHeight = 188;
            ChoicesPanel.Children.Clear();
            foreach (AppDialogChoice choice in choices)
            {
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var check = new CheckBox
                {
                    Tag = choice,
                    Content = label,
                    IsChecked = choice.InitiallySelected,
                    Margin = new Thickness(0, 1, 6, 1),
                };
                ChoicesPanel.Children.Add(check);
                LocalizationContext.SetText(label, TextBlock.TextProperty, choice.Label);
                LocalizationContext.SetText(check, AutomationProperties.NameProperty, choice.Label);
                // Keyboard and automation toggles can change the state without raising Click.
                check.Checked += Choice_Changed;
                check.Unchecked += Choice_Changed;
            }
            UpdateSelection();
        }

        private void SelectAllChoices_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingChoices) return;
            _updatingChoices = true;
            try
            {
                foreach (var check in ChoicesPanel.Children.OfType<CheckBox>())
                    check.IsChecked = SelectAllChoices.IsChecked;
            }
            finally { _updatingChoices = false; }
            UpdateSelection();
        }

        private void Choice_Changed(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox { Tag: AppDialogChoice choice } check)
            {
                choice.SetSelected(check.IsChecked == true);
                if (!_updatingChoices) UpdateSelection();
            }
        }

        private void UpdateChoiceStatus(int selected, int total) =>
            ChoiceStatus.Text = selected == total && total > 1
                ? _localization.FormatKey("Import_AllGroupsSelected", total)
                : _localization.FormatKey("Import_GroupsSelected", selected, total);

        private void UpdateSelection()
        {
            int total = ChoicesPanel.Children.Count;
            int selected = ChoicesPanel.Children.OfType<CheckBox>().Count(check => check.IsChecked == true);
            UpdateChoiceStatus(selected, total);
            _updatingChoices = true;
            try { SelectAllChoices.IsChecked = selected == total; }
            finally { _updatingChoices = false; }
            foreach (Button button in ActionsPanel.Children.OfType<Button>())
                if (button.Tag is AppDialogResult.Confirmed) button.IsEnabled = selected > 0;
            if (Request.MessagePresentation == null) return;
            string message = Request.MessagePresentation(_localization);
            if (message == MessageText.Text) return;
            // Keep the actions still while editing, even when clearing a long preview.
            if (IsLoaded && ChoicesContainer.IsExpanded)
                MinHeight = Math.Min(ActualHeight, MaxHeight);
            MessageText.Text = message;
            MessageText.ScrollToHome();
            AutomationProperties.SetName(MessageText, message);
            RaiseLiveRegionChanged(MessageText);
        }

        private void BuildActions(IEnumerable<AppDialogAction> actions)
        {
            ActionsPanel.Children.Clear();
            foreach (AppDialogAction action in actions)
            {
                var button = new Button
                {
                    Content = action.Label,
                    IsDefault = action.IsDefault,
                    IsCancel = false,
                    Tag = action.Result,
                    Style = (Style)FindResource(action.Style switch
                    {
                        AppDialogActionStyle.Primary => "DialogPrimaryButtonStyle",
                        AppDialogActionStyle.Destructive => "DialogDestructiveButtonStyle",
                        _ => "DialogActionButtonStyle",
                    }),
                };
                AutomationProperties.SetName(button, action.Label.Replace("_", string.Empty, StringComparison.Ordinal));
                button.Click += ActionButton_Click;
                ActionsPanel.Children.Add(button);
            }
        }

        private void ChoicesContainer_Collapsed(object sender, RoutedEventArgs e) =>
            ClearValue(MinHeightProperty);

        private void OnChoiceDialogSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender == this && IsLoaded && e.NewSize.Height > e.PreviousSize.Height)
                DialogWindowHelper.TryFitToWorkArea(this, Owner, center: false);

            // Once the choices reach their minimum height, a wrapped group count can squeeze
            // the preview to zero. Keep the full file name available through its tooltip.
            bool compact = MaxHeight < 400;
            DialogLayout.Margin = compact ? new Thickness(12, 6, 12, 6) : new Thickness(18);
            ActionSeparator.Margin = compact ? new Thickness(0, 4, 0, 4) : new Thickness(0, 16, 0, 12);
            ChoicesContainer.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(0, 10, 0, 4);
            SummaryText.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
            // Reserve room for the title, actions and preview. At 720p and 200% scaling
            // a single scrollable row may be all that fits alongside the preview.
            double chromeAndPreview = compact ? 272 : 356;
            ChoiceScroller.MaxHeight = Math.Clamp(MaxHeight - SummaryText.ActualHeight - chromeAndPreview, compact ? 28 : 48, 188);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _previousFocus = Owner == null ? null : FocusManager.GetFocusedElement(Owner);
            FocusDefaultAction();
            MessageText.ScrollToHome();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            PropertyChangedEventManager.RemoveHandler(_localization, OnLanguageChanged, nameof(LocalizationService.Revision));
            if (_previousFocus is UIElement element && element.IsVisible && element.IsEnabled)
            {
                _ = element.Focus();
            }
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_allowClose || Dispatcher.HasShutdownStarted) return;
            if (!Dispatcher.CheckAccess()) { QueueDispatcherUpdate(() => OnLanguageChanged(sender, e)); return; }
            AppDialogRequest localized = Request.Localize(_localization);
            if (ChoicesContainer.Visibility == Visibility.Visible)
                UpdateChoiceStatus(ChoicesPanel.Children.OfType<CheckBox>().Count(check => check.IsChecked == true), ChoicesPanel.Children.Count);
            Title = CaptionText.Text = localized.Caption;
            SummaryText.Text = localized.Summary;
            SummaryText.Visibility = string.IsNullOrWhiteSpace(localized.Summary) ? Visibility.Collapsed : Visibility.Visible;
            int start = MessageText.SelectionStart;
            int length = MessageText.SelectionLength;
            double vertical = MessageText.VerticalOffset;
            double horizontal = MessageText.HorizontalOffset;
            if (MessageText.Text != localized.Message)
            {
                MessageText.Text = localized.Message;
                MessageText.Select(Math.Min(start, MessageText.Text.Length), Math.Min(length, Math.Max(0, MessageText.Text.Length - start)));
                MessageText.ScrollToVerticalOffset(vertical);
                MessageText.ScrollToHorizontalOffset(horizontal);
            }
            AutomationProperties.SetName(this, _localization.Format(new("Dialog_AccessibleName", _localization.FormatValue(localized.Kind), localized.Caption)));
            AutomationProperties.SetName(MessageText, localized.Message);
            AutomationProperties.SetHelpText(MessageText, localized.AutomationHelpText ?? string.Empty);
            foreach (Button button in ActionsPanel.Children.OfType<Button>())
            {
                AppDialogAction action = localized.Actions.Single(action => Equals(action.Result, button.Tag));
                button.Content = action.Label;
                AutomationProperties.SetName(button, action.Label.Replace("_", string.Empty, StringComparison.Ordinal));
            }
        }

        private void ActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: AppDialogResult result })
            {
                Complete(result);
            }
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(Request.Localize(_localization).FullMessage);
                LocalizationContext.SetText(CopyStatusText, TextBlock.TextProperty, new("Dialog_Copied"));
                CopyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DialogSuccessBrush");
            }
            catch (Exception)
            {
                LocalizationContext.SetText(CopyStatusText, TextBlock.TextProperty, new("Dialog_CopyFailed"));
                CopyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DialogErrorBrush");
            }

            CopyStatusText.Visibility = Visibility.Visible;
            RaiseLiveRegionChanged(CopyStatusText);
        }

        private void FocusDefaultAction()
        {
            Button? defaultButton = ActionsPanel.Children.OfType<Button>().FirstOrDefault(static button => button.IsDefault);
            _ = defaultButton?.Focus();
        }

        private static void RaiseLiveRegionChanged(UIElement element)
        {
            UIElementAutomationPeer? peer = (UIElementAutomationPeer?)(UIElementAutomationPeer.FromElement(element)
                ?? UIElementAutomationPeer.CreatePeerForElement(element));
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        internal static Geometry GetIcon(AppDialogKind kind) => kind switch
        {
            AppDialogKind.Success => SuccessIcon,
            AppDialogKind.Warning => WarningIcon,
            AppDialogKind.Error => ErrorIcon,
            AppDialogKind.Question => QuestionIcon,
            _ => InformationIcon,
        };

        internal static string GetKindBrushKey(AppDialogKind kind) => kind switch
        {
            AppDialogKind.Success => "DialogSuccessBrush",
            AppDialogKind.Warning => "DialogWarningBrush",
            AppDialogKind.Error => "DialogErrorBrush",
            AppDialogKind.Question => "DialogQuestionBrush",
            _ => "DialogInformationBrush",
        };
    }
}
