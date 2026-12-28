using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace RenoiseXrnsManager.Views;

/// <summary>List that is changed step by step for small differences and in one go for large ones.</summary>
public sealed class BulkList<T> : ObservableCollection<T> where T : class
{
    private const int MaxSteps = 30;

    public void Sync(IReadOnlyList<T> target)
    {
        if (Count == target.Count && this.SequenceEqual(target)) return;
        var wanted = target.ToHashSet();
        var stale = this.Count(item => !wanted.Contains(item));
        var steps = stale + Math.Abs(target.Count - (Count - stale));
        if (steps <= MaxSteps)
        {
            for (var i = Count - 1; i >= 0; i--)
                if (!wanted.Contains(this[i])) RemoveAt(i);
            var moves = 0;
            var i2 = 0;
            for (; i2 < target.Count && moves <= MaxSteps; i2++)
            {
                if (i2 < Count && Equals(this[i2], target[i2])) continue;
                moves++;
                var index = IndexOf(target[i2]);
                if (index < 0) Insert(i2, target[i2]);
                else Move(index, i2);
            }
            if (i2 == target.Count && Count == target.Count) return;
        }
        Items.Clear();
        foreach (var item in target) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([System.Runtime.CompilerServices.CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}
