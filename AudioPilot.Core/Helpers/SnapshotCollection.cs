using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace AudioPilot.Helpers;

/// <summary>Publishes a complete replacement in one WPF-compatible change notification.</summary>
internal class SnapshotCollection<T> : ObservableCollection<T>
{
    internal void Replace(IReadOnlyList<T> snapshot)
    {
        if (ReferenceEquals(this, snapshot)) return;
        CheckReentrancy();
        bool countChanged = Count != snapshot.Count;
        Items.Clear();
        for (int i = 0; i < snapshot.Count; i++) Items.Add(snapshot[i]);
        if (countChanged) OnPropertyChanged(new(nameof(Count)));
        OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}
