using BhMaps.Core.Model;
using BhMaps.Core.Packs;
using BhMaps.Core.Storage;

namespace BhMaps.Core.Operations;

/// <summary>Copies a pack out of the library to a folder the user picks. The library is untouched.</summary>
public static class PackExporter
{
    /// <summary>The edit records a pack keeps beside its pictures, copied out with it so the pack stays whole.</summary>
    private static readonly string[] RecordFileNames = [PlatformEditRecord.FileName, BackgroundEditRecord.FileName];

    /// <summary>Copies the pack folder to destinationRoot\&lt;pack name&gt;\&lt;Folder&gt;\&lt;file&gt;, then the pack's
    /// edit records to destinationRoot\&lt;pack name&gt;\ (spec 3.2) and its own map-select pictures to
    /// images\thumbnails there. A pack with no records exports its pictures alone.
    /// A pack that wraps a mapArt folder (3.6 P2) exports its content root under the pack's own name, without the
    /// wrapper, so the exported folder is laid out like the game tree either way.</summary>
    public static ApplyResult Export(Pack pack, string destinationRoot, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var destination = Path.Combine(destinationRoot, pack.Name);
        var result = PackApplier.ApplyPack(pack, destination, progress, ct);
        var copied = result.Copied;
        var failures = new List<FileFailure>(result.Failures);
        IEnumerable<(string Full, string Relative)> beside =
        [
            .. RecordFileNames.Select(name => (Path.Combine(pack.FullPath, name), name)),
            .. PackPictures.All(pack),
        ];
        foreach (var (source, name) in beside)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(source))
            {
                continue;
            }

            var target = Path.Combine(destination, name);
            progress?.Report(name);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                FileOps.Copy(source, target);
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new FileFailure(target, ex.Message));
            }
        }

        return new ApplyResult(copied, failures);
    }
}
