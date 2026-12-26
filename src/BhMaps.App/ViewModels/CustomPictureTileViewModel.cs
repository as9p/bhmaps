using System.Windows.Input;
using BhMaps.App.Services;
using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Scanning;
using BhMaps.Core.Storage;
using CommunityToolkit.Mvvm.Input;

namespace BhMaps.App.ViewModels;

/// <summary>One custom picture, which belongs to no map: its Apply is always a choice (spec 4), so the hover
/// button opens the menu. Delete background deletes every copy of it in the packs and puts the maps the game is
/// showing it on back to default, so it is the one destructive action on this page and it confirms first.</summary>
public sealed partial class CustomPictureTileViewModel : PictureTileViewModel
{
    private readonly CustomPicture _picture;

    public CustomPictureTileViewModel(MainViewModel shell, CustomPicture picture, string subtitle)
        : this(shell, picture, subtitle, null, null, picture.InGameSlots.Count > 0)
    {
    }

    /// <summary>The rows page's and the map panel's form: the same picture, offered for one map's slot, so the
    /// hover button applies in a click and the menu is what the button cannot do.</summary>
    public CustomPictureTileViewModel(
        MainViewModel shell, CustomPicture picture, string subtitle, MapEntry? map, string? slot, bool inGame)
        : base(
            shell,
            picture.Name,
            subtitle,
            // Empty only for the picture SourcePath calls impossible, and then every action on the tile reports a
            // file that is not there rather than throwing on a path nobody could resolve.
            SourcePath(picture, shell.Services.GamePath) ?? "",
            picture.PackName,
            inGame)
    {
        _picture = picture;
        Map = map;
        Slot = slot;
    }

    /// <summary>The map this tile offers the picture for, or null on a tile that names no map.</summary>
    public MapEntry? Map { get; }

    /// <summary>The background slot the apply writes, or null with no map. The apply still writes every slot the
    /// map names; this is what the editor opens on.</summary>
    public string? Slot { get; }

    /// <summary>The file a custom picture is: its first copy in the library, or the game's own copy of the first
    /// slot it fills when the library has none. A slot resolves through <see cref="AssetPath" />, because a slot
    /// borrowed from a theme folder through "../" is not under Backgrounds at all. Null when the picture names
    /// neither, which a scan should not produce and which a write refuses rather than guessing at a path. Shared
    /// with the Maps page's Apply picture menu, so a tile and that menu cannot apply different files.</summary>
    public static string? SourcePath(CustomPicture picture, string gamePath) =>
        picture.LibraryPaths.Count > 0
            ? picture.LibraryPaths[0]
            : picture.InGameSlots.Count > 0
                ? Path.Combine(gamePath, AssetPath.Background(picture.InGameSlots[0]))
                : null;

    public override string ApplyText => Map is null ? "Apply to..." : "Apply";

    public override bool ShowChevron => Map is null;

    public override ICommand? ApplyCommand => Map is null ? null : ApplyToMapCommand;

    /// <summary>False for a picture that is only in the game folder, which is offered Save to Custom Pack
    /// instead of Delete background.</summary>
    private bool InLibrary => _picture.LibraryPaths.Count > 0;

    /// <summary>False for a picture whose every copy is in a pack outside packs\, which is read-only.</summary>
    private bool CanChange => _picture.LibraryPaths.Any(
        path => _picture.ReadOnlyPaths?.Contains(path, StringComparer.OrdinalIgnoreCase) != true);

    public override void RebuildMenu()
    {
        // No "Apply to <map>": a tile that names a map carries the Apply button, and a menu holds only what the
        // tile cannot do on its own (spec 9).
        var items = new List<TileMenuCommand> { TileMenuCommand.Header(Title, MenuDetail()) };
        items.Add(new TileMenuCommand("Apply to a map...", ApplyToChosenMapCommand));
        items.Add(new TileMenuCommand("Apply to all maps", ApplyToAllCommand));
        items.Add(new TileMenuCommand("Edit", EditCommand));
        items.Add(new TileMenuCommand("Show in folder", ShowInFolderCommand));
        if (InLibrary && CanChange)
        {
            // A picture that is only in the game folder has no library file to rename, so the name it shows is
            // the game's own file name until it is saved into a pack.
            items.Add(new TileMenuCommand("Rename", RenameCommand));

            // Last, behind a rule and in the destructive colour: it deletes files, and the pointer should not
            // have to pass over it to reach another line.
            items.Add(TileMenuCommand.Separator());
            items.Add(new TileMenuCommand("Delete background", DeleteCommand, IsDestructive: true));
        }
        else if (!InLibrary)
        {
            items.Add(new TileMenuCommand("Save to Custom Pack", SaveToLibraryCommand));
        }

        MenuItems = items;
    }

    /// <summary>The header's second line: the pack the picture lives in, and the map the game is showing it on.
    /// A picture that is only in the game folder is in no pack, so that is the whole line.</summary>
    private string? MenuDetail()
    {
        if (!InLibrary)
        {
            return "In game only";
        }

        var parts = new List<string>();
        if (PackName is { } pack)
        {
            parts.Add(pack);
        }

        if (_picture.InGameSlots.Count > 0 && OnMapsText(_picture.InGameSlots[0]) is { } on)
        {
            parts.Add(on);
        }

        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }

    /// <summary>"on Brawlhaven", or "on Brawlhaven and 2 more" when the slot belongs to several maps. Null when
    /// no catalog map names the slot, which is what a scan that has not run yet looks like.</summary>
    private string? OnMapsText(string slotFile)
    {
        if (Shell.Snapshot is not { } snapshot)
        {
            return null;
        }

        var maps = snapshot.Catalog.Maps
            .Where(m => m.BackgroundSlots.Any(slot => Path.GetFileName(AssetPath.Background(slot))
                .Equals(slotFile, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return maps.Count switch
        {
            0 => null,
            1 => $"on {maps[0].DisplayName}",
            _ => $"on {maps[0].DisplayName} and {maps.Count - 1} more",
        };
    }

    // The picture's own name, not the file it happens to be stored as, is what the done line reports (spec 2.2).
    [RelayCommand]
    private Task ApplyToMapAsync() =>
        Map is { } map
            ? Shell.ApplyPictureAsync(FullPath, [map], _picture.Name, _picture.PackName)
            : Task.CompletedTask;

    /// <summary>Spec 4.4: the chooser in map mode, then the shell's apply on the one map it returned.</summary>
    [RelayCommand]
    private async Task ApplyToChosenMapAsync()
    {
        if (await Shell.ChooseMapAsync(FullPath, _picture.Name) is { } map)
        {
            await Shell.ApplyPictureAsync(
                FullPath, [map], _picture.Name, _picture.PackName);
        }
    }

    [RelayCommand]
    private Task ApplyToAllAsync() =>
        Shell.Snapshot is { } snapshot
            ? Shell.ApplyPictureAsync(FullPath, snapshot.Catalog.Maps, _picture.Name, _picture.PackName)
            : Task.CompletedTask;

    [RelayCommand]
    private Task EditAsync() => Shell.OpenBackgroundEditorAsync(new BackgroundEditorRequest(FullPath, PackName, Slot));

    [RelayCommand]
    private void ShowInFolder()
    {
        if (ExplorerLauncher.Reveal(FullPath) is { } error)
        {
            Shell.Dialogs.Error("Could not show the file", error);
        }
    }

    /// <summary>Every copy of the picture in the library, deleted together, and every map the game is showing it
    /// on put back to default with them. A copy goes out through the pack that holds it, so that pack's edit
    /// record loses the entry with the file; a copy in no scanned pack is deleted on its own, behind the
    /// packs-root guard that is the reason this is not one File.Delete.</summary>
    [RelayCommand]
    private Task DeleteAsync()
    {
        if (Shell.Snapshot is not { } snapshot)
        {
            return Task.CompletedTask;
        }

        var packsRoot = Path.GetFullPath(PackScanner.PacksRoot(Shell.Services.LibraryPath))
            + Path.DirectorySeparatorChar;
        var libraryPath = Shell.Services.LibraryPath;
        var copies = _picture.LibraryPaths
            .Select(path => (
                Path: path,
                Pack: PackOf(snapshot, path),
                InLibrary: Path.GetFullPath(path).StartsWith(packsRoot, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var undoPaths = copies
            .Where(copy => copy.InLibrary)
            .SelectMany(copy => copy.Pack is { } pack
                ? PackCopier.Touched(pack, [Path.Combine(PackCopier.BackgroundsFolder, Path.GetFileName(copy.Path))])
                : [Path.GetRelativePath(libraryPath, copy.Path)])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Every map whose slots the game is filling with this picture, each with the slots it fills, so a map
        // that shows it in one slot and something else in another keeps the other.
        var resets = snapshot.Catalog.Maps
            .Select(map => new PartReset(map, false, [.. map.BackgroundSlots.Where(InGameSlot)]))
            .Where(reset => reset.Slots.Count > 0)
            .ToList();

        return Shell.DeleteFromLibraryAsync(
            Title,
            PackName ?? BackgroundEditorViewModel.DefaultPackName,
            undoPaths,
            () => Delete(copies),
            resets);
    }

    /// <summary>True when the game is showing this picture in that slot, as the last scan measured it. A slot
    /// borrowed from a theme folder through "../" resolves first, because InGameSlots holds file names.</summary>
    private bool InGameSlot(string slot) =>
        _picture.InGameSlots.Contains(
            Path.GetFileName(AssetPath.Background(slot)), StringComparer.OrdinalIgnoreCase);

    /// <summary>The scanned pack a library copy sits in, or null for a file under packs\ that no scanned pack
    /// claims, which is what a folder added since the last scan looks like.</summary>
    private static Pack? PackOf(ScanSnapshot snapshot, string path) =>
        snapshot.Packs.FirstOrDefault(pack => Path.GetFullPath(path).StartsWith(
            Path.GetFullPath(pack.FullPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>The delete itself, off the UI thread. A path the guard refused is reported rather than silently
    /// skipped, so a picture the scan found outside packs\ says so instead of looking deleted.</summary>
    private static PackCopyResult Delete(IReadOnlyList<(string Path, Pack? Pack, bool InLibrary)> copies)
    {
        var removed = new List<string>();
        var failures = new List<FileFailure>();
        foreach (var (path, pack, inLibrary) in copies)
        {
            if (!inLibrary)
            {
                failures.Add(new FileFailure(path, "Not a file in the library."));
                continue;
            }

            if (pack is not null)
            {
                var result = PackCopier.RemoveBackground(pack, Path.GetFileName(path));
                removed.AddRange(result.Removed);
                failures.AddRange(result.Failures);
                continue;
            }

            try
            {
                FileOps.Delete(path);
                removed.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new FileFailure(path, ex.Message));
            }
        }

        return new PackCopyResult([], removed, false, failures);
    }

    /// <summary>The picture's name is the name of its file, so renaming it moves every copy the library holds and
    /// points the applied record at the new path, which is what keeps "on Brawlhaven" under the tile it belongs
    /// to. A library-only change: the game keeps the bytes it was given, so nothing here is a game write.</summary>
    [RelayCommand]
    private async Task RenameAsync()
    {
        var typed = Shell.Dialogs.PromptText(
            "Rename picture",
            "The new name shows on its tile and on the maps it is on.",
            Title);
        if (string.IsNullOrWhiteSpace(typed))
        {
            return;
        }

        var picture = _picture;
        var libraryPath = Shell.Services.LibraryPath;
        var recordPath = AppliedRecord.PathFor(Shell.Services.AppDataDir);
        PictureRenameResult? result = null;
        var ok = await Shell.RunBusyAsync(
            $"Renaming {Title}",
            (_, _) => Task.Run(() =>
            {
                result = CustomPictureLibrary.Rename(picture, typed);
                foreach (var renamed in result.Renamed)
                {
                    AppliedRecord.Renamed(recordPath, libraryPath, renamed.From, renamed.To);
                }
            }));

        if (result is { Failures.Count: > 0 })
        {
            Shell.Dialogs.ShowFailures("The picture could not be renamed", result.Failures);
        }

        // Only a copy that really moved changes what a scan would find, so the name it already had costs no rescan.
        if (ok && result is { Renamed.Count: > 0 })
        {
            Shell.Status.Done(
                $"Renamed to {Path.GetFileNameWithoutExtension(result.Renamed[0].To)}.", undoable: false);
            await Shell.RescanAsync();
        }
    }

    [RelayCommand]
    private async Task SaveToLibraryAsync()
    {
        var source = FullPath;
        var library = Shell.Services.LibraryPath;
        var pack = BackgroundEditorViewModel.DefaultPackName;

        // The pack may hold another picture under this name, and an import writes over it.
        var name = PictureNames.Unique(
            PictureImporter.TargetFileName(source), PictureImporter.ExistingNames(library, pack));
        PictureImportResult? result = null;
        var ok = await Shell.RunBusyAsync(
            $"Importing into {pack}",
            (progress, ct) => Task.Run(
                () => { result = PictureImporter.Import([source], library, pack, PictureFit.Fill, progress, ct, [name]); },
                ct));

        if (result is not null)
        {
            Shell.Dialogs.ShowFailures("The picture could not be saved", result.Failures);
        }

        // Only a copy that landed changes what a scan would find, so a cancelled or failed import costs no rescan.
        if (ok && result is { Copied: > 0 })
        {
            Shell.Status.Done($"Saved {Title} into {pack}.", undoable: false);
            await Shell.RescanAsync();
        }
    }
}
