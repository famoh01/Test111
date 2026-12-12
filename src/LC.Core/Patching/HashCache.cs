using System.Collections.Concurrent;
using LC.Core.Util;

namespace LC.Core.Patching;

/// <summary>
/// Persistent hash cache, keyed by relative path. Entries are invalidated by size/mtime,
/// so an unchanged 20 GB install costs one metadata sweep instead of a full re-hash.
/// Stored as a small JSON file inside the launcher data directory.
/// </summary>
public sealed class HashCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries;
    private readonly string _path;
    private bool _dirty;

    public HashCache(string path)
    {
        _path = path;
        _entries = Load(path);
    }

    public int Count => _entries.Count;

    public bool TryGet(string relativePath, long size, DateTime lastWriteUtc, out string hash)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(Normalize(relativePath), out var e) &&
                e.Size == size &&
                Math.Abs((e.ModifiedUtc - lastWriteUtc).TotalSeconds) < 2.0 &&
                HashUtil.IsHexSha256(e.Sha256))
            {
                hash = e.Sha256;
                return true;
            }
        }
        hash = string.Empty;
        return false;
    }

    public void Set(string relativePath, long size, DateTime lastWriteUtc, string hash)
    {
        lock (_gate)
        {
            _entries[Normalize(relativePath)] = new CacheEntry { Size = size, ModifiedUtc = lastWriteUtc, Sha256 = hash };
            _dirty = true;
        }
    }

    public void Remove(string relativePath)
    {
        lock (_gate)
        {
            if (_entries.Remove(Normalize(relativePath))) _dirty = true;
        }
    }

    /// <summary>Drops entries that no longer correspond to a file on disk.</summary>
    public int Prune(ISet<string> livePaths)
    {
        lock (_gate)
        {
            var dead = _entries.Keys.Where(k => !livePaths.Contains(k)).ToList();
            foreach (var k in dead) _entries.Remove(k);
            if (dead.Count > 0) _dirty = true;
            return dead.Count;
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            if (!_dirty) return;
            try
            {
                PathUtil.EnsureParentDirectory(_path);
                var doc = new CacheDocument
                {
                    Version = 1,
                    Entries = new Dictionary<string, CacheEntry>(_entries, StringComparer.OrdinalIgnoreCase)
                };
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(doc, Models.JsonSerializerOptionsFactory.Compact));
                FileOps.AtomicReplace(tmp, _path);
                _dirty = false;
            }
            catch
            {
                // cache persistence is best-effort
            }
        }
    }

    private static Dictionary<string, CacheEntry> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
            var doc = System.Text.Json.JsonSerializer.Deserialize<CacheDocument>(File.ReadAllText(path), Models.JsonSerializerOptionsFactory.Compact);
            return doc?.Entries is null
                ? new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, CacheEntry>(doc.Entries, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string Normalize(string p) => p.Replace('\\', '/').TrimStart('/');

    public sealed class CacheEntry
    {
        public long Size { get; set; }
        public DateTime ModifiedUtc { get; set; }
        public string Sha256 { get; set; } = string.Empty;
    }

    public sealed class CacheDocument
    {
        public int Version { get; set; }
        public Dictionary<string, CacheEntry> Entries { get; set; } = new();
    }
}

/// <summary>Thread-safe hash cache wrapper used by concurrent scanners.</summary>
public sealed class ConcurrentHashCache
{
    private readonly ConcurrentDictionary<string, string> _memory = new(StringComparer.OrdinalIgnoreCase);
    public string? Get(string path) => _memory.TryGetValue(path, out var v) ? v : null;
    public void Put(string path, string hash) => _memory[path] = hash;
}
