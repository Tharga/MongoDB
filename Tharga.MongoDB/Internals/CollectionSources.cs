using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// The sources (this host and the remote agents) that use each collection, keyed by the collection's fingerprint key.
/// One map of small arrays, each replaced whole when it changes and never changed in place: a collection usually has
/// one source, and a dictionary per collection cost about 1 KB, its lock array sized to the core count (#238). A
/// change only lands on the array it read, so a source added while another removes the last one is never lost.
/// </summary>
internal sealed class CollectionSources
{
    private readonly ConcurrentDictionary<string, string[]> _sources = new();

    public int Count => _sources.Count;

    /// <summary>Records that <paramref name="source"/> uses the collection. An empty source name is ignored.</summary>
    public void Add(string key, string source)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(source)) return;

        // Every collection access records its source: an existing name costs one lookup and no allocation.
        if (_sources.TryGetValue(key, out var current) && Array.IndexOf(current, source) >= 0) return;

        _sources.AddOrUpdate(key,
            static (_, s) => [s],
            static (_, existing, s) => Array.IndexOf(existing, s) >= 0 ? existing : [.. existing, s],
            source);
    }

    /// <summary>
    /// Removes one source from a collection. False while another source still uses it; true once none does, whether
    /// this was the last one or the collection had none.
    /// </summary>
    public bool Remove(string key, string source)
    {
        while (true)
        {
            if (!_sources.TryGetValue(key, out var current)) return true;

            var index = Array.IndexOf(current, source);
            if (index < 0) return false;

            if (current.Length == 1)
            {
                if (_sources.TryRemove(new KeyValuePair<string, string[]>(key, current))) return true;
            }
            else if (_sources.TryUpdate(key, Without(current, index), current))
            {
                return false;
            }
        }
    }

    /// <summary>Removes a source from every collection, and returns the collections it was the last source of.</summary>
    public IReadOnlyList<string> RemoveSource(string source)
    {
        var dropped = new List<string>();
        foreach (var (key, sources) in _sources)
        {
            if (Array.IndexOf(sources, source) >= 0 && Remove(key, source)) dropped.Add(key);
        }
        return dropped;
    }

    /// <summary>The sources that use the collection, as a copy.</summary>
    public IReadOnlyCollection<string> Get(string key) => _sources.TryGetValue(key, out var sources) ? (string[])sources.Clone() : [];

    /// <summary>The collections the source uses.</summary>
    public IEnumerable<string> KeysFor(string source) => _sources.Where(x => Array.IndexOf(x.Value, source) >= 0).Select(x => x.Key);

    public void Clear() => _sources.Clear();

    private static string[] Without(string[] sources, int index)
    {
        var result = new string[sources.Length - 1];
        Array.Copy(sources, 0, result, 0, index);
        Array.Copy(sources, index + 1, result, index, sources.Length - index - 1);
        return result;
    }
}
