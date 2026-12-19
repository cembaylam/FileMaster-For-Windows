using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace FileMaster.Models;

/// <summary>An ObservableCollection whose whole content can be swapped with one Reset notification. The ListView keeps and
/// recycles its row containers on a Reset; a new ItemsSource would throw them all away and build new ones (filtering a
/// 5,000-item folder went from ~90 ms to a few ms per keystroke this way).</summary>
public sealed class RangeCollection<T> : ObservableCollection<T>
{
    public RangeCollection() { }
    public RangeCollection(IEnumerable<T> items) : base(items) { }

    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
