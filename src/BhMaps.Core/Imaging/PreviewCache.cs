using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using BhMaps.Core.Hashing;
using BhMaps.Core.LevelData;
using BhMaps.Core.Settings;

namespace BhMaps.Core.Imaging;

/// <summary>Composed previews kept as JPEG files, keyed by every file the render reads.
/// A miss renders on the render queue; a hit only touches the file so the sweep keeps it.</summary>
public sealed class PreviewCache
{
    public const int JpegQuality = 88;

    /// <summary>Bumped whenever a compositor change draws the same files differently, the way
    /// LevelDataCache.SchemaVersion is bumped for the parser. The key holds it, so a preview an older build drew is
    /// a miss and the sweep removes the old file in time. 1: an asset's own Rotation is drawn.</summary>
    public const int RenderVersion = 1;

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly HashCache _hashes;
    private readonly RenderQueue _queue;

    public PreviewCache(string appDataDir, HashCache hashes, RenderQueue queue)
    {
        Root = Path.Combine(appDataDir, "previews");
        _hashes = hashes;
        _queue = queue;
    }

    /// <summary>&lt;appDataDir&gt;\previews. Created on the first write, so a fresh install has nothing to sweep.</summary>
    public string Root { get; }

    /// <summary>sha256 of level name, size, <see cref="RenderVersion"/>, the viewport when there is one, and every
    /// input file hash, lowercase hex. A cropped render and a whole one read the same files, so without the viewport
    /// in the key the two would collide on one cache file.</summary>
    public string KeyFor(
        string levelName, int width, int height, IReadOnlyList<string> inputs, CameraBounds? viewport = null,
        PreviewMode mode = PreviewMode.Both)
    {
        // The inputs stay an ordered list: draw order changes the picture, and one file named by two
        // slots must count twice, so folding them into a set would collide two different renders.
        var text = new StringBuilder(levelName).Append('|').Append(width).Append('x').Append(height)
            .Append("|r").Append(RenderVersion);
        if (viewport is { } v)
        {
            text.Append("|v")
                .Append(v.X.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(v.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(v.W.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(v.H.ToString("R", CultureInfo.InvariantCulture));
        }

        // 3.2: Platforms and Backgrounds draw other pictures from the same level, so each keeps its own file and
        // switching back and forth is two cache hits. Both writes nothing, so every earlier preview stays valid.
        if (mode != PreviewMode.Both)
        {
            text.Append("|m").Append(mode);
        }

        foreach (var input in inputs)
        {
            var info = new FileInfo(input);
            text.Append('|')
                .Append(Path.GetFileName(input))
                .Append(':')
                .Append(_hashes.GetOrCompute(input, info.Length, info.LastWriteTimeUtc.Ticks));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The cached JPEG path. Renders on the render queue on a miss; touches the file on a hit.
    /// One AssetSources instance may be shared by any number of concurrent calls: this reads it on the caller's
    /// thread and then the render thread reads it again, and AssetSources is safe under both.</summary>
    public async Task<string> GetOrRenderAsync(
        LevelDesc level, int width, int height, AssetSources sources, CancellationToken ct = default,
        CameraBounds? viewport = null, PreviewMode mode = PreviewMode.Both)
    {
        var inputs = MapCompositor.CollectInputs(level, sources, mode);
        var key = KeyFor(level.LevelName, width, height, inputs, viewport, mode);
        var path = Path.Combine(Root, key + ".jpg");
        if (File.Exists(path))
        {
            try
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The touch only feeds the sweep, so a locked preview is not worth failing the call over.
            }

            return path;
        }

        var jpeg = await _queue
            .RunAsync(() => Encode(MapCompositor.Render(level, width, height, sources, viewport, mode: mode)), ct)
            .ConfigureAwait(false);

        Directory.CreateDirectory(Root);
        var temp = Path.Combine(Root, $".{key}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, jpeg);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(path))
        {
            // Another card drew the same picture at the same moment and it is being read already. The key names
            // every input, so that file is this one.
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        return path;
    }

    /// <summary>Deletes cache files whose LastWriteTimeUtc is older than MaxAge. Call once at startup.</summary>
    public int Sweep(DateTimeOffset now)
    {
        if (!Directory.Exists(Root))
        {
            return 0;
        }

        var cutoff = now.UtcDateTime - MaxAge;
        var deleted = 0;
        foreach (var path in Directory.GetFiles(Root, "*.jpg"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                {
                    File.Delete(path);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A preview still open somewhere stays until the next startup; the sweep is housekeeping.
            }
        }

        return deleted;
    }

    private static byte[] Encode(BitmapSource bitmap)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
