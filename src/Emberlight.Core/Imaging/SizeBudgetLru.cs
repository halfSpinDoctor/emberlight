namespace Emberlight.Core;

/// <summary>Keeps track of what a size-limited cache holds (key and byte size, least recently used first) and says what to
/// throw out when it is over its limit. The cache itself (files on disk) lives elsewhere; this is only the bookkeeping.
/// Not thread-safe: the owner locks.</summary>
public sealed class SizeBudgetLru
{
    private readonly LinkedList<string> _order = new();   // first = least recently used
    private readonly Dictionary<string, (LinkedListNode<string> Node, long Size)> _items;

    public SizeBudgetLru(long limitBytes, IEqualityComparer<string>? comparer = null)
    {
        LimitBytes = limitBytes;
        _items = new(comparer);
    }

    public long LimitBytes { get; }
    public long TotalBytes { get; private set; }
    public int Count => _items.Count;
    public bool Contains(string key) => _items.ContainsKey(key);

    /// <summary>Marks <paramref name="key"/> as just used.</summary>
    public void Touch(string key)
    {
        if (!_items.TryGetValue(key, out var e)) return;
        _order.Remove(e.Node);
        _order.AddLast(e.Node);
    }

    /// <summary>Adds (or replaces) an entry as the most recently used, then returns the keys that no longer fit, oldest first,
    /// already removed from the books. The entry just added is never among them (a single entry bigger than the
    /// limit is still kept, so the picture just upscaled can be shown).</summary>
    public List<string> Add(string key, long size)
    {
        Remove(key);
        _items[key] = (_order.AddLast(key), size);
        TotalBytes += size;
        var evicted = new List<string>();
        while (TotalBytes > LimitBytes && _order.First is { } oldest && oldest.Value != key)
        {
            evicted.Add(oldest.Value);
            Remove(oldest.Value);
        }
        return evicted;
    }

    public bool Remove(string key)
    {
        if (!_items.Remove(key, out var e)) return false;
        _order.Remove(e.Node);
        TotalBytes -= e.Size;
        return true;
    }
}
