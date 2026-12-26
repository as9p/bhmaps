using BhMaps.App.ViewModels;
using BhMaps.App.ViewModels.Pages;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Scanning;
using BhMaps.Core.Tests.Helpers;
using CommunityToolkit.Mvvm.Input;

namespace BhMaps.Core.Tests;

/// <summary>Writes into the library that must not cost the user a picture they did not ask to replace.</summary>
public class KeepArtTests
{
    private const string Slot = "BG_Grove.jpg";

    private static readonly string Background = Path.Combine("Backgrounds", Slot);

    private static Pack Named(AppHarness app, string name) => app.Shell.Snapshot!.Packs.Single(p => p.Name == name);

    [Fact]
    public void SavingAGamePictureKeepsAnotherOneOfTheSameName() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InGame(Background), 40, 20);
                new FakeGameTree(app.InPack("Custom Pack")).File("Backgrounds", Slot, "another picture");
            },
            async app =>
            {
                var picture = app.Shell.Snapshot!.CustomPictures.Single(p => p.LibraryPaths.Count == 0);
                var map = app.Shell.Snapshot.Catalog.Maps.Single(m => m.FolderName == "Grove");
                var tile = new CustomPictureTileViewModel(app.Shell, picture, "", map, Slot, inGame: true);

                await tile.SaveToLibraryCommand.ExecuteAsync(null);

                Assert.Equal("another picture", File.ReadAllText(app.InPack("Custom Pack", Background)));
                Assert.True(File.Exists(app.InPack("Custom Pack", "Backgrounds", "BG_Grove (2).jpg")));
            });

    /// <summary>Paste over a background, edit it, save it into the pack only: the paste's Undo would put the picture
    /// from before the paste over the one just saved.</summary>
    [Fact]
    public void AnUndoFromBeforeAnEditorSaveDoesNotTakeTheSaveAway() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InPack("Mine", Background), 40, 20);
                SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "new.png"), 60, 30);
                Directory.CreateDirectory(app.InGame("Grove"));
            },
            async app =>
            {
                var file = app.InPack("Mine", Background);
                await PasteOver(app, Path.Combine("packs", "Mine", Background));

                await SaveBackground(app);
                var saved = File.ReadAllBytes(file);
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(saved, File.ReadAllBytes(file));
            });

    /// <summary>A delete or a reset holds other art of the same pack, which must still come back.</summary>
    [Fact]
    public void AnUndoStillBringsBackTheFilesTheEditorDidNotSave() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InPack("Mine", Background), 40, 20);
                SyntheticImage.SaveQuadrants(app.InPack("Mine", "Backgrounds", "BG_Wharf.jpg"), 40, 20);
                SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "new.png"), 60, 30);
                Directory.CreateDirectory(app.InGame("Grove"));
            },
            async app =>
            {
                var edited = app.InPack("Mine", Background);
                var other = app.InPack("Mine", "Backgrounds", "BG_Wharf.jpg");
                var before = File.ReadAllBytes(other);
                await PasteOver(
                    app,
                    Path.Combine("packs", "Mine", Background),
                    Path.Combine("packs", "Mine", "Backgrounds", "BG_Wharf.jpg"));

                await SaveBackground(app);
                var saved = File.ReadAllBytes(edited);
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(before, File.ReadAllBytes(other));
                Assert.Equal(saved, File.ReadAllBytes(edited));
            });

    /// <summary>A pasted file that was not there before is one Undo deletes.</summary>
    [Fact]
    public void AnUndoDoesNotDeleteAFileTheEditorSavedOverANewOne() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "new.png"), 60, 30);
                Directory.CreateDirectory(app.InPack("Mine", "Backgrounds"));
                Directory.CreateDirectory(app.InGame("Grove"));
            },
            async app =>
            {
                await PasteOver(
                    app,
                    Path.Combine("packs", "Mine", Background),
                    Path.Combine("packs", "Mine", "Backgrounds", "BG_Wharf.jpg"));

                await SaveBackground(app);
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.True(File.Exists(app.InPack("Mine", Background)));
                Assert.False(File.Exists(app.InPack("Mine", "Backgrounds", "BG_Wharf.jpg")));
            });

    /// <summary>A write breaks off, the editor saves over one of its files, then Retry finishes the write: Undo must
    /// bring back what the editor saved, so the retry has to keep a copy of it.</summary>
    [Fact]
    public void ARetryKeepsACopyOfWhatTheEditorSavedSinceTheFirstTry() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InPack("Mine", Background), 40, 20);
                SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "new.png"), 60, 30);
                new FakeGameTree(app.Game).File("Grove", "a.png", "game");
            },
            async app =>
            {
                var file = app.InPack("Mine", Background);
                var tries = 0;
                await app.Shell.RunGameWriteAsync(
                    "Deleting",
                    [Path.Combine("Grove", "a.png")],
                    (_, _) =>
                    {
                        File.Delete(file);
                        return ++tries == 1 ? throw new IOException("in use") : Task.CompletedTask;
                    },
                    "Deleted.",
                    libraryUndoPaths: [Path.Combine("packs", "Mine", Background)]);
                app.Dialogs.Errors.Clear();
                await SaveBackground(app);
                var saved = File.ReadAllBytes(file);

                await app.Shell.Status.RetryCommand.ExecuteAsync(null);
                Assert.False(File.Exists(file));
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(saved, File.ReadAllBytes(file));
            });

    /// <summary>A retry that cannot even keep its copies, a full disk above all, must not cost the ones the first
    /// try kept.</summary>
    [Fact]
    public void ARetryThatCannotStartKeepsTheCopiesOfTheFirstTry() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InPack("Mine", Background), 40, 20);
                SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "new.png"), 60, 30);
                new FakeGameTree(app.Game).File("Grove", "a.png", "game");
            },
            async app =>
            {
                var tries = 0;
                await app.Shell.RunGameWriteAsync(
                    "Applying",
                    [Path.Combine("Grove", "a.png")],
                    (_, _) =>
                    {
                        File.WriteAllText(app.InGame("Grove", "a.png"), "applied");
                        return ++tries == 1 ? throw new IOException("in use") : Task.CompletedTask;
                    },
                    "Applied.",
                    libraryUndoPaths: [Path.Combine("packs", "Mine", Background)]);
                app.Dialogs.Errors.Clear();
                await SaveBackground(app);

                var blocked = Path.Combine(app.Services.Undo.Latest!.Path, "library", "packs", "Mine", Background);
                Directory.CreateDirectory(blocked);
                await app.Shell.Status.RetryCommand.ExecuteAsync(null);
                Assert.Equal(1, tries);
                Assert.True(app.Shell.Status.CanUndo);
                Directory.Delete(blocked);
                await app.Shell.Status.RetryCommand.ExecuteAsync(null);
                Assert.Equal(2, tries);
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal("game", File.ReadAllText(app.InGame("Grove", "a.png")));
            });

    private static Task<bool> PasteOver(AppHarness app, params string[] libraryPaths) =>
        app.Shell.RunLibraryWriteAsync(
            "Pasting",
            libraryPaths,
            (_, _) =>
            {
                foreach (var path in libraryPaths)
                {
                    File.WriteAllText(Path.Combine(app.Library, path), "pasted");
                }

                return Task.CompletedTask;
            },
            "Pasted.");

    private static async Task SaveBackground(AppHarness app)
    {
        var editor = new BackgroundEditorViewModel(
            app.Services,
            app.Dialogs,
            [new MapSlotChoice(Slot, "Grove")],
            ["Mine"],
            new BackgroundEditorRequest(Path.Combine(app.Root, "new.png"), "Mine", Slot));
        await editor.SaveOnlyCommand.ExecuteAsync(null);
        Assert.Empty(app.Dialogs.Errors);
        Assert.NotNull(editor.Saved);
    }

    /// <summary>The disk with the undo folder can be full while the game's has room: the write would then go ahead
    /// with nothing to undo it.</summary>
    [Fact]
    public void AnUndoCopyThatCannotBeWrittenStopsTheWrite()
    {
        using var tmp = new TempDir();
        new FakeGameTree(tmp.Sub("game")).File("Grove", "a.png", "game");
        var session = new UndoStore(tmp.Sub("appdata")).Begin();
        Directory.CreateDirectory(Path.Combine(session.Path, "Grove", "a.png"));

        Assert.Throws<IOException>(() => session.Capture(tmp.Sub("game"), Path.Combine("Grove", "a.png")));
    }

    /// <summary>One file another program holds is not a reason to refuse the rest: the write cannot replace it
    /// either.</summary>
    [Fact]
    public void AFileThatCannotBeReadDoesNotStopTheCapture()
    {
        using var tmp = new TempDir();
        new FakeGameTree(tmp.Sub("game")).File("Grove", "a.png", "game").File("Grove", "b.png", "game");
        var session = new UndoStore(tmp.Sub("appdata")).Begin();
        using (File.Open(Path.Combine(tmp.Sub("game"), "Grove", "a.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            session.Capture(tmp.Sub("game"), [Path.Combine("Grove", "a.png"), Path.Combine("Grove", "b.png")]);
        }

        Assert.Equal(1, session.Count);
    }

    [Fact]
    public void RemovingTransparentFilesKeepsAPieceDrawnOnSinceTheScan() =>
        AppHarness.Run(
            app =>
            {
                foreach (var name in new[] { "a.png", "b.png", "c.png" })
                {
                    SyntheticImage.SavePng(app.InPack("Mine", "Grove", name), 20, 10, (_, _) => (0, 0, 0, 0));
                }
            },
            async app =>
            {
                var page = app.Shell.PackDetail;
                page.Pack = Named(app, "Mine");
                page.Refresh(app.Shell.Snapshot!);
                for (var i = 0; !page.HasTransparent && i < 200; i++)
                {
                    await Task.Delay(20);
                }

                SyntheticImage.SaveQuadrants(app.InPack("Mine", "Grove", "a.png"), 20, 10);
                using (File.Open(app.InPack("Mine", "Grove", "c.png"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await page.RemoveTransparentCommand.ExecuteAsync(null);
                }

                Assert.True(File.Exists(app.InPack("Mine", "Grove", "a.png")));
                Assert.False(File.Exists(app.InPack("Mine", "Grove", "b.png")));
                Assert.Contains("Removed 1 file", app.Shell.Status.Text);
                Assert.Equal(app.InPack("Mine", "Grove", "c.png"), Assert.Single(app.Dialogs.Failures).Path);
            });

    /// <summary>What is left of a cut-off picture can look clear while its art was in the missing part. One is cut
    /// before the pack is looked at, the other between the look and the Remove.</summary>
    [Fact]
    public void RemovingTransparentFilesKeepsACutOffPicture() =>
        AppHarness.Run(
            app =>
            {
                SaveClear(app.InPack("Mine", "Grove", "clear.png"));
                SaveClear(app.InPack("Mine", "Grove", "later.png"));
                SyntheticImage.SavePng(app.InPack("Mine", "Grove", "cut.png"), 300, 1200, (x, y) =>
                    ((byte)(x * y), (byte)(x + y), (byte)(x ^ y), (byte)(y >= 1150 ? 255 : 0)));
                CutInHalf(app.InPack("Mine", "Grove", "cut.png"));
            },
            async app =>
            {
                var page = app.Shell.PackDetail;
                page.Pack = Named(app, "Mine");
                page.Refresh(app.Shell.Snapshot!);
                for (var i = 0; !page.HasTransparent && i < 200; i++)
                {
                    await Task.Delay(20);
                }

                Assert.StartsWith("2 files", page.TransparentText);
                foreach (var name in new[] { "clear.png", "later.png" })
                {
                    using (await HoldAsync(app.InPack("Mine", "Grove", name)))
                    {
                        // The page is done reading it for its preview.
                    }
                }

                CutInHalf(app.InPack("Mine", "Grove", "later.png"));
                await page.RemoveTransparentCommand.ExecuteAsync(null);

                Assert.True(File.Exists(app.InPack("Mine", "Grove", "cut.png")));
                Assert.True(File.Exists(app.InPack("Mine", "Grove", "later.png")));
                Assert.False(File.Exists(app.InPack("Mine", "Grove", "clear.png")));
                Assert.Equal(app.InPack("Mine", "Grove", "later.png"), Assert.Single(app.Dialogs.Failures).Path);
            });

    private static void SaveClear(string path) =>
        SyntheticImage.SavePng(path, 300, 300, (x, y) => ((byte)(x * y), (byte)x, (byte)y, 0));

    private static void CutInHalf(string path)
    {
        using var file = File.OpenWrite(path);
        file.SetLength(file.Length / 2);
    }

    [Fact]
    public void ARecordInUseIsNotReplacedByAnEmptyOne()
    {
        using var tmp = new TempDir();
        var record = new BackgroundEditRecord();
        record.Set(Background, new BackgroundSlotEntry());
        record.Save(tmp.Path);
        using (File.Open(BackgroundEditRecord.PathFor(tmp.Path), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => BackgroundEditRecord.LoadToChange(tmp.Path));
        }

        Assert.NotNull(BackgroundEditRecord.LoadToChange(tmp.Path).Entry(Background));
    }

    [Fact]
    public void ADamagedRecordIsKeptBesideTheNewOne()
    {
        using var tmp = new TempDir();
        var path = PlatformEditRecord.PathFor(tmp.Path);
        File.WriteAllText(path, "{ half of it");

        PlatformEditRecord.LoadToChange(tmp.Path).Save(tmp.Path);

        Assert.Equal("{ half of it", File.ReadAllText(path + ".damaged"));
        Assert.Null(EditRecordFile.ReadToChange<PlatformEditRecord>(path)!.Extra);
    }

    [Fact]
    public void ExportingOverAFolderAsksFirst() =>
        AppHarness.Run(
            app => new FakeGameTree(app.InPack("Mine")).File("Grove", "a.png", "mine"),
            async app =>
            {
                var target = Path.Combine(app.Root, "out");
                new FakeGameTree(Path.Combine(target, "Mine")).File("Grove", "a.png", "older export");
                app.Dialogs.Folder = target;
                app.Dialogs.ConfirmAnswer = _ => false;

                await app.Shell.Packs.ExportCommand.ExecuteAsync(app.Shell.Packs.Rows.Single(r => r.Pack.Name == "Mine"));

                Assert.Equal("older export", File.ReadAllText(Path.Combine(target, "Mine", "Grove", "a.png")));
            });

    /// <summary>Every file under a folder with its text, so "nothing changed" is one comparison.</summary>
    private static SortedDictionary<string, string> Files(string root) =>
        new(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), File.ReadAllText));

    /// <summary>The file held so nothing else can read it, once the page has done its own reading.</summary>
    private static async Task<FileStream> HoldAsync(string path)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            catch (IOException) when (tries < 250)
            {
                await Task.Delay(20);
            }
        }
    }

    private static PackDetailViewModel OpenPack(AppHarness app, string name)
    {
        var page = app.Shell.PackDetail;
        page.Pack = Named(app, name);
        page.Refresh(app.Shell.Snapshot!);
        return page;
    }

    private static PackTileViewModel GroveTile(PackDetailViewModel page) =>
        page.Items.Single(t => t.Map?.FolderName == "Grove");

    /// <summary>Mine holds the map Grove with a remembered edit, Theirs holds other art for it.</summary>
    private static void TwoPacks(AppHarness app)
    {
        Directory.CreateDirectory(app.InGame("Grove"));
        new FakeGameTree(app.InPack("Mine")).File("Grove", "a.png", "mine-a").File("Backgrounds", Slot, "mine-bg");
        new FakeGameTree(app.InPack("Theirs")).File("Grove", "a.png", "their-a").File("Grove", "own.png", "their-own");
        var record = new BackgroundEditRecord();
        record.Set(Background, new BackgroundSlotEntry { Picture = "sunset.jpg" });
        record.Save(app.InPack("Mine"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResetAllComesBackWithUndo(bool withDefaultPack) =>
        AppHarness.Run(
            app =>
            {
                new FakeGameTree(app.Game).File("Grove", "a.png", "custom").File("Backgrounds", Slot, "custom-bg");
                if (withDefaultPack)
                {
                    new FakeGameTree(app.InPack("Default")).File("Grove", "a.png", "game").File("Grove", "b.png", "game-b");
                }
            },
            async app =>
            {
                var before = Files(app.Game);

                await app.Shell.Maps.ResetAllCommand.ExecuteAsync(null);
                Assert.NotEqual(before, Files(app.Game));
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(before, Files(app.Game));
            });

    [Fact]
    public void ApplyingAPackComesBackWithUndo() =>
        AppHarness.Run(
            app =>
            {
                TwoPacks(app);
                new FakeGameTree(app.Game).File("Grove", "a.png", "custom").File("Backgrounds", Slot, "custom-bg");
            },
            async app =>
            {
                var before = Files(app.Game);
                var grove = app.Shell.Snapshot!.Catalog.Maps.Single(m => m.FolderName == "Grove");

                await app.Shell.Maps.ApplyPackToAsync([grove], Named(app, "Theirs"));
                Assert.Equal("their-own", File.ReadAllText(app.InGame("Grove", "own.png")));
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(before, Files(app.Game));
            });

    [Fact]
    public void DeletingAMapFromAPackAsksFirstAndComesBackWithUndo() =>
        AppHarness.Run(
            TwoPacks,
            async app =>
            {
                var before = Files(app.InPack("Mine"));
                var tile = GroveTile(OpenPack(app, "Mine"));
                app.Shell.PackDetail.BuildTileMenu(tile);
                var delete = (IAsyncRelayCommand)tile.MenuItems.Single(i => i.IsDestructive).Command!;

                app.Dialogs.ConfirmAnswer = _ => false;
                await delete.ExecuteAsync(null);
                Assert.Equal(before, Files(app.InPack("Mine")));

                app.Dialogs.ConfirmAnswer = _ => true;
                await delete.ExecuteAsync(null);
                Assert.False(File.Exists(app.InPack("Mine", "Grove", "a.png")));
                Assert.False(File.Exists(app.InPack("Mine", Background)));
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(before, Files(app.InPack("Mine")));
            });

    /// <summary>A replace removes the target's art before it copies, so a source that cannot be read leaves the target
    /// with neither until Undo.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplaceThatCannotReadItsSourceComesBackWithUndo(bool cut) =>
        AppHarness.Run(
            TwoPacks,
            async app =>
            {
                var before = Files(app.InPack("Theirs"));
                var source = Files(app.InPack("Mine"));
                var tile = GroveTile(OpenPack(app, "Mine"));

                using (await HoldAsync(app.InPack("Mine", "Grove", "a.png")))
                {
                    await app.Shell.PackDetail.PasteIntoAsync(Named(app, "Mine"), tile, cut, Named(app, "Theirs"));
                }

                Assert.Single(app.Dialogs.Failures);
                Assert.False(File.Exists(app.InPack("Theirs", "Grove", "own.png")));
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(before, Files(app.InPack("Theirs")));
                Assert.Equal(source, Files(app.InPack("Mine")));
            });

    [Fact]
    public void MovingAMapOverAnotherAsksFirstAndComesBackWithUndo() =>
        AppHarness.Run(
            TwoPacks,
            async app =>
            {
                var before = Files(app.Library);
                var tile = GroveTile(OpenPack(app, "Mine"));

                app.Dialogs.ConfirmAnswer = _ => false;
                await app.Shell.PackDetail.PasteIntoAsync(Named(app, "Mine"), tile, true, Named(app, "Theirs"));
                Assert.Equal(before, Files(app.Library));

                app.Dialogs.ConfirmAnswer = _ => true;
                await app.Shell.PackDetail.PasteIntoAsync(Named(app, "Mine"), tile, true, Named(app, "Theirs"));
                Assert.Equal("mine-a", File.ReadAllText(app.InPack("Theirs", "Grove", "a.png")));
                Assert.False(File.Exists(app.InPack("Mine", "Grove", "a.png")));
                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.Equal(before, Files(app.Library));
            });

    /// <summary>Replacing a map with itself would delete it first and then find nothing to copy.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PastingAMapIntoItsOwnPackChangesNothing(bool cut) =>
        AppHarness.Run(
            TwoPacks,
            async app =>
            {
                var before = Files(app.Library);
                var tile = GroveTile(OpenPack(app, "Mine"));

                await app.Shell.PackDetail.PasteIntoAsync(Named(app, "Mine"), tile, cut, Named(app, "Mine"));

                Assert.Equal(before, Files(app.Library));
            });

    /// <summary>A move deletes the source only once the copy is in place.</summary>
    [Fact]
    public void AMovedPictureLeavesItsPackOnlyWhenItArrived()
    {
        using var tmp = new TempDir();
        new FakeGameTree(tmp.Sub("packs", "Mine")).File("Backgrounds", Slot, "mine-bg");
        new FakeGameTree(tmp.Sub("packs", "Theirs")).File("Backgrounds", Slot, "their-bg");
        var packs = PackScanner.ScanAll(tmp.Path);
        var (mine, theirs) = (packs.Single(p => p.Name == "Mine"), packs.Single(p => p.Name == "Theirs"));
        var (from, to) = (Path.Combine(mine.FullPath, Background), Path.Combine(theirs.FullPath, Background));

        Assert.True(PackCopier.MoveFile(mine, theirs, Background, replace: false).Skipped);
        Assert.Equal("mine-bg", File.ReadAllText(from));

        using (File.Open(to, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Single(PackCopier.MoveFile(mine, theirs, Background, replace: true).Failures);
        }

        Assert.Equal("mine-bg", File.ReadAllText(from));
        Assert.Equal("their-bg", File.ReadAllText(to));

        Assert.Empty(PackCopier.MoveFile(mine, theirs, Background, replace: true).Failures);
        Assert.Equal("mine-bg", File.ReadAllText(to));
        Assert.False(File.Exists(from));
    }

    /// <summary>A game folder emptied by a repair or an uninstall must not cost the user the copy of the game's art
    /// that every reset reads.</summary>
    [Fact]
    public void CapturingAnEmptyGameFolderKeepsTheOldDefaultPack()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Sub("game", "Grove"));
        new FakeGameTree(tmp.Sub("lib", "packs", DefaultPack.Name)).File("Grove", "a.png", "game-a");
        var before = Files(tmp.Sub("lib"));

        Assert.NotEmpty(DefaultPack.Capture(tmp.Sub("game"), tmp.Sub("lib")).Failures);

        Assert.Equal(before, Files(tmp.Sub("lib")));
    }

    [Theory]
    [InlineData("Other")]
    [InlineData("MINE")]
    public void RenamingAPackThatIsInUseLeavesItWhole(string newName)
    {
        using var tmp = new TempDir();
        new FakeGameTree(tmp.Sub("packs", "Mine")).File("Grove", "a.png", "a").File("Grove", "b.png", "b");
        var before = Files(tmp.Path);

        using (File.Open(tmp.Sub("packs", "Mine", "Grove", "a.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(PackRenamer.TryRename(tmp.Path, "Mine", newName, out var error));
            Assert.NotEmpty(error);
        }

        Assert.Equal(before, Files(tmp.Path));
    }
}
