using BhMaps.App.ViewModels;
using BhMaps.App.ViewModels.Pages;
using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Scanning;
using BhMaps.Core.Status;
using BhMaps.Core.Storage;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>What travels with a map or a picture when it is copied, moved, replaced, renamed or exported: the
/// edit records, the map-select pictures and the applied record, and what must be left alone.</summary>
public class PackRecordTests
{
    private const string Shared = "BG_Shared.jpg";

    private static readonly string SharedKey = Path.Combine("Backgrounds", Shared);

    private static readonly string GroveKey = Path.Combine("Backgrounds", "BG_Grove.jpg");

    private static LevelDesc Level(string folder, params string[] slots) =>
        new(folder, folder, new CameraBounds(0, 0, 100, 50), [.. slots.Select(s => new LevelBackground(s, null, null))], []);

    /// <summary>Grove owns the shared slot, because it comes first; Wharf names it too. Each has a map-select
    /// picture of its own.</summary>
    private static MapCatalog Catalog() => MapCatalog.Build(new LevelDataModel(
        [Level("Grove", "BG_Grove.jpg", Shared), Level("Wharf", "BG_Wharf.jpg", Shared)],
        [new LevelType("Grove", "Grove", false, false, "Grove.jpg"), new LevelType("Wharf", "Wharf", false, false, "Wharf.jpg")],
        [],
        DateTimeOffset.UnixEpoch));

    private static Pack Scan(string lib, string name) => PackScanner.ScanAll(lib).Single(p => p.Name == name);

    private static string Lib(TempDir tmp) => Path.Combine(tmp.Path, "lib");

    private static FakeGameTree Pack(TempDir tmp, string name) =>
        new(Path.Combine(Lib(tmp), "packs", name));

    private static string Picture(string root, string name, string content)
    {
        var path = Path.Combine(root, "images", "thumbnails", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static void Background(string packRoot, string key, double darken)
    {
        var record = BackgroundEditRecord.Load(packRoot);
        record.Set(key, new BackgroundSlotEntry { Picture = "p.jpg", Darken = darken });
        record.Save(packRoot);
    }

    [Fact]
    public void RemoveMapKeepsWhatTheEditorKnowsAboutABackgroundAnotherMapOwns()
    {
        using var tmp = new TempDir();
        Pack(tmp, "Mine").File("Wharf", "w.png", "w").File("Backgrounds", Shared, "bg");
        var pack = Scan(Lib(tmp), "Mine");
        Background(pack.FullPath, SharedKey, 0.4);

        PackCopier.RemoveMap(pack, Catalog().Maps.Single(m => m.FolderName == "Wharf"), Catalog());

        Assert.True(File.Exists(Path.Combine(pack.FullPath, SharedKey)));
        Assert.Equal(0.4, BackgroundEditRecord.Load(pack.FullPath).Entry(SharedKey)?.Darken);
    }

    [Fact]
    public void ReplacingAPictureThatWasNeverEditedDropsTheOldPicturesValues()
    {
        using var tmp = new TempDir();
        Pack(tmp, "From").File("Backgrounds", "BG_Grove.jpg", "new");
        Pack(tmp, "To").File("Backgrounds", "BG_Grove.jpg", "old");
        var to = Scan(Lib(tmp), "To");
        Background(to.FullPath, GroveKey, 0.4);

        PackCopier.CopyFile(Scan(Lib(tmp), "From"), to, GroveKey, replace: true);

        Assert.Equal("new", File.ReadAllText(Path.Combine(to.FullPath, GroveKey)));
        Assert.Null(BackgroundEditRecord.Load(to.FullPath).Entry(GroveKey));
    }

    [Fact]
    public void ReplacingAMapTakesItsOldMapSelectPictureAway()
    {
        using var tmp = new TempDir();
        Pack(tmp, "From").File("Grove", "a.png", "new");
        Pack(tmp, "To").File("Grove", "a.png", "old");
        var to = Scan(Lib(tmp), "To");
        var picture = Picture(to.FolderPath, "Grove.jpg", "of the old art");
        var other = Picture(to.FolderPath, "Wharf.jpg", "of the other map");

        PackCopier.CopyMap(Scan(Lib(tmp), "From"), to, Catalog().Maps[0], Catalog(), replace: true);

        Assert.False(File.Exists(picture));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void MovingAMapTakesItsMapSelectPictureWithIt()
    {
        using var tmp = new TempDir();
        Pack(tmp, "From").File("Grove", "a.png", "art").File("Wharf", "w.png", "art");
        Pack(tmp, "To").File("Wharf", "w.png", "art");
        var from = Scan(Lib(tmp), "From");
        var to = Scan(Lib(tmp), "To");
        var picture = Picture(from.FolderPath, "Grove.jpg", "picture");

        var result = PackCopier.MoveMap(from, to, Catalog().Maps[0], Catalog(), replace: false);

        Assert.False(File.Exists(picture));
        Assert.Equal("picture", File.ReadAllText(Path.Combine(to.FolderPath, "images", "thumbnails", "Grove.jpg")));
        Assert.Contains(Path.Combine("packs", "To", "images", "thumbnails", "Grove.jpg"), result.Written);
        Assert.Contains(Path.Combine("packs", "From", "images", "thumbnails", "Grove.jpg"), result.Removed);
    }

    [Fact]
    public void ReplacingWithABackgroundAloneKeepsThePlatformsThePackHad()
    {
        using var tmp = new TempDir();
        Pack(tmp, "From").File("Backgrounds", "BG_Grove.jpg", "new");
        Pack(tmp, "To").File("Grove", "a.png", "platform").File("Backgrounds", "BG_Grove.jpg", "old");
        var to = Scan(Lib(tmp), "To");

        PackCopier.CopyMap(Scan(Lib(tmp), "From"), to, Catalog().Maps[0], Catalog(), replace: true);

        Assert.Equal("new", File.ReadAllText(Path.Combine(to.FullPath, GroveKey)));
        Assert.Equal("platform", File.ReadAllText(Path.Combine(to.FullPath, "Grove", "a.png")));
    }

    [Fact]
    public void ADuplicateOfAWrappedPackKeepsItsMapSelectPictures()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(Lib(tmp), "packs", "Summer");
        new FakeGameTree(Path.Combine(root, "mapArt")).File("Grove", "a.png", "art");
        Picture(root, "Grove.jpg", "picture");
        var pack = Scan(Lib(tmp), "Summer");

        var paths = PackCopier.DuplicatePaths(pack, "Summer copy");
        PackCopier.DuplicatePack(Lib(tmp), pack, "Summer copy");

        var copied = Path.Combine("packs", "Summer copy", "images", "thumbnails", "Grove.jpg");
        Assert.Equal("picture", File.ReadAllText(Path.Combine(Lib(tmp), copied)));
        Assert.Contains(copied, paths);
        Assert.Equal("art", File.ReadAllText(Path.Combine(Lib(tmp), "packs", "Summer copy", "Grove", "a.png")));
    }

    [Fact]
    public void ADuplicateNeverDeletesAFolderThatWasThereBefore()
    {
        using var tmp = new TempDir();
        Pack(tmp, "Mine").File("Grove", "a.png", "art");
        Pack(tmp, "Mine copy").File("Grove", "a.png", "someone's own");

        Assert.Throws<IOException>(() => PackCopier.DuplicatePack(Lib(tmp), "Mine", "Mine copy"));

        Assert.Equal(
            "someone's own", File.ReadAllText(Path.Combine(Lib(tmp), "packs", "Mine copy", "Grove", "a.png")));
    }

    [Fact]
    public void AnExportKeepsTheMapSelectPictures()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(Lib(tmp), "packs", "Summer");
        new FakeGameTree(Path.Combine(root, "mapArt")).File("Grove", "a.png", "art");
        Picture(root, "Grove.jpg", "picture");
        var destination = Path.Combine(tmp.Path, "export");

        var result = PackExporter.Export(Scan(Lib(tmp), "Summer"), destination);

        Assert.Equal(2, result.Copied);
        Assert.Equal(
            "picture", File.ReadAllText(Path.Combine(destination, "Summer", "images", "thumbnails", "Grove.jpg")));
    }

    [Fact]
    public void RenamingAPictureKeepsWhatTheEditorsKnowAboutIt()
    {
        using var tmp = new TempDir();
        Pack(tmp, "My Backgrounds").File("Backgrounds", "sunset.jpg", "sun");
        Pack(tmp, "Mine").File("Backgrounds", "BG_Grove.jpg", "made from it");
        var mine = Scan(Lib(tmp), "My Backgrounds");
        var path = Path.Combine(mine.FullPath, "Backgrounds", "sunset.jpg");
        Background(mine.FullPath, Path.Combine("Backgrounds", "sunset.jpg"), 0.4);
        var other = Scan(Lib(tmp), "Mine");
        var record = new BackgroundEditRecord();
        record.Set(GroveKey, new BackgroundSlotEntry { Picture = path, Darken = 0.6 });
        record.Save(other.FullPath);
        var platforms = new PlatformEditRecord();
        platforms.SetMap(
            "Grove",
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, PlatformPieceEntry> { ["Grove\\a.png"] = new() { Art = PlatformArt.EachPiece, Picture = path } });
        platforms.Save(other.FullPath);

        var result = CustomPictureLibrary.Rename(
            new CustomPicture("hash", "sunset.jpg", [path], [], "My Backgrounds"), "dusk");

        var renamed = Assert.Single(result.Renamed).To;
        var own = BackgroundEditRecord.Load(mine.FullPath);
        Assert.Equal(0.4, own.Entry(Path.Combine("Backgrounds", "dusk.jpg"))?.Darken);
        Assert.Null(own.Entry(Path.Combine("Backgrounds", "sunset.jpg")));
        Assert.Equal(renamed, BackgroundEditRecord.Load(other.FullPath).Entry(GroveKey)?.Picture);
        Assert.Equal(renamed, PlatformEditRecord.Load(other.FullPath).Entry("Grove", "Grove\\a.png")?.Picture);
    }

    [Fact]
    public void RenamingAPackOutsideThePacksFolderKeepsItsMapsApplied() =>
        AppHarness.Run(
            app =>
            {
                new FakeGameTree(app.Game).File("Grove", "a.png", "summer");
                new FakeGameTree(app.InPack("Default")).File("Grove", "a.png", "game");
                new FakeGameTree(Path.Combine(app.Library, "Downloads", "Summer", "mapArt")).File("Grove", "a.png", "summer");
            },
            async app =>
            {
                var pack = app.Shell.Snapshot!.Packs.Single(p => p.Name == "Summer");
                var record = AppliedRecord.PathFor(app.AppData);
                AppliedRecord.Note(
                    record,
                    app.Game,
                    app.Library,
                    [new AppliedSource("Grove\\a.png", Path.Combine(pack.FullPath, "Grove", "a.png"), "Summer")],
                    DateTimeOffset.UnixEpoch,
                    _ => null);
                app.Dialogs.Text = "Winter";

                await app.Shell.RenamePackAsync(pack);

                var entry = AppliedRecord.Load(record).Entries["Grove\\a.png"];
                Assert.Equal("Winter", entry.Pack);
                Assert.Equal(Path.Combine("Downloads", "Winter", "mapArt", "Grove", "a.png"), entry.Source);
            });

    private static void TwoPacks(AppHarness app, bool targetHasIt)
    {
        new FakeGameTree(app.Game).File("Grove", "a.png", "game");
        new FakeGameTree(app.InPack("Default")).File("Grove", "a.png", "game");
        new FakeGameTree(app.InPack("From")).File("Backgrounds", "BG_Grove.jpg", "new").File("Backgrounds", "BG_Wharf.jpg", "new");
        var to = new FakeGameTree(app.InPack("To")).File("Grove", "a.png", "platform").File("Wharf", "w.png", "platform");
        if (targetHasIt)
        {
            to.File("Backgrounds", "BG_Grove.jpg", "old");
        }
    }

    private static Pack Named(AppHarness app, string name) => app.Shell.Snapshot!.Packs.Single(p => p.Name == name);

    [Fact]
    public void ImportListsAMapThePackHasOnlyABackgroundFor() =>
        AppHarness.Run(app => TwoPacks(app, targetHasIt: true), app =>
        {
            var vm = new ImportFromPackViewModel(app.Shell, Named(app, "To"), [Named(app, "From")]);

            Assert.Equal(["Grove", "Wharf"], vm.Rows.Select(r => r.Map!.FolderName).Order());
            Assert.True(vm.Rows.Single(r => r.Map!.FolderName == "Grove").AlreadyHere);
            Assert.False(vm.Rows.Single(r => r.Map!.FolderName == "Wharf").AlreadyHere);
            return Task.CompletedTask;
        });

    private static PackTileViewModel GroveTile(AppHarness app)
    {
        app.Shell.PackDetail.Pack = Named(app, "From");
        app.Shell.PackDetail.Refresh(app.Shell.Snapshot!);
        return app.Shell.PackDetail.Items.First(t => t.Map?.FolderName == "Grove");
    }

    [Fact]
    public void AMoveTheUserTurnsDownSaysNothingAndKeepsTheUndoOfTheLastChange() =>
        AppHarness.Run(app => TwoPacks(app, targetHasIt: true), async app =>
        {
            var file = app.InPack("To", "Wharf", "w.png");
            await app.Shell.RunLibraryWriteAsync(
                "Changing",
                [Path.Combine("packs", "To", "Wharf", "w.png")],
                (_, _) =>
                {
                    File.WriteAllText(file, "changed");
                    return Task.CompletedTask;
                },
                "Changed.");
            var tile = GroveTile(app);
            app.Dialogs.ConfirmAnswer = title => title != "Replace";

            await app.Shell.PackDetail.PasteIntoAsync(Named(app, "From"), tile, cut: true, Named(app, "To"));

            Assert.Equal(["Replace"], app.Dialogs.Confirms);
            Assert.Equal("Changed.", app.Shell.Status.Text);
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);
            Assert.Equal("platform", File.ReadAllText(file));
        });

    /// <summary>Nothing asks about the art here, because the target only has platforms; its picture still goes.</summary>
    [Fact]
    public void UndoOfACopyThatReplacedAMapSelectPicturePutsItBack() =>
        AppHarness.Run(app => TwoPacks(app, targetHasIt: false), async app =>
        {
            Picture(app.InPack("From"), "Grove.jpg", "from");
            var to = Picture(app.InPack("To"), "Grove.jpg", "to");
            var tile = GroveTile(app);

            await app.Shell.PackDetail.PasteIntoAsync(Named(app, "From"), tile, cut: false, Named(app, "To"));
            Assert.Equal("from", File.ReadAllText(to));
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.Equal("to", File.ReadAllText(to));
        });

    [Fact]
    public void UndoOfAMovePutsTheMapSelectPicturesBack() =>
        AppHarness.Run(app => TwoPacks(app, targetHasIt: true), async app =>
        {
            var from = Picture(app.InPack("From"), "Grove.jpg", "from");
            var to = Picture(app.InPack("To"), "Grove.jpg", "to");
            var tile = GroveTile(app);

            await app.Shell.PackDetail.PasteIntoAsync(Named(app, "From"), tile, cut: true, Named(app, "To"));
            Assert.Equal("from", File.ReadAllText(to));
            Assert.False(File.Exists(from));
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.Equal("from", File.ReadAllText(from));
            Assert.Equal("to", File.ReadAllText(to));
        });
}
