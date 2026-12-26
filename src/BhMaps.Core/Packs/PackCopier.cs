using BhMaps.Core.Maps;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Storage;

namespace BhMaps.Core.Packs;

/// <summary>What one copy, move or remove did. Paths are library-relative ("packs\&lt;pack&gt;\&lt;folder&gt;\&lt;file&gt;"),
/// which is the form UndoSession.CaptureLibrary takes.</summary>
public sealed record PackCopyResult(
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Removed,
    bool Skipped,
    IReadOnlyList<FileFailure> Failures)
{
    public static PackCopyResult Nothing { get; } = new([], [], false, []);

    public static PackCopyResult WasSkipped { get; } = new([], [], true, []);
}

/// <summary>What an import is about to do: these maps and these loose files, out of one pack into another.</summary>
public sealed record PackImportPlan(
    Pack Source, Pack Target, IReadOnlyList<MapEntry> Maps, IReadOnlyList<string> LooseFiles, bool Replace);

/// <summary>What an import did. Skipped holds display names and file names, for the done line.</summary>
public sealed record PackImportResult(
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<FileFailure> Failures);

/// <summary>Spec 2.6 section 4.1: moves a map or a picture between packs, on paths alone. Everything it returns
/// is library-relative, which is what an undo session captures, so the shell can name what a call will touch
/// before it runs.</summary>
public static class PackCopier
{
    public const string PacksFolderName = "packs";

    public const string BackgroundsFolder = "Backgrounds";

    public const string BackgroundExtension = ".jpg";

    private static readonly string[] RecordFileNames = [PlatformEditRecord.FileName, BackgroundEditRecord.FileName];

    /// <summary>"packs\&lt;pack&gt;\&lt;relative&gt;": the form UndoSession.CaptureLibrary takes. A pack that wraps
    /// a mapArt folder (3.6 P2) keeps its files under it, so the wrapper is part of the path.</summary>
    public static string LibraryRelative(Pack pack, string relativePath) =>
        pack.FullPath.Equals(pack.FolderPath, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(PacksFolderName, pack.Name, relativePath)
            : Path.Combine(PacksFolderName, pack.Name, Path.GetRelativePath(pack.FolderPath, pack.FullPath), relativePath);

    /// <summary>The first map, in catalog order, whose levels name this background slot. The rule pack detail
    /// has used since 2.2 (decision C-D4), here so one implementation of it serves the page and the copier.</summary>
    public static MapEntry? MapForSlot(MapCatalog catalog, string slot) =>
        catalog.Maps.FirstOrDefault(m => m.BackgroundSlots.Any(s => s.Equals(slot, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Spec 2: the map's folder in the pack, every file in it, plus every Backgrounds jpg whose slot
    /// this map owns. Pack-relative, in folder-then-backgrounds order.</summary>
    public static IReadOnlyList<string> MapFiles(Pack pack, MapEntry map, MapCatalog catalog) =>
        [.. PlatformFiles(pack, map), .. BackgroundFiles(pack, map, catalog)];

    /// <summary>The platforms half of MapFiles: what the pack holds in the map's own folder, pack-relative and in
    /// enumeration order. A platform delete takes these and leaves the map's background slot where it is.</summary>
    public static IReadOnlyList<string> PlatformFiles(Pack pack, MapEntry map) =>
    [
        .. (pack.FindFolder(map.FolderName)?.Files ?? Array.Empty<GameFile>())
            .Select(file => Path.Combine(map.FolderName, file.Name)),
    ];

    /// <summary>The backgrounds half of MapFiles: every Backgrounds jpg in the pack whose slot this map owns,
    /// pack-relative and in enumeration order.</summary>
    public static IReadOnlyList<string> BackgroundFiles(Pack pack, MapEntry map, MapCatalog catalog)
    {
        var files = new List<string>();
        foreach (var file in pack.FindFolder(BackgroundsFolder)?.Files ?? Array.Empty<GameFile>())
        {
            if (Path.GetExtension(file.Name).Equals(BackgroundExtension, StringComparison.OrdinalIgnoreCase)
                && MapForSlot(catalog, file.Name) is { } owner
                && owner.FolderName.Equals(map.FolderName, StringComparison.OrdinalIgnoreCase))
            {
                files.Add(Path.Combine(BackgroundsFolder, file.Name));
            }
        }

        return files;
    }

    /// <summary>Every library-relative path an operation on these pack-relative files touches in this pack, the
    /// two record files included: a copy merges entries into the target's records and a move takes them out of
    /// the source's, so both files are captured whether or not this call ends up rewriting them. A discovered pack
    /// is read-only and never written, so it has nothing to capture.</summary>
    public static IReadOnlyList<string> Touched(Pack pack, IEnumerable<string> relativePaths) =>
        pack.IsDiscovered
            ? []
            :
            [
                .. relativePaths.Select(r => LibraryRelative(pack, r)),
                .. RecordFileNames.Select(name => LibraryRelative(pack, name)),
            ];

    /// <summary>Every library-relative path CopyMap may write or remove in the target: the source's files, the
    /// ones the target holds for the map, both sides' map-select pictures and the records.</summary>
    public static IReadOnlyList<string> TouchedByCopy(Pack source, Pack target, MapEntry map, MapCatalog catalog) =>
        target.IsDiscovered
            ? []
            :
            [
                .. Touched(target, [.. MapFiles(source, map, catalog), .. MapFiles(target, map, catalog)])
                    .Concat(PackPictures.CopyTargets(source, target, WholeMap(map, catalog), catalog.Maps)
                        .Concat(OwnPictures(target, map, catalog))
                        .Select(full => LibraryRelativeFull(target, full)))
                    .Distinct(StringComparer.OrdinalIgnoreCase),
            ];

    /// <summary>True when a copy of the map writes over a map-select picture the target has.</summary>
    public static bool OverwritesPicture(Pack source, Pack target, MapEntry map, MapCatalog catalog) =>
        PackPictures.CopyTargets(source, target, WholeMap(map, catalog), catalog.Maps).Any(File.Exists);

    /// <summary>Every library-relative path RemoveMap may change in the pack.</summary>
    public static IReadOnlyList<string> TouchedByRemove(Pack pack, MapEntry map, MapCatalog catalog) =>
        pack.IsDiscovered
            ? []
            :
            [
                .. Touched(pack, MapFiles(pack, map, catalog)),
                .. OwnPictures(pack, map, catalog).Select(full => LibraryRelativeFull(pack, full)),
            ];

    /// <summary>True when the target already has what the source would bring for this map: platforms of its own
    /// when the source has platforms, or one of the same background pictures.</summary>
    public static bool AlreadyHas(Pack source, Pack target, MapEntry map, MapCatalog catalog) =>
        (PlatformFiles(source, map).Count > 0
            && (PlatformFiles(target, map).Count > 0
                || PlatformFiles(source, map).Any(r => File.Exists(Path.Combine(target.FullPath, r)))))
        || BackgroundFiles(source, map, catalog).Any(r => File.Exists(Path.Combine(target.FullPath, r)));

    /// <summary>Spec 4.1: the map's files into the target under the same relative paths, with its record entries
    /// merged into the target's records. Skipped, with nothing written, when the target already has the map
    /// (<see cref="AlreadyHas"/>) and replace is false.</summary>
    public static PackCopyResult CopyMap(Pack source, Pack target, MapEntry map, MapCatalog catalog, bool replace)
    {
        if (target.IsDiscovered)
        {
            return ReadOnly(target);
        }

        var files = MapFiles(source, map, catalog);
        if (files.Count == 0)
        {
            return PackCopyResult.Nothing;
        }

        var occupied = AlreadyHas(source, target, map, catalog);
        if (occupied && !replace)
        {
            return PackCopyResult.WasSkipped;
        }

        var written = new List<string>();
        var removed = new List<string>();
        var failures = new List<FileFailure>();
        if (occupied)
        {
            // The target's own copy goes first, so a map whose folder held files this one does not leaves none
            // of them behind pretending to belong to the copy. Only the half the source brings goes: a pack that
            // has just a background for the map must not cost the target its platforms.
            var platforms = PlatformFiles(source, map).Count > 0;
            var backgrounds = BackgroundFiles(source, map, catalog).Count > 0;
            RemoveHalves(target, map, catalog, platforms, backgrounds, removed, failures);
        }

        foreach (var relativePath in files)
        {
            CopyInto(source.FullPath, target.FullPath, relativePath, written, failures);
        }

        // 3.7: the map's own map-select picture travels with its art.
        var pictures = new List<string>();
        failures.AddRange(PackPictures.CopyIntoPack(source, target, WholeMap(map, catalog), catalog.Maps, pictures));
        MergeRecords(source, target, map, written);
        return new PackCopyResult(
            [
                .. written.Select(r => LibraryRelative(target, r)),
                .. pictures.Select(full => LibraryRelativeFull(target, full)),
            ],
            removed,
            false,
            failures);
    }

    /// <summary>Spec 4.1: one Backgrounds jpg and its background record entry.</summary>
    public static PackCopyResult CopyFile(Pack source, Pack target, string relativePath, bool replace)
    {
        if (target.IsDiscovered)
        {
            return ReadOnly(target);
        }

        if (!File.Exists(Path.Combine(source.FullPath, relativePath)))
        {
            return PackCopyResult.Nothing;
        }

        if (File.Exists(Path.Combine(target.FullPath, relativePath)) && !replace)
        {
            return PackCopyResult.WasSkipped;
        }

        var written = new List<string>();
        var failures = new List<FileFailure>();
        CopyInto(source.FullPath, target.FullPath, relativePath, written, failures);
        MergeBackgrounds(source, target, written);
        return new PackCopyResult([.. written.Select(r => LibraryRelative(target, r))], [], false, failures);
    }

    /// <summary>Spec 3 item 7: the map's files in the pack and its entries in both records. An empty map folder
    /// left behind is deleted; Backgrounds is not, because it holds other maps' slots.</summary>
    public static PackCopyResult RemoveMap(Pack pack, MapEntry map, MapCatalog catalog)
    {
        if (pack.IsDiscovered)
        {
            return ReadOnly(pack);
        }

        var removed = new List<string>();
        var failures = new List<FileFailure>();

        RemoveHalves(pack, map, catalog, platforms: true, backgrounds: true, removed, failures);
        return new PackCopyResult([], removed, false, failures);
    }

    /// <summary>The platforms, the backgrounds or both of one map, out of the pack, with the pack's own map-select
    /// pictures of it, which show the art that is going. Both halves of the files go first, so the folder is empty
    /// by the time we try to delete it, then one write of each record rather than one per slot.</summary>
    private static void RemoveHalves(
        Pack pack,
        MapEntry map,
        MapCatalog catalog,
        bool platforms,
        bool backgrounds,
        List<string> removed,
        List<FileFailure> failures)
    {
        // Read before anything is deleted: the two lists come from the scan, the pictures from the disk.
        IReadOnlyList<string> files =
        [
            .. platforms ? PlatformFiles(pack, map) : [],
            .. backgrounds ? BackgroundFiles(pack, map, catalog) : [],
        ];
        DeleteFiles(pack, files, removed, failures);
        foreach (var picture in OwnPictures(pack, map, catalog))
        {
            try
            {
                FileOps.Delete(picture);
                removed.Add(LibraryRelativeFull(pack, picture));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new FileFailure(picture, ex.Message));
            }
        }

        if (platforms)
        {
            DeleteEmptyFolder(pack, map.FolderName);
            DropPlatformEntry(pack, map.FolderName, removed);
        }

        if (backgrounds)
        {
            // Only the slots this map owns: one it merely names belongs to another map, whose picture stays.
            DropBackgroundEntries(
                pack,
                map.BackgroundSlots.Where(slot => MapForSlot(catalog, slot) is { } owner
                    && owner.FolderName.Equals(map.FolderName, StringComparison.OrdinalIgnoreCase)),
                removed);
        }
    }

    /// <summary>The folder's own entry in the catalog for a layout of it, since a layout names only its own
    /// map-select pictures and a copy or a delete takes the whole folder.</summary>
    private static MapEntry WholeMap(MapEntry map, MapCatalog catalog) =>
        catalog.Maps.FirstOrDefault(m => m.FolderName.Equals(map.FolderName, StringComparison.OrdinalIgnoreCase)) ?? map;

    private static IEnumerable<string> OwnPictures(Pack pack, MapEntry map, MapCatalog catalog) =>
        PackPictures.Match(pack, [WholeMap(map, catalog)], catalog.Maps).Select(p => p.SourcePath);

    /// <summary>The library-relative form of a file anywhere in the pack's own folder, the pictures beside a
    /// wrapped mapArt included.</summary>
    private static string LibraryRelativeFull(Pack pack, string fullPath) =>
        Path.Combine(PacksFolderName, pack.Name, Path.GetRelativePath(pack.FolderPath, fullPath));

    /// <summary>The platforms half of RemoveMap: the map's files in the pack's own folder for it, the folder
    /// itself once it is empty, and its platform record entry. The map's background slot, its jpg and its
    /// background record entry are left alone, because a platform delete is not a background delete.</summary>
    public static PackCopyResult RemovePlatforms(Pack pack, MapEntry map, MapCatalog catalog)
    {
        if (pack.IsDiscovered)
        {
            return ReadOnly(pack);
        }

        var removed = new List<string>();
        var failures = new List<FileFailure>();
        DeleteFiles(pack, PlatformFiles(pack, map), removed, failures);
        DeleteEmptyFolder(pack, map.FolderName);
        DropPlatformEntry(pack, map.FolderName, removed);
        return new PackCopyResult([], removed, false, failures);
    }

    /// <summary>The backgrounds half of RemoveMap, for one slot: the pack's Backgrounds jpg for it and that slot's
    /// background record entry, and nothing else. A file the pack no longer holds is still named in Removed, the
    /// way RemoveMap names a file that went missing between the scan and the delete, and is not a failure.</summary>
    public static PackCopyResult RemoveBackground(Pack pack, string fileName)
    {
        if (pack.IsDiscovered)
        {
            return ReadOnly(pack);
        }

        var removed = new List<string>();
        var failures = new List<FileFailure>();
        DeleteFiles(pack, [Path.Combine(BackgroundsFolder, fileName)], removed, failures);
        DropBackgroundEntries(pack, [fileName], removed);
        return new PackCopyResult([], removed, false, failures);
    }

    /// <summary>Spec 4.1: CopyMap, then the source's copy of the same files. A copy that was skipped, wrote nothing,
    /// or could not place every file moves nothing: clearing the source after a partial copy would delete the files
    /// that never reached the target. The copy result is returned as it stands, its Failures the report.</summary>
    public static PackCopyResult MoveMap(Pack source, Pack target, MapEntry map, MapCatalog catalog, bool replace)
    {
        if (source.IsDiscovered)
        {
            return ReadOnly(source);
        }

        var copied = CopyMap(source, target, map, catalog, replace);
        if (copied.Skipped || copied.Written.Count == 0 || copied.Failures.Count > 0)
        {
            return copied;
        }

        var cleared = RemoveMap(source, map, catalog);
        return copied with
        {
            Removed = [.. copied.Removed, .. cleared.Removed],
            Failures = [.. copied.Failures, .. cleared.Failures],
        };
    }

    /// <summary>Spec 4.1: CopyFile, then the source's file and its entry. A copy that was skipped, wrote nothing or
    /// failed leaves the source alone, on the same rule as MoveMap.</summary>
    public static PackCopyResult MoveFile(Pack source, Pack target, string relativePath, bool replace)
    {
        if (source.IsDiscovered)
        {
            return ReadOnly(source);
        }

        var copied = CopyFile(source, target, relativePath, replace);
        if (copied.Skipped || copied.Written.Count == 0 || copied.Failures.Count > 0)
        {
            return copied;
        }

        var removed = new List<string>();
        var failures = new List<FileFailure>(copied.Failures);
        var full = Path.Combine(source.FullPath, relativePath);
        try
        {
            FileOps.Delete(full);
            removed.Add(LibraryRelative(source, relativePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add(new FileFailure(full, ex.Message));
        }

        var record = BackgroundEditRecord.Load(source.FullPath);
        if (record.Remove(relativePath))
        {
            record.Save(source.FullPath);
            removed.Add(LibraryRelative(source, BackgroundEditRecord.FileName));
        }

        return copied with { Removed = removed, Failures = failures };
    }

    /// <summary>Spec 4.1: "{name} copy", then "{name} copy 2", counting up past the folder names already under
    /// packs\, compared the way Windows compares them.</summary>
    public static string FreeCopyName(string libraryPath, string name)
    {
        var packsRoot = Path.Combine(libraryPath, PacksFolderName);
        var taken = Directory.Exists(packsRoot)
            ? new DirectoryInfo(packsRoot).EnumerateDirectories().Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidate = $"{name} copy";
        for (var n = 2; taken.Contains(candidate); n++)
        {
            candidate = $"{name} copy {n}";
        }

        return candidate;
    }

    /// <summary>Every file a duplicate would copy, pack-relative and in enumeration order. The one rule the copy
    /// and the paths held for Undo are both read from, so neither can name a file the other does not: a pack holds
    /// more than its images, and Thumbs.db left behind by Undo is a folder left behind with it.</summary>
    private static IEnumerable<string> DuplicateSources(string from) =>
        Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(from, f));

    /// <summary>Spec 4.2: the library-relative path of every file a duplicate lays down under
    /// <paramref name="copyName" />, for the undo session the caller opens before the copy is made. The whole
    /// source tree, edit records and all, because that is what the copy takes. A pack that is not there has none.</summary>
    public static IReadOnlyList<string> DuplicatePaths(string libraryPath, string name, string copyName) =>
        DuplicatePathsFrom(Path.Combine(libraryPath, PacksFolderName, name), copyName);

    /// <summary>DuplicatePaths for a scanned pack, read from its content root, so a discovered pack (read-only,
    /// outside packs\) can still be duplicated into packs\ as a pack of the user's own.</summary>
    public static IReadOnlyList<string> DuplicatePaths(Pack pack, string copyName) =>
    [
        .. DuplicatePathsFrom(pack.FullPath, copyName),
        .. PackPictures.BesideContent(pack).Select(p => Path.Combine(PacksFolderName, copyName, p.Relative)),
    ];

    private static IReadOnlyList<string> DuplicatePathsFrom(string from, string copyName)
    {
        return Directory.Exists(from)
            ? [.. DuplicateSources(from).Select(r => Path.Combine(PacksFolderName, copyName, r))]
            : [];
    }

    /// <summary>Spec 3.1: the whole pack folder copied to a free name, which is returned. A copy that fails part
    /// way takes its own half-written folder with it and the exception goes to the caller.</summary>
    public static string DuplicatePack(string libraryPath, string name) =>
        DuplicatePack(libraryPath, name, FreeCopyName(libraryPath, name));

    /// <summary>The same copy under a name the caller already has, for a caller that has to name the copy before
    /// it is made, such as one holding the copy's paths for undo: the folder it named is the folder it gets.</summary>
    public static string DuplicatePack(string libraryPath, string name, string copyName) =>
        DuplicatePackFrom(libraryPath, Path.Combine(libraryPath, PacksFolderName, name), copyName);

    /// <summary>DuplicatePack for a scanned pack, read from its content root. The copy always lands in packs\.</summary>
    public static string DuplicatePack(string libraryPath, Pack pack, string copyName) =>
        DuplicatePackFrom(libraryPath, pack.FullPath, copyName, PackPictures.BesideContent(pack));

    private static string DuplicatePackFrom(
        string libraryPath, string from, string copyName, IReadOnlyList<(string Full, string Relative)>? extra = null)
    {
        var to = Path.Combine(libraryPath, PacksFolderName, copyName);

        // Checked before the try, whose catch clears the folder: it may only ever clear one this copy made.
        if (Directory.Exists(to) || File.Exists(to))
        {
            throw new IOException($"{copyName} already exists.");
        }

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
            }

            Directory.CreateDirectory(to);
            foreach (var relativePath in DuplicateSources(from))
            {
                File.Copy(Path.Combine(from, relativePath), Path.Combine(to, relativePath), overwrite: false);
            }

            foreach (var (full, relative) in extra ?? [])
            {
                var target = Path.Combine(to, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(full, target, overwrite: false);
            }
        }
        catch
        {
            try
            {
                FileOps.DeleteFolder(to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // The folder we could not finish is also one we could not clear; the throw below is the report.
            }

            throw;
        }

        return copyName;
    }

    /// <summary>Spec 5.1: each map, then each loose file, in plan order. Cancellation stops between items and
    /// what was copied stays.</summary>
    public static PackImportResult Import(
        PackImportPlan plan, MapCatalog catalog, IProgress<string>? progress, CancellationToken ct)
    {
        var written = new List<string>();
        var removed = new List<string>();
        var skipped = new List<string>();
        var failures = new List<FileFailure>();
        var total = plan.Maps.Count + plan.LooseFiles.Count;
        var index = 0;
        foreach (var map in plan.Maps)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Importing {++index} of {total}: {map.DisplayName}");
            var result = CopyMap(plan.Source, plan.Target, map, catalog, plan.Replace);
            Collect(result, map.DisplayName, written, removed, skipped, failures);
        }

        foreach (var relativePath in plan.LooseFiles)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(relativePath);
            progress?.Report($"Importing {++index} of {total}: {name}");
            var result = CopyFile(plan.Source, plan.Target, relativePath, plan.Replace);
            Collect(result, name, written, removed, skipped, failures);
        }

        return new PackImportResult(written, removed, skipped, failures);
    }

    /// <summary>The refusal for a change to a discovered pack, which is read-only: nothing written or removed.</summary>
    private static PackCopyResult ReadOnly(Pack pack) =>
        new([], [], false, [new FileFailure(pack.FullPath, Pack.ReadOnlyMessage(pack))]);

    private static void Collect(
        PackCopyResult result,
        string name,
        List<string> written,
        List<string> removed,
        List<string> skipped,
        List<FileFailure> failures)
    {
        if (result.Skipped)
        {
            skipped.Add(name);
            return;
        }

        written.AddRange(result.Written);
        removed.AddRange(result.Removed);
        failures.AddRange(result.Failures);
    }

    /// <summary>Each pack-relative file deleted and named, library-relative, in the order given. A file that is
    /// already gone is named all the same: the caller asked for it to be gone and it is.</summary>
    private static void DeleteFiles(
        Pack pack, IEnumerable<string> relativePaths, List<string> removed, List<FileFailure> failures)
    {
        foreach (var relativePath in relativePaths)
        {
            var full = Path.Combine(pack.FullPath, relativePath);
            try
            {
                if (File.Exists(full))
                {
                    FileOps.Delete(full);
                }

                removed.Add(LibraryRelative(pack, relativePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new FileFailure(full, ex.Message));
            }
        }
    }

    /// <summary>The map folder, gone if the delete left it empty. Backgrounds is never passed here, because it
    /// holds other maps' slots.</summary>
    private static void DeleteEmptyFolder(Pack pack, string folderName)
    {
        var folder = Path.Combine(pack.FullPath, folderName);
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An empty folder we cannot delete is untidy, not a failure of the removal.
        }
    }

    /// <summary>The map's platform record entry, with the record rewritten and named only if it held one.</summary>
    private static void DropPlatformEntry(Pack pack, string folderName, List<string> removed)
    {
        var platforms = PlatformEditRecord.Load(pack.FullPath);
        if (platforms.RemoveMap(folderName))
        {
            platforms.Save(pack.FullPath);
            removed.Add(LibraryRelative(pack, PlatformEditRecord.FileName));
        }
    }

    /// <summary>These slots' background record entries, in one rewrite, named only if any of them was there.</summary>
    private static void DropBackgroundEntries(Pack pack, IEnumerable<string> slots, List<string> removed)
    {
        var backgrounds = BackgroundEditRecord.Load(pack.FullPath);
        var dropped = false;
        foreach (var slot in slots)
        {
            dropped |= backgrounds.Remove(Path.Combine(BackgroundsFolder, slot));
        }

        if (dropped)
        {
            backgrounds.Save(pack.FullPath);
            removed.Add(LibraryRelative(pack, BackgroundEditRecord.FileName));
        }
    }

    /// <summary>The map's entry in each record, for the files that were written. A file the source has no entry
    /// for takes the target's entry away with it, since those values were for the file that is gone.</summary>
    private static void MergeRecords(Pack source, Pack target, MapEntry map, List<string> written)
    {
        var folder = map.FolderName + Path.DirectorySeparatorChar;
        if (written.Any(r => r.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
        {
            var record = PlatformEditRecord.LoadToChange(target.FullPath);
            var entry = PlatformEditRecord.Load(source.FullPath).Map(map.FolderName);
            var changed = entry is not null || record.Map(map.FolderName) is not null;
            if (entry is not null)
            {
                record.SetMap(map.FolderName, entry.SavedAt, entry.Pieces);
            }
            else
            {
                record.RemoveMap(map.FolderName);
            }

            if (changed)
            {
                record.Save(target.FullPath);
                written.Add(PlatformEditRecord.FileName);
            }
        }

        MergeBackgrounds(source, target, written);
    }

    /// <summary>The background half of MergeRecords, for the Backgrounds files in <paramref name="written"/>.</summary>
    private static void MergeBackgrounds(Pack source, Pack target, List<string> written)
    {
        var from = BackgroundEditRecord.Load(source.FullPath);
        var record = BackgroundEditRecord.LoadToChange(target.FullPath);
        var changed = false;
        foreach (var relativePath in written.Where(
            r => r.StartsWith(BackgroundsFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            if (from.Entry(relativePath) is { } entry)
            {
                record.Set(relativePath, entry);
                changed = true;
            }
            else
            {
                changed |= record.Remove(relativePath);
            }
        }

        if (changed)
        {
            record.Save(target.FullPath);
            written.Add(BackgroundEditRecord.FileName);
        }
    }

    private static void CopyInto(
        string sourceRoot, string targetRoot, string relativePath, List<string> written, List<FileFailure> failures)
    {
        var to = Path.Combine(targetRoot, relativePath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            FileOps.Copy(Path.Combine(sourceRoot, relativePath), to);
            written.Add(relativePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add(new FileFailure(to, ex.Message));
        }
    }
}
