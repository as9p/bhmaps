using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;
using BhMaps.Core.Model;
using BhMaps.Core.Storage;

namespace BhMaps.Core.Operations;

/// <summary>Copies pack files into the game folder, overwriting. Never deletes anything.</summary>
public static class PackApplier
{
    /// <summary>The whole pack into the game folder. The progress line names maps rather than files (3.0): one
    /// report per map folder that has files, as "{name}, {i} of {n}", in the order the folders are written.
    /// <paramref name="mapNames"/> carries the catalog's display name for a folder, since the applier has no
    /// catalog of its own. When it is given, n counts only the folders it names, so the strip's total is the
    /// catalog maps the confirm and the done line count; a folder the catalog does not know (a map the game no
    /// longer has, say) reports under its bare folder name with no count, so the strip keeps moving without
    /// claiming to be a step towards n. With no dictionary every folder counts, under its folder name. The
    /// Backgrounds folder belongs to no one map, so its files report their path as they always did.</summary>
    public static ApplyResult ApplyPack(
        Pack pack,
        string gamePath,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? mapNames = null)
    {
        var copied = 0;
        var failures = new List<FileFailure>();
        var maps = pack.Folders.Count(folder => IsMapFolder(folder) && CatalogName(folder, mapNames) is not null);
        var index = 0;
        foreach (var folder in pack.Folders)
        {
            if (IsMapFolder(folder))
            {
                if (CatalogName(folder, mapNames) is { } name)
                {
                    index++;
                    progress?.Report($"{name}, {index} of {maps}");
                }
                else
                {
                    progress?.Report(folder.Name);
                }

                // The map's own line stands for all of its files, so the copies below say nothing further.
                CopyFolder(folder, gamePath, null, ct, ref copied, failures);
            }
            else
            {
                CopyFolder(folder, gamePath, progress, ct, ref copied, failures);
            }
        }

        return new ApplyResult(copied, failures);
    }

    public static ApplyResult ApplyFolder(Pack pack, string folderName, string gamePath, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var folder = pack.FindFolder(folderName);
        if (folder is null)
        {
            return new ApplyResult(0, [new FileFailure(Path.Combine(gamePath, folderName), $"Pack '{pack.Name}' has no folder named '{folderName}'.")]);
        }

        var copied = 0;
        var failures = new List<FileFailure>();
        CopyFolder(folder, gamePath, progress, ct, ref copied, failures);
        return new ApplyResult(copied, failures);
    }

    public static ApplyResult ApplyFile(Pack pack, string folderName, string fileName, string gamePath)
    {
        var folder = pack.FindFolder(folderName);
        var file = folder?.FindFile(fileName);
        if (folder is null || file is null)
        {
            return new ApplyResult(0, [new FileFailure(Path.Combine(gamePath, folderName, fileName), $"Pack '{pack.Name}' has no file '{folderName}\\{fileName}'.")]);
        }

        var copied = 0;
        var failures = new List<FileFailure>();
        CopyOne(file, Path.Combine(gamePath, folder.Name), ref copied, failures);
        return new ApplyResult(copied, failures);
    }

    /// <summary>Spec 3.3: the pack, aimed at named maps. For each map it copies the pack's files for that map's
    /// folder and the pack's Backgrounds files whose names are that map's slots, and nothing else in the pack. A
    /// map the pack has nothing for is skipped rather than failed: a pack covers the maps it covers.</summary>
    public static ApplyResult ApplyToMaps(
        Pack pack,
        IReadOnlyList<MapEntry> maps,
        string gamePath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var copied = 0;
        var failures = new List<FileFailure>();
        var backgrounds = pack.FindFolder(AssetPath.BackgroundsFolder);
        foreach (var map in maps)
        {
            ct.ThrowIfCancellationRequested();
            if (pack.FindFolder(map.FolderName) is { } folder)
            {
                CopyFolder(folder, gamePath, progress, ct, ref copied, failures);
            }

            foreach (var file in SlotFiles(backgrounds, map))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"{AssetPath.BackgroundsFolder}\\{file.Name}");
                CopyOne(file, Path.Combine(gamePath, AssetPath.BackgroundsFolder), ref copied, failures);
            }
        }

        return new ApplyResult(copied, failures);
    }

    /// <summary>The relative paths <see cref="ApplyToMaps"/> would write, for the undo snapshot (spec 6.6).</summary>
    public static IReadOnlyList<string> ApplyToMapsPaths(Pack pack, IReadOnlyList<MapEntry> maps)
    {
        var backgrounds = pack.FindFolder(AssetPath.BackgroundsFolder);
        return maps
            .SelectMany(map =>
                (pack.FindFolder(map.FolderName)?.Files.Select(f => Path.Combine(map.FolderName, f.Name))
                 ?? Array.Empty<string>())
                .Concat(SlotFiles(backgrounds, map).Select(f => Path.Combine(AssetPath.BackgroundsFolder, f.Name))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The maps whose folder the pack has files for, or one of whose background slots the pack's Backgrounds
    /// folder holds. In catalog order.</summary>
    public static IReadOnlyList<MapEntry> MapsTouched(Pack pack, IReadOnlyList<MapEntry> maps)
    {
        var backgrounds = pack.FindFolder(AssetPath.BackgroundsFolder);
        return maps
            .Where(map => pack.FindFolder(map.FolderName) is { Files.Count: > 0 } || SlotFiles(backgrounds, map).Any())
            .ToList();
    }

    /// <summary>The relative paths a reset of one map would write, for the undo snapshot (spec 6.6): the files
    /// that folder holds in the game now, the Default pack's files for it, and the slots that pack can actually
    /// restore. MapReset skips a slot the pack has not got, so nothing outside this list is touched. The map
    /// panel and the selection bar both call this: two copies of an undo list is how one of them ends up short,
    /// and what a short list leaves overwritten cannot be put back.</summary>
    public static IReadOnlyList<string> ResetMapPaths(GameTree tree, MapEntry map, Pack defaultPack) =>
        ResetPlatformPaths(tree, map, defaultPack)
            .Concat(ResetBackgroundPaths(defaultPack, map.BackgroundSlots))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The platforms half of ResetMapPaths: the files that folder holds in the game now and the Default
    /// pack's files for it. A platform reset writes nothing outside this list.</summary>
    public static IReadOnlyList<string> ResetPlatformPaths(GameTree tree, MapEntry map, Pack defaultPack)
    {
        var current = tree.FindFolder(map.FolderName)?.Files.Select(f => Path.Combine(map.FolderName, f.Name))
            ?? Array.Empty<string>();
        return current
            .Concat(PlatformSetApplier.TargetPaths(defaultPack, map.FolderName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The backgrounds half of ResetMapPaths: the slots the Default pack can actually restore, since
    /// MapReset skips a slot the pack has not got. No game tree is needed for these, because the file a slot holds
    /// now sits at the same path the restore writes.</summary>
    public static IReadOnlyList<string> ResetBackgroundPaths(Pack defaultPack, IReadOnlyList<string> slots)
    {
        var backgrounds = defaultPack.FindFolder(AssetPath.BackgroundsFolder);
        return BackgroundApplier.TargetPaths(
            [.. slots.Where(slot => backgrounds?.FindFile(slot) is not null)]);
    }

    /// <summary>A pack folder that stands for one map: anything with files in it that is not the shared
    /// Backgrounds folder.</summary>
    private static bool IsMapFolder(GameFolder folder) =>
        folder.Files.Count > 0 && !folder.Name.Equals(AssetPath.BackgroundsFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>What to call a map folder in a counted progress line, or null when the folder is not a catalog map
    /// and so is not one of the n. With no dictionary every folder counts, under its folder name.</summary>
    private static string? CatalogName(GameFolder folder, IReadOnlyDictionary<string, string>? mapNames) =>
        mapNames is null ? folder.Name : mapNames.GetValueOrDefault(folder.Name);

    /// <summary>The pack's pictures for one map's slots, in slot order, each at most once.</summary>
    private static IEnumerable<GameFile> SlotFiles(GameFolder? backgrounds, MapEntry map) =>
        backgrounds is null
            ? []
            : map.BackgroundSlots
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(backgrounds.FindFile)
                .OfType<GameFile>();

    private static void CopyFolder(GameFolder folder, string gamePath, IProgress<string>? progress, CancellationToken ct, ref int copied, List<FileFailure> failures)
    {
        var targetDir = Path.Combine(gamePath, folder.Name);
        foreach (var file in folder.Files)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"{folder.Name}\\{file.Name}");
            CopyOne(file, targetDir, ref copied, failures);
        }
    }

    private static void CopyOne(GameFile file, string targetDir, ref int copied, List<FileFailure> failures)
    {
        var target = Path.Combine(targetDir, file.Name);
        try
        {
            Directory.CreateDirectory(targetDir);
            FileOps.Copy(file.FullPath, target);
            copied++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add(new FileFailure(target, ex.Message));
        }
    }
}
