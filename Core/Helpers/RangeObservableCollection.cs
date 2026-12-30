using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace NothingExplorer.Core.Helpers;

/// <summary>
/// High-performance ObservableCollection supporting single-event bulk replacement (ReplaceAll)
/// so loading 10,000+ items or switching cached directories fires 1 Reset instead of 10,000 Add events.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();

        if (items is ICollection<T> col && Items is List<T> backingList)
        {
            if (backingList.Capacity < col.Count)
            {
                backingList.Capacity = col.Count;
            }
        }

        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void AddRange(IEnumerable<T> items)
    {
        CheckReentrancy();
        bool added = false;
        foreach (var item in items)
        {
            Items.Add(item);
            added = true;
        }

        if (added)
        {
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
