using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BhMaps.App.Services;
using BhMaps.Core.Imaging;
using BhMaps.Core.Layout;
using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Scanning;
using BhMaps.Core.Settings;
using BhMaps.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BhMaps.App.ViewModels.Pages;

/// <summary>Spec 7.5: one pack, whole. One grid of every map the pack touches, put together with the game's art,
/// plus a tile for each background it ships that no map claims, and the files in it that change nothing in game.
/// A tile opens the drawer, which lists the halves of what the pack holds for that map (addendum F). Every row is
/// shown and nothing is truncated (spec section 2, Packs). The pack comes from
/// <see cref="MainViewModel.NavigateToPack" />, so the title is a pack name rather than a fixed word.</summary>
public partial class PackDetailViewModel : PageViewModel, ITileSized
{
    public const string NoPackText = "No pack is open.";

    public const string NoMapsText = "This pack has no map folders.";

    /// <summary>Spec 5.3: the tip on the disabled Import from pack button.</summary>
    public const string NoOtherPackText = "No other pack to import from";

    /// <summary>Spec 2.6 4.3: the line the page shows for two seconds when Ctrl+V has nothing to paste.</summary>
    public const string NothingCopiedText = "Nothing copied yet";

    /// <summary>The line Ctrl+X shows on the Default pack, whose menu offers no Move line either (spec 7.5: the
    /// Default pack is the game's own files).</summary>
    public const string NoCutFromDefaultText = "Nothing moves out of the Default pack";

    public const string NoCutFromReadOnlyText = "This pack is outside the packs folder, so it is read-only";

    /// <summary>The folder a pack keeps its background images in. Every other folder is a map.</summary>
    private const string BackgroundsFolder = "Backgrounds";

    /// <summary>What a background is: the game ships every one of its background slots as a JPEG.</summary>
    private const string BackgroundExtension = ".jpg";

    private ScanSnapshot? _snapshot;

    /// <summary>The key of the tile the drawer is open on, so a rescan can reopen it on the new snapshot.</summary>
    private string? _openKey;

    /// <summary>Cancels this pack's loads; replaced, never disposed, exactly as PlatformsViewModel does, because
    /// the loads still hold the token.</summary>
    private CancellationTokenSource? _cts;

    /// <summary>"Folder\file.png" for every fully transparent PNG in the pack, as the last look at it found them.
    /// Remove deletes exactly these.</summary>
    private IReadOnlyList<string> _transparentFiles = Array.Empty<string>();

    /// <summary>False while <see cref="Refresh" /> re-resolves the pack, so a rescan rebuilds the page once
    /// instead of twice.</summary>
    private bool _rebuildOnPackChange = true;

    /// <summary>Takes <see cref="ClipboardHint" /> away again two seconds after it was put up.</summary>
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public PackDetailViewModel(MainViewModel shell)
        : base(shell)
    {
        Items = [];
        Subtitle = "";
        TransparentText = "";
        ClipboardHint = "";
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer.Stop();
            ClipboardHint = "";
        };

        TileSize = shell.Services.Settings.PackTileSize;
    }

    /// <summary>The pack the page is showing. Null until the shell navigates to one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(HasPack))]
    [NotifyPropertyChangedFor(nameof(CanImportFromPack))]
    [NotifyPropertyChangedFor(nameof(CanAddImage))]
    [NotifyCanExecuteChangedFor(nameof(AddImageCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportFromPackCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFolderCommand))]
    public partial Pack? Pack { get; set; }

    /// <summary>Spec 5.3: nothing to import from when the library holds only this pack.</summary>
    public bool CanImportFromPack =>
        Pack is { } pack && _snapshot is { } snapshot
        && snapshot.Packs.Any(p => !p.Name.Equals(pack.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A picture can only go into a pack the app writes to: not a discovered pack, which is read-only,
    /// and not Default, which is the game's own files (spec 7.5).</summary>
    public bool CanAddImage =>
        Pack is { } pack && CanRemoveFrom(pack);

    /// <summary>3.7.3: the Add image card while <see cref="CanAddImage" /> holds, otherwise empty. The view puts it
    /// after <see cref="Items" />, apart from them, so nothing that walks the pictures ever meets it.</summary>
    public ObservableCollection<AddImageTile> AddTiles { get; } = [];

    public override string Title => Pack?.Name ?? "Pack";

    public bool HasPack => Pack is not null;

    /// <summary>How big the tiles are drawn, persisted as packTileSize. It sets the target width; how many
    /// tiles a row holds, and the width they end up at, is the justified panel's (wireframe 8.1).</summary>
    [ObservableProperty]
    public partial TileSize TileSize { get; set; }

    /// <summary>What a tile aims for, before the panel shares the row's spare width out over them.</summary>
    public double TargetCardWidth => TileSizes.CardWidth(TileSize);

    /// <summary>3.0: the card's name goes at Small, exactly as the Maps grid does it, because a card that size
    /// has no room for one. The tile's tooltip still carries it.</summary>
    public bool ShowName => TileSize != TileSize.Small;

    /// <summary>The line under the title (3.0): the same two sentences the pack's row on the Packs page carries,
    /// so the page opens saying what the row said. Empty while no pack is open.</summary>
    [ObservableProperty]
    public partial string Subtitle { get; set; }

    /// <summary>The tile the backdrop band draws, which is the first card, so the band is the pack's own face
    /// rather than a second picture to load. Null for a pack with no cards, and the band is then its gradient
    /// alone; the tile's own Preview lands later, and the band's binding follows it in.</summary>
    public PackTileViewModel? BackdropTile => Items.FirstOrDefault();

    /// <summary>Every map the pack touches, composed with the pack's own files over the background the pack ships
    /// for it, or the game's when it ships none (spec 5, addendum F).</summary>
    public ObservableCollection<PackTileViewModel> Items { get; }

    /// <summary>The tile the keyboard is on. Enter opens the drawer for it.</summary>
    [ObservableProperty]
    public partial PackTileViewModel? SelectedTile { get; set; }

    /// <summary>The open drawer, or null when none is open.</summary>
    [ObservableProperty]
    public partial PackDrawerViewModel? Drawer { get; set; }

    /// <summary>"N files change nothing in game" (spec 7.5), or "" while the pack has none. Written only after
    /// the scan of the pack's PNGs finishes, so nothing flashes on a pack that has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransparent))]
    public partial string TransparentText { get; set; }

    public bool HasTransparent => TransparentText.Length > 0;

    /// <summary>"Wharf cut", or "" while the page has nothing to say. Shown for two seconds beside the zoom
    /// slider, so Ctrl+C and Ctrl+X say out loud what they took (spec 2.6 4.3).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClipboardHint))]
    public partial string ClipboardHint { get; set; }

    public bool HasClipboardHint => ClipboardHint.Length > 0;

    /// <summary>The tile the pointer is over wins; the keyboard-focused tile is the fallback (spec 2.6 4.3). The
    /// view knows both, so it hands the page the one it wants before the command runs.</summary>
    public PackTileViewModel? KeyTarget { get; set; }

    /// <summary>The shell's own navigation command. PageViewModel.Shell is protected, so the markup cannot reach
    /// Shell.NavigatePacksCommand directly; this one-line property is the smallest way to bind it.</summary>
    public IRelayCommand BackToPacksCommand => Shell.NavigatePacksCommand;

    public string EmptyText => NoPackText;

    /// <summary>What the grid says when the pack has nothing to show.</summary>
    public string EmptyNote => NoMapsText;

    /// <summary>3.2 P1: the grid is rebuilt for the new mode, and the drawer that was open comes back.</summary>
    protected override void OnPreviewModeChanged() => Rebuild();

    /// <summary>Re-resolves the pack by name against the new snapshot and rebuilds every section from it. A pack
    /// that is no longer in the library was removed underneath the page, so the page goes back to the list.</summary>
    public override void Refresh(ScanSnapshot snapshot)
    {
        _snapshot = snapshot;
        var shown = Pack;
        var current = shown is null ? null : FindPack(snapshot, shown.Name);
        SetPack(current);
        Rebuild();
        if (shown is not null && current is null)
        {
            // Spec 6.5: Remove deletes the pack from the library. Its page has nothing left to show.
            Shell.NavigatePacksCommand.Execute(null);
        }

        // The new snapshot, not the pack, is what decides whether there is another pack to import from.
        OnPropertyChanged(nameof(CanImportFromPack));
        ImportFromPackCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Spec 5: a click, or Enter on the focused tile, opens the drawer. A background tile whose slot no
    /// map names opens a drawer with the file and Open folder and no Apply (decision C-D4).</summary>
    public void Open(PackTileViewModel? tile)
    {
        if (tile is null || _snapshot is not { } snapshot || Pack is not { } pack)
        {
            return;
        }

        Drawer?.Cancel();
        SelectedTile = tile;
        _openKey = tile.Key;
        var preview = tile.Map is { } map
            ? Items.FirstOrDefault(t => t.Key.Equals(map.Key, StringComparison.OrdinalIgnoreCase)) ?? tile
            : tile;
        var status = tile.Map is { } m && snapshot.MapStatuses.TryGetValue(m.FolderName, out var found) ? found : null;
        var drawer = new PackDrawerViewModel(Shell, this, pack, tile.Map, status, preview);
        Drawer = drawer;
        _ = drawer.LoadAsync();
    }

    public void OpenSelected() => Open(SelectedTile);

    /// <summary>Spec 2.6 section 3: every tile has a menu. A map tile leads with the map, a file tile with the
    /// file name, and both end with the line that takes the tile out of the pack. Built when the menu opens, so
    /// it names what the last scan found.</summary>
    public void BuildTileMenu(PackTileViewModel tile)
    {
        if (Pack is not { } pack)
        {
            tile.MenuItems = [];
            return;
        }

        // Nothing comes out of the Default pack, which is the game's own art, or out of a pack found outside packs\,
        // which is read-only: a delete there would fail and still put the map in the game back to default.
        var canRemove = CanRemoveFrom(pack);
        var items = new List<TileMenuCommand>();
        if (tile.Map is { } owner)
        {
            items.Add(TileMenuCommand.Header(owner.DisplayName));
            items.Add(new TileMenuCommand(
                $"Apply to {owner.DisplayName}",
                new AsyncRelayCommand(() => Shell.ApplySetAsync(pack, [owner])),
                IsEnabled: Shell.CanWrite));
        }
        else
        {
            items.Add(TileMenuCommand.Header(tile.Caption));
        }

        if (tile.PicturePath is { } path)
        {
            AddPictureLines(items, tile, pack, path);
        }

        // 3.1: the platform editor belongs to the map, not to a picture, so every map tile offers it, whether or
        // not this pack holds a background for the map. The editor opens on this pack's own pieces, so the line
        // is dead on a pack that holds none for the map and says why rather than opening an empty editor.
        if (tile.Map is { } platformOwner)
        {
            if (tile.PicturePath is null)
            {
                items.Add(TileMenuCommand.Separator());
            }

            // 3.2: the editor opens on this layout's own pieces, so it is this layout's files the pack must hold.
            var hasPlatforms = PackCopier.PlatformFiles(pack, platformOwner)
                .Any(f => platformOwner.LayoutFiles.Contains(f, StringComparer.OrdinalIgnoreCase));
            items.Add(new TileMenuCommand(
                "Edit platforms",
                new AsyncRelayCommand(() => Shell.OpenPlatformEditorAsync([platformOwner], pack)),
                IsEnabled: hasPlatforms,
                ToolTip: hasPlatforms
                    ? null
                    : $"No platform files in this pack for {platformOwner.DisplayName}"));
        }

        items.Add(new TileMenuCommand(
            "Copy to pack...", new AsyncRelayCommand(() => CopyTileAsync(tile, cut: false)), Gesture: "Ctrl+C"));
        if (canRemove)
        {
            items.Add(new TileMenuCommand(
                "Move to pack...", new AsyncRelayCommand(() => CopyTileAsync(tile, cut: true)), Gesture: "Ctrl+X"));
        }

        if (tile.PicturePath is not null || tile.FolderPath is not null)
        {
            items.Add(new TileMenuCommand(
                "Show in folder", new RelayCommand(() => ShowInFolder(tile.PicturePath ?? tile.FolderPath!))));
        }

        if (tile.Map is { } removable && canRemove)
        {
            items.Add(TileMenuCommand.Separator());
            items.Add(new TileMenuCommand(
                $"Delete from {pack.Name}",
                new AsyncRelayCommand(() => DeleteMapFromPackAsync(removable)),
                IsDestructive: true));
        }
        else if (tile.Map is null && tile.PicturePath is { } file && canRemove)
        {
            items.Add(TileMenuCommand.Separator());
            items.Add(new TileMenuCommand(
                "Delete background",
                new AsyncRelayCommand(() => DeleteBackgroundAsync(file, Path.GetFileName(file))),
                IsDestructive: true));
        }

        tile.MenuItems = items;
    }

    private static bool CanRemoveFrom(Pack pack) =>
        !pack.IsDiscovered && !pack.Name.Equals(DefaultPack.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The 2.5 picture lines, in their order: the chooser, every map, then the editor. The per-map
    /// apply of 2.5 is gone: on a map tile Apply to {map} above it already names that map. 3.1 C9: "Edit" says
    /// which half it edits, and Edit platforms follows it from BuildTileMenu on every map tile.</summary>
    private void AddPictureLines(List<TileMenuCommand> items, PackTileViewModel tile, Pack pack, string path)
    {
        var name = Path.GetFileName(path);
        var slot = tile.Map?.BackgroundSlots.FirstOrDefault();
        items.Add(new TileMenuCommand(
            "Apply to a map...", new AsyncRelayCommand(() => ApplyToChosenMapAsync(path, name, pack.Name))));
        items.Add(new TileMenuCommand(
            "Apply to all maps", new AsyncRelayCommand(() => ApplyToAllMapsAsync(path, name, pack.Name))));
        items.Add(TileMenuCommand.Separator());
        items.Add(new TileMenuCommand(
            "Edit background",
            new AsyncRelayCommand(
                () => Shell.OpenBackgroundEditorAsync(new BackgroundEditorRequest(path, pack.Name, slot)))));
    }

    /// <summary>Spec 2.6 4.3: pick the target, then copy or move the tile into it. A copy that clashes offers
    /// Replace once; a move is always inside an undo session, a copy only when it replaces something.</summary>
    private async Task CopyTileAsync(PackTileViewModel tile, bool cut)
    {
        if (Pack is not { } pack)
        {
            return;
        }

        var name = tile.Map?.DisplayName ?? tile.Caption;
        var title = cut ? $"Move {name} to" : $"Copy {name} to";
        if (await Shell.ChoosePackAsync(title, pack) is { } target)
        {
            await PasteIntoAsync(pack, tile, cut, target);
        }
    }

    /// <summary>The write itself, shared by the menu lines and by Ctrl+V (spec 2.6 4.3). What the target already
    /// has is asked about once, before anything is written, so a No leaves the last change and its Undo alone.
    /// A replace is captured for undo because it overwrites what the target held.</summary>
    public async Task PasteIntoAsync(Pack source, PackTileViewModel tile, bool cut, Pack target)
    {
        if (_snapshot is not { } snapshot
            || source.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var catalog = snapshot.Catalog;
        var name = tile.Map?.DisplayName ?? tile.Caption;
        var relative = tile.PicturePath is { } picture && tile.Map is null
            ? Path.Combine(PackCopier.BackgroundsFolder, Path.GetFileName(picture))
            : null;

        // Replacing a map removes the files the target holds for it, which need not be the ones the source is
        // handing over, so those are captured too. A picture tile is one path, the same in either pack.
        IReadOnlyList<string> undoPaths = tile.Map is { } map
            ? [.. PackCopier.TouchedByRemove(source, map, catalog), .. PackCopier.TouchedByCopy(source, target, map, catalog)]
            : [.. PackCopier.Touched(source, [relative!]), .. PackCopier.Touched(target, [relative!])];
        var replace = tile.Map is { } wanted
            ? PackCopier.AlreadyHas(source, target, wanted, catalog)
            : File.Exists(Path.Combine(target.FullPath, relative!));
        if (replace
            && !Shell.Dialogs.Confirm("Replace", $"{target.Name} already has {name}. Replace it?", "Replace"))
        {
            return;
        }

        // A map-select picture the target has for a map it has no such art for is replaced without a question,
        // so it is held for Undo like everything else that overwrites.
        var overwrites = replace || (tile.Map is { } copied
            && PackCopier.OverwritesPicture(source, target, copied, catalog));
        var result = await RunPasteAsync(source, target, tile, catalog, cut, replace, name, cut || overwrites ? undoPaths : null);
        if (result is not null)
        {
            Shell.Dialogs.ShowFailures("Some files could not be copied", result.Failures);
        }
    }

    /// <summary>One attempt. A plain copy that replaces nothing writes outside an undo session and offers the
    /// target instead of Undo (spec 4.2); everything else goes through the library write boundary.</summary>
    private async Task<PackCopyResult?> RunPasteAsync(
        Pack source,
        Pack target,
        PackTileViewModel tile,
        MapCatalog catalog,
        bool cut,
        bool replace,
        string name,
        IReadOnlyList<string>? undoPaths)
    {
        PackCopyResult? result = null;
        var verb = cut ? "Moving" : "Copying";
        var done = cut ? $"{name} moved to {target.Name}" : $"{name} copied to {target.Name}";
        var relative = tile.Map is null && tile.PicturePath is { } picture
            ? Path.Combine(PackCopier.BackgroundsFolder, Path.GetFileName(picture))
            : null;

        Task Work(IProgress<string> progress, CancellationToken ct) => Task.Run(
            () =>
            {
                progress.Report(name);
                result = tile.Map is { } map
                    ? cut
                        ? PackCopier.MoveMap(source, target, map, catalog, replace)
                        : PackCopier.CopyMap(source, target, map, catalog, replace)
                    : cut
                        ? PackCopier.MoveFile(source, target, relative!, replace)
                        : PackCopier.CopyFile(source, target, relative!, replace);
            },
            ct);

        if (undoPaths is not null)
        {
            await Shell.RunLibraryWriteAsync($"{verb} {name}", undoPaths, Work, done);
            return result;
        }

        var ok = await Shell.RunBusyAsync($"{verb} {name}", Work);
        if (ok && result is { Skipped: false })
        {
            // 3.0: the strip offers Cancel, Undo and Retry and nothing else, so the line says where the file
            // landed rather than offering a button to the pack it landed in.
            Shell.Status.Done(done, undoable: false);
        }

        await Shell.RescanAsync();
        return result;
    }

    /// <summary>Ctrl+C and Ctrl+X: the tile is remembered on the shell and the page says so. The Default pack is
    /// the game's own, so nothing is ever cut out of it, exactly as its menu offers no Move line.</summary>
    public void CopyTileToClipboard(PackTileViewModel? tile, bool cut)
    {
        if (tile is null || Pack is not { } pack)
        {
            return;
        }

        if (cut && !CanRemoveFrom(pack))
        {
            ShowHint(pack.IsDiscovered ? NoCutFromReadOnlyText : NoCutFromDefaultText);
            return;
        }

        Shell.PackClipboard = new PackClipboardItem(pack, tile, cut);
        var name = tile.Map?.DisplayName ?? tile.Caption;
        ShowHint(cut ? $"{name} cut" : $"{name} copied");
    }

    /// <summary>Ctrl+V: what the clipboard holds, into this page's pack. Nothing happens when the clipboard is
    /// empty but the line, and nothing at all when the source is this pack.</summary>
    public async Task PasteAsync()
    {
        if (Pack is not { } pack)
        {
            return;
        }

        if (Shell.PackClipboard is not { } held)
        {
            ShowHint(NothingCopiedText);
            return;
        }

        if (!HeldStillThere(held))
        {
            Shell.PackClipboard = null;
            ShowHint(NothingCopiedText);
            return;
        }

        if (held.Source.Name.Equals(pack.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await PasteIntoAsync(held.Source, held.Tile, held.Cut, pack);
        if (held.Cut)
        {
            Shell.PackClipboard = null;
        }
    }

    /// <summary>Whether what the clipboard holds is still on disk. Ctrl+C a tile, remove that pack on the Packs
    /// page, then Ctrl+V somewhere else: the copy names a folder that is gone, and without this the copier throws
    /// and the paste ends in the "Something went wrong" dialog instead of the line that says nothing is copied.</summary>
    private static bool HeldStillThere(PackClipboardItem held)
    {
        if (!Directory.Exists(held.Source.FullPath))
        {
            return false;
        }

        return held.Tile.PicturePath is { } picture
            ? File.Exists(picture)
            : held.Tile.FolderPath is { } folder && Directory.Exists(folder);
    }

    /// <summary>The line, and the timer that takes it away again. One timer, restarted, so two keys in a row do
    /// not leave the first line's tick to clear the second's words.</summary>
    private void ShowHint(string text)
    {
        ClipboardHint = text;
        _hintTimer.Stop();
        _hintTimer.Start();
    }

    /// <summary>Spec 5.3: the window picks what comes over and the shell writes it, as every library write is.</summary>
    [RelayCommand(CanExecute = nameof(CanImportFromPack))]
    private Task ImportFromPackAsync() =>
        Pack is { } pack ? Shell.ImportFromPackAsync(pack) : Task.CompletedTask;

    /// <summary>The Add pictures window with this pack already picked. The import's rescan refreshes the page,
    /// so the new tiles show without anything more here.</summary>
    [RelayCommand(CanExecute = nameof(CanAddImage))]
    private Task AddImageAsync() => AddImagesAsync(null);

    /// <summary>The same window, with files dropped on the page already in its list.</summary>
    public Task AddImagesAsync(IEnumerable<string>? files) =>
        CanAddImage && Pack is { } pack
            ? Shell.OpenAddPicturesAsync(new AddPicturesTarget(AddPicturesTargetKind.None, null), pack.Name, files)
            : Task.CompletedTask;

    [RelayCommand]
    private void CopyTile() => CopyTileToClipboard(KeyTarget ?? SelectedTile, cut: false);

    [RelayCommand]
    private void CutTile() => CopyTileToClipboard(KeyTarget ?? SelectedTile, cut: true);

    [RelayCommand]
    private Task Paste() => PasteAsync();

    /// <summary>Spec 2.6 section 3 item 7: the map's files in this pack, deleted together, and whatever of them
    /// the game is showing put back to default with them, inside one undo session so the confirm is the only
    /// thing standing between the user and getting them back.</summary>
    private Task DeleteMapFromPackAsync(MapEntry map)
    {
        if (Pack is not { } pack || _snapshot is not { } snapshot)
        {
            return Task.CompletedTask;
        }

        var catalog = snapshot.Catalog;
        var status = snapshot.MapStatuses.TryGetValue(map.FolderName, out var found) ? found : null;

        // Only the halves the game is actually showing out of this pack reset: a map wearing this pack's
        // platforms and another pack's picture keeps the picture.
        var platforms = InGameMatch.SetInGame(pack, map.FolderName, status);
        var slots = map.BackgroundSlots
            .Where(slot => InGameMatch.Matches(status, AssetPath.Background(slot), pack.Name))
            .ToList();

        return Shell.DeleteFromLibraryAsync(
            map.DisplayName,
            pack.Name,
            PackCopier.TouchedByRemove(pack, map, catalog),
            () => PackCopier.RemoveMap(pack, map, catalog),
            platforms || slots.Count > 0 ? [new PartReset(map, platforms, slots)] : []);
    }

    /// <summary>Spec 4.1 line 3: the chooser, then the shell's apply on the one map it returned. No confirm,
    /// because one map is one click (spec 4.2).</summary>
    private async Task ApplyToChosenMapAsync(string path, string name, string packName)
    {
        if (await Shell.ChooseMapAsync(path, name) is { } map)
        {
            await Shell.ApplyPictureAsync(path, [map], name, packName);
        }
    }

    /// <summary>Spec 4.1 line 4: the shell's own apply over every map, which brings the
    /// "Apply {name} to these {N} maps?" confirm, the undo snapshot and the done line with it.</summary>
    private Task ApplyToAllMapsAsync(string path, string name, string packName) =>
        Shell.Snapshot is { } snapshot
            ? Shell.ApplyPictureAsync(path, snapshot.Catalog.Maps, name, packName)
            : Task.CompletedTask;

    private void ShowInFolder(string path)
    {
        if (ExplorerLauncher.Reveal(path) is { } error)
        {
            Shell.Dialogs.Error("Could not show the file", error);
        }
    }

    /// <summary>Spec 4.1 line 8: the pack's picture deleted, and every map the game is showing it on put back to
    /// default with it. The packs-root guard is why this is not one File.Delete: PackCopier works inside the pack
    /// folder the scan found, so a path outside packs\ never reaches a delete.</summary>
    private Task DeleteBackgroundAsync(string path, string name)
    {
        if (Pack is not { } pack || _snapshot is not { } snapshot)
        {
            return Task.CompletedTask;
        }

        var packsRoot = Path.GetFullPath(PackScanner.PacksRoot(Shell.Services.LibraryPath))
            + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(packsRoot, StringComparison.OrdinalIgnoreCase))
        {
            Shell.Dialogs.ShowFailures(
                "Some files could not be deleted", [new FileFailure(path, "Not a file in the library.")]);
            return Task.CompletedTask;
        }

        // A map resets when the scan says this pack's copy of the slot is the file in the game, and also when the
        // custom picture this file is has that slot in game: two packs shipping the same picture leave the scan
        // naming either of them, and the map is showing this file whichever it named.
        var full = Path.GetFullPath(path);
        var picture = snapshot.CustomPictures.FirstOrDefault(p => p.LibraryPaths.Any(
            libraryPath => Path.GetFullPath(libraryPath).Equals(full, StringComparison.OrdinalIgnoreCase)));
        var resets = new List<PartReset>();
        foreach (var map in snapshot.Catalog.Maps)
        {
            var status = snapshot.MapStatuses.TryGetValue(map.FolderName, out var found) ? found : null;
            var slots = map.BackgroundSlots
                .Where(slot => Path.GetFileName(AssetPath.Background(slot))
                    .Equals(name, StringComparison.OrdinalIgnoreCase))
                .Where(slot => InGameMatch.Matches(status, AssetPath.Background(slot), pack.Name)
                    || (picture?.InGameSlots.Contains(name, StringComparer.OrdinalIgnoreCase) ?? false))
                .ToList();
            if (slots.Count > 0)
            {
                resets.Add(new PartReset(map, false, slots));
            }
        }

        return Shell.DeleteFromLibraryAsync(
            name,
            pack.Name,
            PackCopier.Touched(pack, [Path.Combine(PackCopier.BackgroundsFolder, name)]),
            () => PackCopier.RemoveBackground(pack, name),
            resets);
    }

    /// <summary>A command as well as a method: C7 binds Escape to CloseDrawerCommand, and a KeyBinding whose
    /// Command resolves to null fails silently.</summary>
    [RelayCommand]
    public void CloseDrawer()
    {
        Drawer?.Cancel();
        Drawer = null;
        _openKey = null;
    }

    /// <summary>Spec 6.5, reusing the Packs page's own apply so there is one implementation of it and one
    /// game-write boundary behind it.</summary>
    [RelayCommand(CanExecute = nameof(HasPack))]
    private Task ApplyAllAsync() =>
        Pack is { } pack ? Shell.Packs.ApplyAllAsync(pack) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasPack))]
    private void OpenFolder()
    {
        if (Pack is { } pack)
        {
            OpenInExplorer(pack.FolderPath);
        }
    }

    /// <summary>3.1 C8: puts the note away for this pack at the count it says now. A pack that gains or loses a
    /// transparent file is a different note, so it comes back on its own; a pack that stays as it is keeps it
    /// away across restarts, which is why the count rather than the name is what is stored.</summary>
    [RelayCommand]
    private void DismissTransparent()
    {
        if (Pack is not { } pack || _transparentFiles.Count == 0)
        {
            return;
        }

        var notes = new Dictionary<string, int>(
            Shell.Services.Settings.DismissedTransparent, StringComparer.OrdinalIgnoreCase)
        {
            [pack.Name] = _transparentFiles.Count,
        };

        Shell.Services.UpdateSettings(Shell.Services.Settings with { DismissedTransparentNotes = notes });
        TransparentText = "";
    }

    /// <summary>Spec 6.5: deletes the flagged PNGs from the pack after a confirm that names how many. A
    /// library-only write, so it takes no undo snapshot; the rescan afterwards is what rebuilds the page.</summary>
    [RelayCommand]
    private async Task RemoveTransparentAsync()
    {
        if (Pack is not { } pack || _transparentFiles.Count == 0)
        {
            return;
        }

        var files = _transparentFiles;
        if (!Shell.Dialogs.Confirm("Remove files", RemoveQuestion(files.Count, pack.Name), "Remove", destructive: true))
        {
            return;
        }

        var root = pack.FullPath;
        var failures = new List<FileFailure>();
        var removed = 0;
        var ok = await Shell.RunBusyAsync(
            "Removing transparent files",
            (progress, ct) => Task.Run(() => { removed = RemoveTransparent(root, files, failures, progress, ct); }, ct));
        if (failures.Count > 0)
        {
            Shell.Dialogs.ShowFailures("Some files could not be removed", failures);
        }

        if (ok)
        {
            Shell.Status.Done($"Removed {PackRowViewModel.Plural(removed, "file")}.", undoable: false);
        }

        await Shell.RescanAsync();
    }

    /// <summary>Deletes those of the given paths, relative to the pack's own folder, that are still transparent:
    /// the list is as old as the last scan, and a piece drawn on since then has no way back. A file that will not go
    /// is reported and the rest still go. Returns how many went.</summary>
    private static int RemoveTransparent(
        string root,
        IReadOnlyList<string> relativePaths,
        List<FileFailure> failures,
        IProgress<string> progress,
        CancellationToken ct)
    {
        var removed = 0;
        foreach (var relativePath in relativePaths)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(relativePath);
            var path = Path.Combine(root, relativePath);
            try
            {
                var transparent = TransparentPng.Read(path);
                if (transparent == true)
                {
                    FileOps.Delete(path);
                    removed++;
                }
                else if (transparent is null && File.Exists(path))
                {
                    failures.Add(new FileFailure(path, "The file could not be read."));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new FileFailure(path, ex.Message));
            }
        }

        return removed;
    }

    private static Pack? FindPack(ScanSnapshot snapshot, string name) =>
        snapshot.Packs.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets the pack without rebuilding, for the one caller that rebuilds itself.</summary>
    private void SetPack(Pack? pack)
    {
        _rebuildOnPackChange = false;
        Pack = pack;
        _rebuildOnPackChange = true;
    }

    partial void OnPackChanged(Pack? value)
    {
        if (CanAddImage && AddTiles.Count == 0)
        {
            AddTiles.Add(AddImageTile.Instance);
        }
        else if (!CanAddImage && AddTiles.Count > 0)
        {
            AddTiles.Clear();
        }

        if (_rebuildOnPackChange)
        {
            Rebuild();
        }
    }

    partial void OnTileSizeChanged(TileSize value)
    {
        if (Shell.Services.Settings.PackTileSize != value)
        {
            Shell.Services.UpdateSettings(Shell.Services.Settings with { PackTileSize = value });
        }

        OnPropertyChanged(nameof(TargetCardWidth));
        OnPropertyChanged(nameof(ShowName));
    }

    /// <summary>Throws away the previous pack's loads and starts this one's. The grid is built from the current
    /// snapshot, so a rescan and a change of pack take the same path.</summary>
    private void Rebuild()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var reopen = _openKey;
        CloseDrawer();
        SelectedTile = null;

        // The pointer is over nothing the new grid holds: a tile left over from the previous pack would pair the
        // wrong pack with it on the next Ctrl+C, and MouseLeave never comes for a container that is gone.
        KeyTarget = null;
        Items.Clear();
        _transparentFiles = Array.Empty<string>();
        TransparentText = "";
        Subtitle = "";
        OnPropertyChanged(nameof(BackdropTile));
        if (_snapshot is not { } snapshot || Pack is not { } pack)
        {
            return;
        }

        // 3.0: the same sentences the Packs row carries, built from the same two helpers, so the page and the
        // list cannot drift apart. The applied record is read here because Rebuild is what a rescan ends with.
        var (mapCount, backgroundCount) = PackRowViewModel.Counts(pack);
        var appliedMaps = AppliedRecord.Load(AppliedRecord.PathFor(Shell.Services.AppDataDir))
            .MapsPerPack(MapFolders.Of(snapshot.Catalog.Maps));
        Subtitle = PackRowViewModel.Describe(
            pack.Name, mapCount, backgroundCount,
            appliedMaps.TryGetValue(pack.Name, out var count) ? count : 0);

        foreach (var map in MapsIn(snapshot.Catalog, pack))
        {
            Items.Add(new PackTileViewModel(
                map.Key, map.DisplayName, map, null, MapCompositor.CardWidth, MapCompositor.CardHeight)
            { FolderPath = pack.FindFolder(map.FolderName)?.FullPath });
        }

        // .jpg only: the game's backgrounds are all JPEGs, so a PNG in the folder fills no slot and belongs in
        // the transparent-files line instead. A background whose slot a map in the grid already covers is drawn
        // by that map's own tile, so only the orphans get a tile of their own, captioned by file name.
        foreach (var file in pack.FindFolder(BackgroundsFolder)?.Files ?? Array.Empty<GameFile>())
        {
            if (!Path.GetExtension(file.Name).Equals(BackgroundExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var owner = PackCopier.MapForSlot(snapshot.Catalog, file.Name);
            if (owner is null)
            {
                Items.Add(new PackTileViewModel(
                    file.Name, file.Name, null, file, MapCompositor.CardWidth, MapCompositor.CardHeight)
                { PicturePath = file.FullPath });
            }
            else
            {
                // 3.2: the background is the folder's, so every layout tile of the folder carries it.
                List<PackTileViewModel> tiles =
                [
                    .. Items.Where(t => t.Map is { } m
                        && m.FolderName.Equals(owner.FolderName, StringComparison.OrdinalIgnoreCase)),
                ];
                if (tiles.Count == 0)
                {
                    var layouts = snapshot.Catalog.LayoutsOf(owner.FolderName);
                    foreach (var layout in layouts.Count > 0 ? layouts : [owner])
                    {
                        var tile = new PackTileViewModel(
                            layout.Key, layout.DisplayName, layout, null,
                            MapCompositor.CardWidth, MapCompositor.CardHeight)
                        { FolderPath = pack.FindFolder(owner.FolderName)?.FullPath };
                        Items.Add(tile);
                        tiles.Add(tile);
                    }
                }

                foreach (var tile in tiles)
                {
                    tile.PicturePath = file.FullPath;
                }
            }
        }

        // 3.2 P1: the switch keeps the tiles of one kind. Platforms keeps the layouts the pack has platform files
        // for; Backgrounds keeps the tiles that carry one of the pack's background pictures.
        var mode = Shell.PreviewMode;
        foreach (var tile in Items.ToList())
        {
            var keep = mode switch
            {
                PreviewMode.Platforms => tile.Map is { } map && pack.FindFolder(map.FolderName) is { Files.Count: > 0 },
                PreviewMode.Backgrounds => tile.PicturePath is not null,
                _ => true,
            };
            if (!keep)
            {
                Items.Remove(tile);
            }
        }

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(BackdropTile));
        Load([.. Items], pack, _cts.Token);
        LoadTransparent(pack, _cts.Token);

        // A rescan follows every write, so the drawer that started the write comes back on the new snapshot.
        if (reopen is not null)
        {
            Open(Items.FirstOrDefault(t => t.Key.Equals(reopen, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>The maps the pack touches: the catalog maps it has at least one file for. A pack folder that is
    /// not a map, such as a theme folder other maps borrow from (spec 4), is not one of them. 3.2: one per layout,
    /// so a folder with two layouts is two tiles, each drawing its own layout.</summary>
    private static IEnumerable<MapEntry> MapsIn(MapCatalog catalog, Pack pack) =>
        catalog.Layouts.Where(map => pack.FindFolder(map.FolderName) is { Files.Count: > 0 });

    /// <summary>Fills the tiles in view order, a few at a time, so the render threads work down the page.
    /// Fire and forget, like PlatformsViewModel.LoadSelected.</summary>
    private async void Load(
        IReadOnlyList<PackTileViewModel> tiles,
        Pack pack,
        CancellationToken ct)
    {
        try
        {
            await InOrder.LoadAsync(
                tiles,
                async tile =>
                {
                    if (tile.Map is not null)
                    {
                        tile.Preview = await ComposeAsync(tile, pack, ct);
                    }
                    else if (tile.File is { } file)
                    {
                        tile.Preview = await Shell.Services.Thumbnails.GetAsync(file.FullPath, file.MtimeTicks, ct);
                    }
                },
                ct);
        }
        catch (OperationCanceledException)
        {
            // Superseded by another pack or by a rescan.
        }
    }

    /// <summary>Spec 7.5 and A6: the pack's fully transparent PNGs. Decoding every PNG in a pack is far too much
    /// work for the UI thread, so it runs on the pool and the line appears when it is done.</summary>
    private async void LoadTransparent(Pack pack, CancellationToken ct)
    {
        try
        {
            var files = await Task.Run(() => PlatformSetApplier.TransparentFiles(pack, ct), ct);
            ct.ThrowIfCancellationRequested();
            _transparentFiles = files;
            TransparentText = Shell.Services.Settings.IsTransparentNoteDismissed(pack.Name, files.Count)
                ? ""
                : TransparentLine(files.Count);
        }
        catch (OperationCanceledException)
        {
            // Superseded by another pack or by a rescan.
        }
    }

    /// <summary>Spec 7.5's line, verbatim. The verb inflects with the noun, so this is not PackRowViewModel's
    /// plural with a suffix.</summary>
    private static string TransparentLine(int count) => count switch
    {
        0 => "",
        1 => "1 file changes nothing in game",
        _ => $"{count} files change nothing in game",
    };

    /// <summary>The confirm, which names the count. Written out twice rather than assembled, because the pronoun
    /// and both verbs inflect with it and "1 file ... They are" is what the running app showed before this.</summary>
    private static string RemoveQuestion(int count, string packName) => count == 1
        ? $"Remove 1 file from pack '{packName}'? It is fully transparent and changes nothing in game. This cannot be undone."
        : $"Remove {count} files from pack '{packName}'? They are fully transparent and change nothing in game. This cannot be undone.";

    /// <summary>The map drawn from the pack's own files through the preview cache, so the render is queued on a
    /// render thread and kept on disk. AssetSources takes the pack as its second source, which means the pack's
    /// background when it ships one and the game's otherwise: what the pack put together looks like in game. A
    /// preview that cannot be composed falls back to a plain file tile; it is a picture, never an error dialog.</summary>
    private async Task<ImageSource?> ComposeAsync(PackTileViewModel tile, Pack pack, CancellationToken ct)
    {
        // Spec 3.6: with no level data there are no camera bounds and no platform tree, so there is nothing to
        // compose, and the pack's own art is the only picture of the map there is.
        if (_snapshot?.Catalog.HasLevelData == true)
        {
            try
            {
                var sources = new AssetSources(Shell.Services.GamePath, pack.FullPath);
                var mode = Shell.PreviewMode;
                var path = await Task.Run(
                    () => Shell.Services.Previews.GetOrRenderAsync(
                        tile.Map!.BaseLevel, tile.ComposeWidth, tile.ComposeHeight, sources, ct, mode: mode),
                    ct);
                if (await Task.Run(() => LoadPreview(path), ct) is { } preview)
                {
                    return preview;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
            {
                // A file that vanished between the scan and the render costs this tile its composite, nothing more.
            }
        }

        var folder = pack.FindFolder(tile.Map!.FolderName);
        var file = folder is null ? null : ThumbnailProvider.PickRepresentative(folder);
        return file is null ? null : await Shell.Services.Thumbnails.GetAsync(file.FullPath, file.MtimeTicks, ct);
    }

    /// <summary>Decodes a cached preview at its own size and freezes it, so it can cross to the UI thread.</summary>
    private static ImageSource? LoadPreview(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
        {
            return null;
        }
    }

    private void OpenInExplorer(string path)
    {
        if (ExplorerLauncher.Open(path) is { } error)
        {
            Shell.Dialogs.Error("Could not open the folder", error);
        }
    }
}

/// <summary>One tile of pack detail's single grid: a map the pack touches, drawn put together or with the
/// background dropped, or one of the pack's own background pictures (decision C-D3).</summary>
public partial class PackTileViewModel : ObservableObject
{
    public PackTileViewModel(
        string key, string caption, MapEntry? map, GameFile? file, int composeWidth, int composeHeight)
    {
        Key = key;
        Caption = caption;
        Map = map;
        File = file;
        ComposeWidth = composeWidth;
        ComposeHeight = composeHeight;
    }

    /// <summary>The map's folder name, or the background's file name. What a reopen after a rescan matches on.</summary>
    public string Key { get; }

    public string Caption { get; }

    public MapEntry? Map { get; }

    public GameFile? File { get; }

    /// <summary>No map owns this picture, so the caption is a file name and the markup draws it in Geist Mono.</summary>
    public bool IsFileTile => Map is null;

    public int ComposeWidth { get; }

    public int ComposeHeight { get; }

    [ObservableProperty]
    public partial ImageSource? Preview { get; set; }

    /// <summary>The lines of this tile's menu (spec 4.1), filled by PackDetailViewModel.BuildTileMenu when the
    /// menu opens. Built then and not before, because there is one of these per tile.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TileMenuCommand> MenuItems { get; set; } = [];

    /// <summary>The picture the tile is about: the pack's own file for an orphan, or the pack's copy of the map's
    /// background slot. Null on a tile whose map the pack has no background for.</summary>
    public string? PicturePath { get; set; }

    /// <summary>The map's folder inside the pack, so Show in folder on a map tile has something to open. Null on
    /// a file tile, whose picture is what Show in folder reveals.</summary>
    public string? FolderPath { get; set; }
}

/// <summary>3.7.3: the card after the pictures that opens the Add pictures window. It is not a picture, so it
/// is never the selection, the key target or a menu's tile.</summary>
public sealed class AddImageTile
{
    public static readonly AddImageTile Instance = new();

    private AddImageTile()
    {
    }

    public string Caption => "Add image";
}
