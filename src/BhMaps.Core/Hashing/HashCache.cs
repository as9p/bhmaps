using System.Text.Json;
using BhMaps.Core.Model;
using BhMaps.Core.Storage;

namespace BhMaps.Core.Hashing;

/// <summary>JSON shape of one cache entry, keyed by full path in the containing dictionary.</summary>
public sealed record HashEntry(long Size, long MtimeTicks, string Sha256);

/// <summary>Remembers SHA-256 hashes by full path, valid while size and mtime are unchanged. Thread-safe.</summary>
public sealed class HashCache
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Enough to keep a fast disk busy, few enough not to make an old one seek.</summary>
    private static readonly int WarmThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    private readonly string _cachePath;
    private readonly Dictionary<string, HashEntry> _entries;
    private readonly object _lock = new();

    /// <summary>Counts the entries written, so Save knows whether the file on disk is behind.</summary>
    private int _changes;

    private int _savedChanges;

    private HashCache(string cachePath, Dictionary<string, HashEntry> entries)
    {
        _cachePath = cachePath;
        _entries = entries;
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Loads the cache file. A missing or unreadable file yields an empty cache.</summary>
    public static HashCache Load(string cachePath)
    {
        var entries = new Dictionary<string, HashEntry>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(cachePath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, HashEntry>>(File.ReadAllText(cachePath), JsonOptions);
                if (loaded is not null)
                {
                    foreach (var (path, entry) in loaded)
                    {
                        // Through the indexer rather than the copy constructor: one path stored twice
                        // under different casing overwrites instead of throwing.
                        // An entry with no hash in it is one to compute again.
                        if (entry is { Sha256: not null })
                        {
                            entries[path] = entry;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                entries.Clear();
            }
        }

        return new HashCache(cachePath, entries);
    }

    public string GetOrCompute(GameFile file) => GetOrCompute(file.FullPath, file.Size, file.MtimeTicks);

    public string GetOrCompute(string path, long size, long mtimeTicks)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(path, out var entry) && entry.Size == size && entry.MtimeTicks == mtimeTicks)
            {
                return entry.Sha256;
            }
        }

        var hash = FileHasher.Hash(path);
        lock (_lock)
        {
            _entries[path] = new HashEntry(size, mtimeTicks, hash);
            _changes++;
        }

        return hash;
    }

    /// <summary>Null for a file that cannot be read right now: one another program holds, one that has gone since the
    /// scan listed it, or one the cloud has not brought down.</summary>
    public string? TryGetOrCompute(GameFile file)
    {
        try
        {
            return GetOrCompute(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Hashes the files the cache does not know yet, a few at a time, so the one-by-one reads that follow
    /// find them ready. A file that cannot be read is left for the caller that needs it. Reports how far it is.</summary>
    public void Warm(IEnumerable<GameFile> files, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        List<GameFile> unknown;
        lock (_lock)
        {
            unknown = files
                .Where(f => !(_entries.TryGetValue(f.FullPath, out var e) && e.Size == f.Size && e.MtimeTicks == f.MtimeTicks))
                .ToList();
        }

        var done = 0;
        Parallel.ForEach(
            unknown,
            new ParallelOptions { MaxDegreeOfParallelism = WarmThreads, CancellationToken = ct },
            file =>
            {
                TryGetOrCompute(file);
                var n = Interlocked.Increment(ref done);
                if (n % 50 == 0)
                {
                    progress?.Report($"hashing files, {n} of {unknown.Count}");
                }
            });
    }

    /// <summary>Drops entries for files that no longer exist, then writes the cache atomically. Writes nothing when
    /// no hash was computed since the last save.</summary>
    public void Save()
    {
        Dictionary<string, HashEntry> snapshot;
        int changes;
        lock (_lock)
        {
            if (_changes == _savedChanges)
            {
                return;
            }

            changes = _changes;
            foreach (var missing in _entries.Keys.Where(k => !File.Exists(k)).ToList())
            {
                _entries.Remove(missing);
            }

            snapshot = new Dictionary<string, HashEntry>(_entries, StringComparer.OrdinalIgnoreCase);
        }

        AtomicFile.WriteAllText(_cachePath, JsonSerializer.Serialize(snapshot, JsonOptions));
        lock (_lock)
        {
            _savedChanges = changes;
        }
    }
}
