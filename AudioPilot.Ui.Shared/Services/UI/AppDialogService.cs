using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Logging;

namespace AudioPilot.Services.UI
{
    internal sealed class AppDialogService : IAppDialogService
    {
        private enum PresenterOperationKind
        {
            UpdateAcknowledgement,
            CloseAbandoned,
        }

        private readonly record struct Caller(long Sequence, TaskCompletionSource<AppDialogResult> Completion);

        private sealed class DialogWorkItem(AppDialogRequest request)
        {
            public AppDialogRequest Request { get; } = request;
            public List<Caller> Callers { get; } = [];
            public long Sequence { get; set; }
            public Presentation? Current { get; set; }
            public bool Finishing { get; set; }
            public bool Abandoned { get; set; }

            public AppDialogRequest BeginPresentation()
            {
                var snapshot = Callers.Count > 1 ? Request with { RepetitionCount = Callers.Count } : Request;
                Current = new(snapshot, Sequence);
                return snapshot;
            }
        }

        // A caller joining a visible dialog is covered only after the presenter accepts
        // its repeat count. Sequence numbers survive individual caller cancellations.
        private sealed class Presentation(AppDialogRequest request, long sequence)
        {
            public AppDialogRequest Request { get; } = request;
            public long ShownThrough { get; set; } = sequence;
            public bool UpdateQueued { get; set; }
            public bool UpdateDeclined { get; set; }
            public TaskCompletionSource? InFlight { get; set; }
        }

        private readonly record struct PresenterOperation(
            PresenterOperationKind Kind,
            DialogWorkItem Item,
            Presentation Presentation);

        private sealed record CallerCancellationState(
            AppDialogService Service,
            DialogWorkItem Item,
            Caller Caller);

        private static IAppDialogPresenter? _defaultPresenterOverrideForTests;

        private readonly Lock _stateLock = new();
        private readonly Queue<DialogWorkItem> _queue = new();
        private readonly Queue<PresenterOperation> _presenterOperations = new();
        private readonly IAppDialogPresenter _presenter;
        private readonly INativeAppDialogFallback _fallback;
        private readonly IAppDialogSoundPlayer _soundPlayer;
        private readonly Func<Dispatcher?> _applicationDispatcherProvider;
        private readonly Func<bool> _isSessionEnding;
        private readonly bool _presenterRunsWithoutApplication;
        private readonly Logger _logger;
        private readonly CancellationTokenSource _shutdownCts = new();
        private DialogWorkItem? _active;
        private TaskCompletionSource<object?>? _pumpCompletion;
        private TaskCompletionSource<object?>? _presenterPumpCompletion;
        private bool _pumpRunning;
        private bool _presenterPumpRunning;
        private bool _disposed;
        private int _soundsEnabled = 1;

        internal AppDialogService(
            Logger? logger = null,
            IAppDialogPresenter? presenter = null,
            INativeAppDialogFallback? fallback = null,
            Func<Dispatcher?>? applicationDispatcherProvider = null,
            IAppDialogSoundPlayer? soundPlayer = null,
            Func<bool>? isSessionEnding = null)
        {
            _logger = logger ?? Logger.Instance;
            _isSessionEnding = isSessionEnding ?? (static () => SessionEndingState.IsEnding);
            IAppDialogPresenter? configuredPresenter = presenter
                ?? Volatile.Read(ref _defaultPresenterOverrideForTests);
            _presenterRunsWithoutApplication = configuredPresenter != null;
            _presenter = configuredPresenter ?? new AppDialogWindowPresenter();
            _fallback = fallback ?? new NativeAppDialogFallback(_logger, () => SoundsEnabled);
            _soundPlayer = soundPlayer ?? new WindowsAppDialogSoundPlayer();
            _applicationDispatcherProvider = applicationDispatcherProvider ?? (static () => Application.Current?.Dispatcher);
        }

        internal static void SetDefaultPresenterForTests(IAppDialogPresenter presenter)
        {
            Volatile.Write(ref _defaultPresenterOverrideForTests, presenter ?? throw new ArgumentNullException(nameof(presenter)));
        }

        public bool SoundsEnabled => Volatile.Read(ref _soundsEnabled) != 0;

        public void SetSoundsEnabled(bool enabled)
        {
            Volatile.Write(ref _soundsEnabled, enabled ? 1 : 0);
        }

        public Task<AppDialogResult> ShowAsync(AppDialogRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(AppDialogResult.Cancelled);
            }

            var completion = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool startPump = false;
            DialogWorkItem item;
            Caller caller;
            TaskCompletionSource<object?>? pumpCompletion = null;
            TaskCompletionSource<object?>? presenterPumpCompletion = null;

            lock (_stateLock)
            {
                if (_disposed)
                {
                    return Task.FromResult(AppDialogResult.Cancelled);
                }

                DialogWorkItem? matching = null;
                if (request.IsAcknowledgement && request.Choices.Count == 0)
                {
                    matching = _active is { Abandoned: false, Finishing: false } && IsSameAcknowledgement(_active.Request, request)
                        ? _active : _queue.FirstOrDefault(pending => IsSameAcknowledgement(pending.Request, request));
                }

                item = matching ?? new DialogWorkItem(request);
                caller = new(++item.Sequence, completion);
                item.Callers.Add(caller);
                if (matching == null) _queue.Enqueue(item);
                else if (item.Current is { UpdateQueued: false, UpdateDeclined: false } presentation)
                {
                    // A burst needs at most one outstanding dispatcher update. Read the
                    // live count at delivery time so queued cancellations are excluded.
                    presentation.UpdateQueued = true;
                    presenterPumpCompletion = EnqueuePresenterOperationLocked(new PresenterOperation(
                        PresenterOperationKind.UpdateAcknowledgement,
                        item,
                        presentation));
                }

                if (!_pumpRunning)
                {
                    _pumpRunning = true;
                    _pumpCompletion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pumpCompletion = _pumpCompletion;
                    startPump = true;
                }
            }

            Task<AppDialogResult> callerTask;
            if (!cancellationToken.CanBeCanceled)
            {
                callerTask = completion.Task;
            }
            else
            {
                CancellationTokenRegistration registration = cancellationToken.Register(
                    static state =>
                    {
                        var cancellation = (CallerCancellationState)state!;
                        cancellation.Service.CancelCaller(cancellation.Item, cancellation.Caller);
                    },
                    new CallerCancellationState(this, item, caller));
                callerTask = AwaitCallerCompletionAsync(completion.Task, registration);
            }

            StartPresenterPumpIfNeeded(presenterPumpCompletion);
            if (startPump)
            {
                StartDialogPump(pumpCompletion!);
            }

            return callerTask;
        }

        public Task<AppDialogResult> ShowInformationAsync(string message, string caption = DialogText.Captions.Information, Window? owner = null, CancellationToken cancellationToken = default)
            => ShowAsync(AppDialogRequest.Acknowledge(message, caption, AppDialogKind.Information, owner), cancellationToken);

        public Task<AppDialogResult> ShowSuccessAsync(string message, string caption = DialogText.Captions.Success, Window? owner = null, CancellationToken cancellationToken = default)
            => ShowAsync(AppDialogRequest.Acknowledge(message, caption, AppDialogKind.Success, owner), cancellationToken);

        public Task<AppDialogResult> ShowWarningAsync(string message, string caption = DialogText.Captions.Warning, Window? owner = null, CancellationToken cancellationToken = default)
            => ShowAsync(AppDialogRequest.Acknowledge(message, caption, AppDialogKind.Warning, owner), cancellationToken);

        public Task<AppDialogResult> ShowErrorAsync(string message, string caption = DialogText.Captions.Error, Window? owner = null, CancellationToken cancellationToken = default)
            => ShowAsync(AppDialogRequest.Acknowledge(message, caption, AppDialogKind.Error, owner, allowCopy: true), cancellationToken);

        public async Task<bool> ConfirmAsync(
            string message,
            string caption,
            AppDialogKind kind,
            string confirmLabel,
            string declineLabel,
            AppDialogActionStyle confirmStyle = AppDialogActionStyle.Primary,
            Window? owner = null,
            CancellationToken cancellationToken = default)
        {
            AppDialogResult result = await ShowAsync(
                AppDialogRequest.Confirm(message, caption, kind, confirmLabel, declineLabel, confirmStyle, owner),
                cancellationToken).ConfigureAwait(false);
            return result == AppDialogResult.Confirmed;
        }

        public async ValueTask DisposeAsync()
        {
            List<DialogWorkItem> pending;
            DialogWorkItem? active;
            Task pumpCompletion;
            Task presenterPumpCompletion;
            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                active = _active;
                pending = [.. _queue];
                _queue.Clear();
                _presenterOperations.Clear();
                pumpCompletion = _pumpCompletion?.Task ?? Task.CompletedTask;
                presenterPumpCompletion = _presenterPumpCompletion?.Task ?? Task.CompletedTask;
            }

            _shutdownCts.Cancel();

            foreach (DialogWorkItem item in pending)
            {
                CompleteCallers(item, AppDialogResult.Cancelled);
            }

            await InvokePresenterSafelyAsync(
                () => _presenter.CloseActive(AppDialogResult.Cancelled),
                "shutdown-close").ConfigureAwait(false);
            if (active != null)
            {
                CompleteCallers(active, AppDialogResult.Cancelled);
            }

            try
            {
                await Task.WhenAll(pumpCompletion, presenterPumpCompletion)
                    .WaitAsync(TimeSpan.FromSeconds(1))
                    .ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                _logger.Warning("AppDialog", "shutdown-drain-timeout", nameof(DisposeAsync), ex);
            }

            _shutdownCts.Dispose();
        }

        private async Task PumpAsync(TaskCompletionSource<object?> completion)
        {
            try
            {
                while (true)
                {
                    DialogWorkItem? item;
                    lock (_stateLock)
                    {
                        if (_disposed || _queue.Count == 0)
                        {
                            _active = null;
                            _pumpRunning = false;
                            return;
                        }

                        item = _queue.Dequeue();
                        _active = item;
                    }

                    long started = Stopwatch.GetTimestamp();
                    AppDialogResult result;
                    string ownership = item.Request.Owner == null ? "automatic" : "explicit";
                    try
                    {
                        result = await PresentAsync(
                            item,
                            kind => TryPlaySound(item, kind)).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        result = AppDialogResult.Cancelled;
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning("AppDialog", "custom-presentation-failed", nameof(PumpAsync), ex);
                        bool shutdownInProgress;
                        lock (_stateLock) shutdownInProgress = _disposed;
                        Dispatcher? currentDispatcher = _applicationDispatcherProvider();
                        if (shutdownInProgress || _isSessionEnding() ||
                            (currentDispatcher != null && (currentDispatcher.HasShutdownStarted || currentDispatcher.HasShutdownFinished)))
                        {
                            result = AppDialogResult.Cancelled;
                        }
                        else
                        {
                            result = ShowFallback(item, ex.GetType().Name);
                        }
                    }

                    int repetitions = await FinishPresentationAsync(item, result).ConfigureAwait(false);
                    double elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    _logger.Info(
                        "AppDialog",
                        () => $"completed | kind={item.Request.Kind} result={result} repetitions={repetitions} owner={ownership} elapsedMs={elapsedMs:0}");
                }
            }
            finally
            {
                completion.TrySetResult(null);
            }
        }

        private async Task<int> FinishPresentationAsync(DialogWorkItem item, AppDialogResult result)
        {
            Task? operation;
            lock (_stateLock)
            {
                item.Finishing = true;
                operation = item.Current?.InFlight?.Task;
            }

            // Never let an in-flight presenter call reach the next window. Dispatcher work
            // that hasn't started yet is rejected by the presentation identity check.
            if (operation != null) await operation.ConfigureAwait(false);
            lock (_stateLock)
            {
                _active = null;
                if (_disposed) result = AppDialogResult.Cancelled;
                long shownThrough = result == AppDialogResult.Acknowledged && item.Current != null
                    ? item.Current.ShownThrough : item.Sequence;
                item.Current = null;
                item.Finishing = false;
                int count = 0;
                while (count < item.Callers.Count && item.Callers[count].Sequence <= shownThrough)
                    item.Callers[count++].Completion.TrySetResult(result);
                item.Callers.RemoveRange(0, count);
                if (item.Callers.Count != 0) _queue.Enqueue(item);
                return count;
            }
        }

        private void StartDialogPump(TaskCompletionSource<object?> completion)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await PumpAsync(completion).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Error(
                        "AppDialog",
                        () => $"dialog-pump-failed | error={ex.GetType().Name}",
                        nameof(StartDialogPump),
                        ex);
                }
            });
        }

        private async Task<AppDialogResult> PresentAsync(
            DialogWorkItem item,
            Action<AppDialogKind> onPresented)
        {
            if (_presenterRunsWithoutApplication)
            {
                return await PresentCurrentAsync().ConfigureAwait(false);
            }

            Dispatcher? dispatcher = _applicationDispatcherProvider();
            if (dispatcher == null)
            {
                return _isSessionEnding()
                    ? AppDialogResult.Cancelled
                    : ShowFallback(item, "dispatcher-unavailable");
            }

            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished || _isSessionEnding())
            {
                return AppDialogResult.Cancelled;
            }

            if (dispatcher.CheckAccess())
            {
                return await PresentCurrentAsync();
            }

            return await dispatcher.InvokeAsync(PresentCurrentAsync).Task.Unwrap();

            Task<AppDialogResult> PresentCurrentAsync()
            {
                AppDialogRequest request;
                CancellationToken cancellationToken;
                lock (_stateLock)
                {
                    if (_disposed || item.Abandoned || !ReferenceEquals(_active, item))
                    {
                        return Task.FromResult(AppDialogResult.Cancelled);
                    }

                    request = item.BeginPresentation();
                    cancellationToken = _shutdownCts.Token;
                }

                return _presenter.PresentAsync(request, cancellationToken, onPresented);
            }
        }

        private void TryPlaySound(DialogWorkItem item, AppDialogKind kind)
        {
            if (!SoundsEnabled)
            {
                return;
            }

            lock (_stateLock)
            {
                if (_disposed || item.Abandoned || !ReferenceEquals(_active, item))
                {
                    return;
                }
            }

            try
            {
                _soundPlayer.Play(kind);
            }
            catch (Exception ex)
            {
                _logger.Warning(
                    "AppDialog",
                    () => $"sound-playback-failed | kind={kind} exceptionType={ex.GetType().Name}");
            }
        }

        private AppDialogResult ShowFallback(DialogWorkItem item, string reason)
        {
            AppDialogRequest request;
            lock (_stateLock)
            {
                if (_disposed || item.Abandoned)
                {
                    return AppDialogResult.Cancelled;
                }

                request = item.BeginPresentation();
                item.Current!.UpdateDeclined = true;
            }

            try
            {
                return _fallback.Show(request, reason);
            }
            catch (Exception ex)
            {
                _logger.Error("AppDialog", () => $"native-fallback-failed | reason={reason}", nameof(ShowFallback), ex);
                return request.SafeCloseResult;
            }
        }

        private TaskCompletionSource<object?>? EnqueuePresenterOperationLocked(PresenterOperation operation)
        {
            _presenterOperations.Enqueue(operation);
            if (_presenterPumpRunning)
            {
                return null;
            }

            _presenterPumpRunning = true;
            _presenterPumpCompletion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _presenterPumpCompletion;
        }

        private void StartPresenterPumpIfNeeded(TaskCompletionSource<object?>? completion)
        {
            if (completion != null)
            {
                _ = PumpPresenterOperationsAsync(completion);
            }
        }

        private async Task PumpPresenterOperationsAsync(TaskCompletionSource<object?> completion)
        {
            try
            {
                while (true)
                {
                    PresenterOperation operation;
                    lock (_stateLock)
                    {
                        if (_disposed || _presenterOperations.Count == 0)
                        {
                            _presenterPumpRunning = false;
                            return;
                        }

                        operation = _presenterOperations.Dequeue();
                    }

                    await InvokePresenterSafelyAsync(() => Deliver(operation),
                        operation.Kind == PresenterOperationKind.UpdateAcknowledgement
                        ? "acknowledgement-update"
                        : "caller-cancel-close").ConfigureAwait(false);
                }
            }
            finally
            {
                completion.TrySetResult(null);
            }
        }

        private void Deliver(PresenterOperation operation)
        {
            var (kind, item, presentation) = operation;
            int count;
            long sequence;
            TaskCompletionSource inFlight;
            lock (_stateLock)
            {
                if (_disposed || item.Finishing || !ReferenceEquals(_active, item)
                    || !ReferenceEquals(item.Current, presentation)) return;
                if (kind == PresenterOperationKind.UpdateAcknowledgement)
                {
                    presentation.UpdateQueued = false;
                    if (item.Abandoned || presentation.UpdateDeclined || item.Callers[^1].Sequence <= presentation.ShownThrough) return;
                }
                else if (!item.Abandoned) return;
                count = item.Callers.Count;
                sequence = item.Sequence;
                presentation.InFlight = inFlight = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            bool accepted = false;
            try
            {
                if (kind == PresenterOperationKind.UpdateAcknowledgement)
                    accepted = _presenter.TryUpdateAcknowledgement(presentation.Request, count);
                else
                    _presenter.CloseActive(AppDialogResult.Cancelled);
            }
            finally
            {
                lock (_stateLock)
                {
                    if (accepted) presentation.ShownThrough = sequence;
                    else presentation.UpdateDeclined = true;
                    presentation.InFlight = null;
                }
                inFlight.TrySetResult();
            }
        }

        private static bool IsSameAcknowledgement(AppDialogRequest left, AppDialogRequest right)
        {
            return left.IsAcknowledgement && left.Choices.Count == 0
                && left.Kind == right.Kind && ReferenceEquals(left.Owner, right.Owner)
                && left.Caption == right.Caption && left.Message == right.Message && left.Summary == right.Summary
                && left.AutomationHelpText == right.AutomationHelpText && left.AllowCopy == right.AllowCopy
                && left.Actions[0] == right.Actions[0] && left.MessagePresentation == right.MessagePresentation
                && SameResource(left.MessageResource, right.MessageResource)
                && SameResource(left.CaptionResource, right.CaptionResource)
                && SameResource(left.SummaryResource, right.SummaryResource);

            static bool SameResource(LocalizedText? a, LocalizedText? b) => ReferenceEquals(a, b)
                || (a != null && b != null && a.Key == b.Key && a.Arguments.SequenceEqual(b.Arguments));
        }

        private void CancelCaller(
            DialogWorkItem item,
            Caller caller)
        {
            TaskCompletionSource<object?>? presenterPumpCompletion = null;
            bool removed;
            lock (_stateLock)
            {
                removed = item.Callers.Remove(caller);
                if (removed && item.Callers.Count == 0 && !_disposed)
                {
                    item.Abandoned = true;
                    if (ReferenceEquals(_active, item))
                    {
                        if (!item.Finishing && item.Current is { } presentation)
                            presenterPumpCompletion = EnqueuePresenterOperationLocked(new PresenterOperation(
                                PresenterOperationKind.CloseAbandoned, item, presentation));
                    }
                    else
                    {
                        RemoveQueuedItemLocked(item);
                    }
                }
            }

            if (!removed)
            {
                return;
            }

            caller.Completion.TrySetResult(AppDialogResult.Cancelled);
            StartPresenterPumpIfNeeded(presenterPumpCompletion);
        }

        private void RemoveQueuedItemLocked(DialogWorkItem target)
        {
            int count = _queue.Count;
            for (int index = 0; index < count; index++)
            {
                DialogWorkItem item = _queue.Dequeue();
                if (!ReferenceEquals(item, target))
                {
                    _queue.Enqueue(item);
                }
            }
        }

        private void CompleteCallers(DialogWorkItem item, AppDialogResult result)
        {
            Caller[] callers;
            lock (_stateLock)
            {
                callers = [.. item.Callers];
                item.Callers.Clear();
            }

            foreach (Caller caller in callers)
            {
                caller.Completion.TrySetResult(result);
            }
        }

        private static async Task<AppDialogResult> AwaitCallerCompletionAsync(
            Task<AppDialogResult> completion,
            CancellationTokenRegistration registration)
        {
            try
            {
                return await completion.ConfigureAwait(false);
            }
            finally
            {
                registration.Dispose();
            }
        }

        private async Task InvokePresenterAsync(Action action)
        {
            if (_presenterRunsWithoutApplication)
            {
                action();
                return;
            }

            Dispatcher? dispatcher = _applicationDispatcherProvider();
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return;
            }

            if (dispatcher.CheckAccess())
            {
                action();
                return;
            }

            await dispatcher.InvokeAsync(action);
        }

        private async Task InvokePresenterSafelyAsync(Action action, string operation)
        {
            try
            {
                await InvokePresenterAsync(action).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warning(
                    "AppDialog",
                    () => $"presenter-operation-failed | operation={operation} error={ex.GetType().Name}",
                    nameof(InvokePresenterSafelyAsync),
                    ex);
            }
        }
    }
}
