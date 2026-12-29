using System.ComponentModel;
using System.Windows.Input;
using AudioPilot.Logging;

namespace AudioPilot.Helpers
{
    public class RelayCommand : ICommand, IDisposable
    {
        private readonly Action<object?>? _execute;
        private readonly Func<Task>? _executeAsync;
        private readonly Func<object?, Task>? _executeAsyncWithParameter;
        private readonly Func<object?, bool>? _canExecute;
        private readonly Action<Exception>? _exceptionHandler;
        private Dictionary<INotifyPropertyChanged, HashSet<string>?>? _observedSources;
        private readonly Lock _lock = new();
        private int _isExecuting;

        internal Task LastExecutionTaskForTests { get; private set; } = Task.CompletedTask;

        public RelayCommand(Action execute)
            : this(_ => execute(), _ => true) { }

        public RelayCommand(Action execute, Func<bool> canExecute)
            : this(_ => execute(), _ => canExecute()) { }

        public RelayCommand(Func<Task> executeAsync, Action<Exception>? exceptionHandler = null)
            : this(executeAsync, static () => true, exceptionHandler)
        {
        }

        public RelayCommand(
            Func<Task> executeAsync,
            Func<bool> canExecute,
            Action<Exception>? exceptionHandler = null)
        {
            _executeAsync = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
            ArgumentNullException.ThrowIfNull(canExecute);
            _canExecute = _ => canExecute();
            _exceptionHandler = exceptionHandler;
        }

        public RelayCommand(
            Func<object?, Task> executeAsync,
            Func<object?, bool>? canExecute = null,
            Action<Exception>? exceptionHandler = null)
        {
            _executeAsyncWithParameter = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
            _canExecute = canExecute;
            _exceptionHandler = exceptionHandler;
        }

        public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
            : this(execute, canExecute, null) { }

        public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute, INotifyPropertyChanged? observedSource)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;

            if (observedSource != null)
            {
                _observedSources = new Dictionary<INotifyPropertyChanged, HashSet<string>?>
                {
                    [observedSource] = null,
                };
                observedSource.PropertyChanged += OnObservedPropertyChanged;
            }
        }

        public bool CanExecute(object? parameter)
        {
            return Volatile.Read(ref _isExecuting) == 0 &&
                (_canExecute?.Invoke(parameter) ?? true);
        }

        public void Execute(object? parameter)
        {
            if (_executeAsync == null && _executeAsyncWithParameter == null)
            {
                _execute!(parameter);
                return;
            }

            if ((_canExecute?.Invoke(parameter) ?? true) == false ||
                Interlocked.CompareExchange(ref _isExecuting, 1, 0) != 0)
            {
                return;
            }

            LastExecutionTaskForTests = ExecuteAsyncCore(parameter);
        }

        private async Task ExecuteAsyncCore(object? parameter)
        {
            try
            {
                RaiseCanExecuteChanged();
                if (_executeAsyncWithParameter != null)
                {
                    await _executeAsyncWithParameter(parameter);
                }
                else
                {
                    await _executeAsync!();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ReportAsyncFailure(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _isExecuting, 0);
                try
                {
                    RaiseCanExecuteChanged();
                }
                catch (Exception ex)
                {
                    ReportAsyncFailure(ex);
                }
            }
        }

        private void ReportAsyncFailure(Exception exception)
        {
            try
            {
                if (_exceptionHandler != null)
                {
                    _exceptionHandler(exception);
                }
                else
                {
                    Logger.Instance.Error("RelayCommand", "Asynchronous command failed", nameof(ExecuteAsyncCore), exception);
                }
            }
            catch (Exception reportingException)
            {
                LifecycleFallbackDiagnostics.Write("RelayCommand", "Failed to report asynchronous command failure", nameof(ExecuteAsyncCore), exception, reportingException);
            }
        }

        private EventHandler? _canExecuteChanged;

        public event EventHandler? CanExecuteChanged
        {
            add
            {
                lock (_lock)
                {
                    _canExecuteChanged += value;
                }
            }
            remove
            {
                lock (_lock)
                {
                    _canExecuteChanged -= value;
                }
            }
        }

        private void OnObservedPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is INotifyPropertyChanged source && !string.IsNullOrEmpty(e.PropertyName))
            {
                lock (_lock)
                {
                    if (_observedSources != null
                        && _observedSources.TryGetValue(source, out HashSet<string>? watchedProperties)
                        && watchedProperties != null
                        && !watchedProperties.Contains(e.PropertyName))
                    {
                        return;
                    }
                }
            }

            RaiseCanExecuteChanged();
        }

        public void RaiseCanExecuteChanged()
        {
            EventHandler? handler;
            lock (_lock)
            {
                handler = _canExecuteChanged;
            }
            handler?.Invoke(this, EventArgs.Empty);
        }

        public void AddObservedSource(INotifyPropertyChanged source)
        {
            bool subscribe = false;
            bool notify = false;
            lock (_lock)
            {
                _observedSources ??= [];
                if (_observedSources.TryGetValue(source, out HashSet<string>? existing))
                {
                    if (existing != null)
                    {
                        _observedSources[source] = null;
                        notify = true;
                    }
                }
                else
                {
                    _observedSources[source] = null;
                    subscribe = true;
                    notify = true;
                }
            }

            if (subscribe) source.PropertyChanged += OnObservedPropertyChanged;
            if (notify) RaiseCanExecuteChanged();
        }

        public void AddObservedSource(INotifyPropertyChanged source, params string[] propertyNames)
        {
            HashSet<string>? watched = null;
            if (propertyNames is { Length: > 0 })
            {
                foreach (string propertyName in propertyNames)
                {
                    if (!string.IsNullOrEmpty(propertyName))
                    {
                        (watched ??= new HashSet<string>(propertyNames.Length, StringComparer.Ordinal)).Add(propertyName);
                    }
                }
            }

            if (watched == null)
            {
                AddObservedSource(source);
                return;
            }

            bool subscribe = false;
            bool notify = false;
            lock (_lock)
            {
                _observedSources ??= [];
                if (_observedSources.TryGetValue(source, out HashSet<string>? existing))
                {
                    if (existing != null)
                    {
                        foreach (string propertyName in watched)
                        {
                            notify |= existing.Add(propertyName);
                        }
                    }
                }
                else
                {
                    _observedSources[source] = watched;
                    subscribe = true;
                    notify = true;
                }
            }

            if (subscribe) source.PropertyChanged += OnObservedPropertyChanged;
            if (notify) RaiseCanExecuteChanged();
        }

        public void RemoveObservedSource(INotifyPropertyChanged source)
        {
            bool removed;
            lock (_lock)
            {
                removed = _observedSources != null && _observedSources.Remove(source);
            }

            if (removed)
            {
                source.PropertyChanged -= OnObservedPropertyChanged;
            }
        }

        public void Dispose()
        {
            INotifyPropertyChanged[]? sourcesToDetach = null;
            lock (_lock)
            {
                if (_observedSources != null)
                {
                    sourcesToDetach = [.. _observedSources.Keys];
                    _observedSources.Clear();
                    _observedSources = null;
                }
            }

            if (sourcesToDetach != null)
            {
                foreach (INotifyPropertyChanged source in sourcesToDetach)
                {
                    source.PropertyChanged -= OnObservedPropertyChanged;
                }
            }

            GC.SuppressFinalize(this);
        }
    }
}
