using BhMaps.App.ViewModels;
using BhMaps.App.ViewModels.Pages;
using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Tests.Helpers;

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
}
