namespace RiftLive;

// A bounded map: past the entry or byte limit the least recently used entry goes first,
// and entries left unused for longer than `idle` are swept. Keeps long sessions from growing forever.
public sealed class Lru<K, V>(int entries, long bytes, TimeSpan idle) where K : notnull
{
    readonly Dictionary<K, (V Value, long Size, long Used, DateTime Seen)> map = [];
    long total, clock;

    public int Count => map.Count;
    public long Bytes => total;
    public int EntryLimit => entries;
    public long ByteLimit => bytes;

    public bool TryGet(K key, out V value, DateTime? now = null)
    {
        if (map.TryGetValue(key, out var slot))
        {
            value = slot.Value;
            map[key] = slot with { Used = ++clock, Seen = now ?? DateTime.UtcNow };
            return true;
        }
        value = default!;
        return false;
    }

    public void Set(K key, V value, long size = 0, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        Sweep(at);
        if (map.Remove(key, out var old)) total -= old.Size;
        map[key] = (value, size, ++clock, at);
        total += size;
        while (map.Count > entries || bytes > 0 && total > bytes)
        {
            var oldest = map.MinBy(pair => pair.Value.Used);
            if (map.Remove(oldest.Key)) total -= oldest.Value.Size;
        }
    }

    // Drops what nobody touched for `idle`; called before every write, so it needs no timer.
    public void Sweep(DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        foreach (var key in map.Where(pair => at - pair.Value.Seen > idle).Select(pair => pair.Key).ToArray())
            if (map.Remove(key, out var slot)) total -= slot.Size;
    }
}
