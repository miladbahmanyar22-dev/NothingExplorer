namespace NothingExplorer.Core.Cache;

/// <summary>
/// Thread-safe O(1) Least Recently Used (LRU) cache used for directory snapshots
/// and decoded shell icons so Back/Forward navigation completes in under 10ms.
/// </summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly IEqualityComparer<TKey> _comparer;
    private readonly Dictionary<TKey, LinkedListNode<CacheEntry>> _map;
    private readonly LinkedList<CacheEntry> _lruList = new();
    private readonly object _syncRoot = new();

    private sealed class CacheEntry(TKey key, TValue value)
    {
        public TKey Key { get; } = key;
        public TValue Value { get; set; } = value;
    }

    public LruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
        }

        _capacity = capacity;
        _comparer = comparer ?? EqualityComparer<TKey>.Default;
        _map = new Dictionary<TKey, LinkedListNode<CacheEntry>>(capacity, _comparer);
    }

    public int Count
    {
        get
        {
            lock (_syncRoot)
            {
                return _map.Count;
            }
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_syncRoot)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        lock (_syncRoot)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                existing.Value.Value = value;
                _lruList.Remove(existing);
                _lruList.AddFirst(existing);
                return;
            }

            if (_map.Count >= _capacity && _lruList.Last is { } oldest)
            {
                _lruList.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, value));
            _lruList.AddFirst(node);
            _map[key] = node;
        }
    }

    public bool Remove(TKey key)
    {
        lock (_syncRoot)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lruList.Remove(node);
                _map.Remove(key);
                return true;
            }

            return false;
        }
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            _lruList.Clear();
            _map.Clear();
        }
    }
}
