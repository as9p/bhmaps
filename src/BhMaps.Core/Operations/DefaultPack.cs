using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;
using BhMaps.Core.Model;
using BhMaps.Core.Scanning;
using BhMaps.Core.Storage;

namespace BhMaps.Core.Operations;

/// <summary>One game file the Default pack has no copy of, and the map it belongs to. The path is relative to
/// mapArt, so it is both the place in the game and the place in the pack.</summary>
public sealed record MissingDefault(string GameRelativePath, MapEntry Map);

/// <summary>What a top-up added. <see cref="MapsAdded"/> names each map that got at least one file, once.</summary>
public sealed record AddMissingResult(IReadOnlyList<string> MapsAdded, int Copied, IReadOnlyList<FileFailure> Failures)
{
    public int Failed => Failures.Count;
}

/// <summary>The pack that holds the game's own art. Every reset measures against it.</summary>
public static class DefaultPack
{
    public const string Name = "Default";

    /// <summary>Where a capture is built before it becomes the Default pack. A sibling of it, so the swap at the
    /// end is a rename on the same volume rather than a second copy.</summary>
    private const string CapturingName = Name + ".capturing";

    /// <summary>What the old Default pack is called for the moment between the two renames of a swap.</summary>
    private const string ReplacedName = Name + ".replaced";

    public static Pack? Find(IReadOnlyList<Pack> packs) =>
        packs.FirstOrDefault(p => p.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A pack an interrupted swap left under its temporary name counts: <see cref="Recover"/> puts it back.</summary>
    public static bool Exists(string libraryPath) =>
        Directory.Exists(Path.Combine(PackScanner.PacksRoot(libraryPath), Name))
        || Directory.Exists(Path.Combine(PackScanner.PacksRoot(libraryPath), ReplacedName));

    /// <summary>An app that went away between the two renames of a capture left the good pack under its temporary
    /// name. Every scan puts it back before it looks, and clears a leftover the capture could not delete, which
    /// would otherwise come back once the user deletes Default. A failure leaves it for the next one.</summary>
    public static void Recover(string libraryPath)
    {
        var packRoot = Path.Combine(PackScanner.PacksRoot(libraryPath), Name);
        var replacedRoot = Path.Combine(PackScanner.PacksRoot(libraryPath), ReplacedName);
        if (!Directory.Exists(replacedRoot))
        {
            return;
        }

        if (Directory.Exists(packRoot))
        {
            PackDeleter.Delete(libraryPath, ReplacedName);
            return;
        }

        try
        {
            Directory.Move(replacedRoot, packRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"BhMaps: the Default pack could not be put back: {ex.Message}");
        }
    }

    /// <summary>Copies the game folder into packs\Default.capturing and, only once every file of it is there,
    /// replaces packs\Default with it. The caller confirms first. A capture that is cancelled, or that could not
    /// copy a file, takes only its own temporary folder with it, so the Default pack that was there is still the
    /// one on disk, whole. With no Default pack to lose, whatever could be copied is kept.</summary>
    public static ApplyResult Capture(string gamePath, string libraryPath, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var packsRoot = PackScanner.PacksRoot(libraryPath);
        var packRoot = Path.Combine(packsRoot, Name);
        var capturingRoot = Path.Combine(packsRoot, CapturingName);
        var replacedRoot = Path.Combine(packsRoot, ReplacedName);

        Recover(libraryPath);
        if (Directory.Exists(replacedRoot))
        {
            if (!Directory.Exists(packRoot))
            {
                return new ApplyResult(0, [new FileFailure(replacedRoot, "The Default pack could not be put back.")]);
            }

            return new ApplyResult(0, [new FileFailure(replacedRoot, "The last capture's leftovers could not be deleted.")]);
        }

        // A temporary folder an earlier run left behind holds half a capture, so it is thrown away rather than
        // merged into.
        if (Directory.Exists(capturingRoot) && PackDeleter.Delete(libraryPath, CapturingName) is { } staleError)
        {
            return new ApplyResult(0, [new FileFailure(capturingRoot, staleError)]);
        }

        ApplyResult result;
        try
        {
            result = CopyGame(gamePath, capturingRoot, progress, ct);
        }
        catch
        {
            // Cancellation is rethrown for the busy boundary to read as a cancel; anything else is still the
            // caller's to report. Either way the half-copy goes and the old pack is untouched.
            PackDeleter.Delete(libraryPath, CapturingName);
            throw;
        }

        // A capture with a hole in it must not replace a pack without one: the art it lacks could never be reset.
        var replacing = Directory.Exists(packRoot);
        if (result.Copied == 0 && result.Failed == 0)
        {
            result = new ApplyResult(0, [new FileFailure(gamePath, "The game folder holds no pictures.")]);
        }

        if (result.Failed > 0 && (replacing || result.Copied == 0))
        {
            PackDeleter.Delete(libraryPath, CapturingName);
            return result with { Copied = 0 };
        }

        // Replace rather than merge: a stale folder left behind would read as game art forever. The old pack is
        // renamed out of the way and deleted last, because a rename moves all of it or none of it, while a
        // delete that meets a file in use has already taken the files before it.
        try
        {
            if (replacing)
            {
                Directory.Move(packRoot, replacedRoot);
            }

            try
            {
                Directory.Move(capturingRoot, packRoot);
            }
            catch (Exception ex) when (replacing && ex is IOException or UnauthorizedAccessException)
            {
                Directory.Move(replacedRoot, packRoot);
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(packRoot))
            {
                PackDeleter.Delete(libraryPath, CapturingName);
            }

            return new ApplyResult(0, [new FileFailure(packRoot, ex.Message)]);
        }

        if (replacing)
        {
            // The new pack is in place; a leftover that will not go is what the next capture clears first.
            PackDeleter.Delete(libraryPath, ReplacedName);
        }

        return result;
    }

    /// <summary>Whether this capture ran into something and left the library as it was.</summary>
    public static bool NothingCaptured(ApplyResult result) => result is { Copied: 0, Failed: > 0 };

    /// <summary>Every image one level down in the game folder, into the same place under targetRoot. Not the
    /// import router, which looks at any depth: a backup folder somebody keeps inside a map's folder holds the
    /// same file names, and must not be taken for the art the game is using.</summary>
    private static ApplyResult CopyGame(
        string gamePath, string targetRoot, IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(targetRoot);
        var copied = 0;
        var failures = new List<FileFailure>();
        foreach (var folder in GameTreeScanner.Scan(gamePath).Folders)
        {
            foreach (var file in folder.Files)
            {
                ct.ThrowIfCancellationRequested();
                var relativePath = Path.Combine(folder.Name, file.Name);
                progress?.Report(relativePath);
                var target = Path.Combine(targetRoot, relativePath);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    FileOps.Copy(file.FullPath, target);
                    copied++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failures.Add(new FileFailure(target, ex.Message));
                }
            }
        }

        return new ApplyResult(copied, failures);
    }

    /// <summary>The art of the catalog's maps that the Default pack has no copy of at all: what a game update
    /// leaves behind when it ships a new map. The opposite of a capture, which replaces the pack with the game
    /// as it is now, applied art and all. A file the pack already holds is never a candidate, whatever its
    /// bytes, and <paramref name="isVanilla"/> is the caller's say on whether the game's copy is the game's own
    /// art rather than something applied over it.</summary>
    public static IReadOnlyList<MissingDefault> FindMissing(
        GameTree tree, MapCatalog catalog, Pack defaultPack, Func<string, bool> isVanilla)
    {
        var missing = new List<MissingDefault>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Consider(GameFolder? folder, string fileName, MapEntry map)
        {
            if (folder is null || !ImageFiles.IsImage(fileName) || folder.FindFile(fileName) is null)
            {
                return;
            }

            var relative = Path.Combine(folder.Name, fileName);

            // Two maps can name the same background slot, so a path is offered once however many maps want it.
            if (!seen.Add(relative))
            {
                return;
            }

            if (defaultPack.FindFolder(folder.Name)?.FindFile(fileName) is null && isVanilla(relative))
            {
                missing.Add(new MissingDefault(relative, map));
            }
        }

        foreach (var map in catalog.Maps)
        {
            var mapFolder = tree.FindFolder(map.FolderName);
            foreach (var file in mapFolder?.Files ?? [])
            {
                Consider(mapFolder, file.Name, map);
            }

            foreach (var slot in map.BackgroundSlots)
            {
                var relative = AssetPath.Background(slot);
                Consider(tree.FindFolder(AssetPath.FolderOf(relative)), Path.GetFileName(relative), map);
            }
        }

        return missing;
    }

    /// <summary>Copies each missing file from the game into packs\Default, adding to the pack and never writing
    /// over it: a file that turned up there since <see cref="FindMissing"/> ran is left as it is.</summary>
    public static AddMissingResult AddMissing(
        string gamePath,
        string libraryPath,
        IReadOnlyList<MissingDefault> missing,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var packRoot = Path.Combine(PackScanner.PacksRoot(libraryPath), Name);
        var copied = 0;
        var failures = new List<FileFailure>();
        var mapsAdded = new List<string>();
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in missing)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(item.Map.DisplayName);
            var target = Path.Combine(packRoot, item.GameRelativePath);
            if (File.Exists(target))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                // overwrite: false, so even a file written between the check and here keeps its bytes.
                File.Copy(Path.Combine(gamePath, item.GameRelativePath), target, overwrite: false);
                copied++;
                if (named.Add(item.Map.DisplayName))
                {
                    mapsAdded.Add(item.Map.DisplayName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new FileFailure(target, ex.Message));
            }
        }

        return new AddMissingResult(mapsAdded, copied, failures);
    }
}
