using BhMaps.App.ViewModels;
using BhMaps.Core.Operations;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>What the strip's Undo is allowed to touch, and what it says after a write that broke off.</summary>
public class UndoSafetyTests
{
    private static readonly string[] GroveA = [Path.Combine("Grove", "a.png")];

    private static void Arrange(AppHarness app)
    {
        new FakeGameTree(app.Game).File("Grove", "a.png", "game").File("Wharf", "w.png", "game");
        new FakeGameTree(app.InPack("Default")).File("Grove", "a.png", "game").File("Wharf", "w.png", "game");
        new FakeGameTree(app.InPack("Mine")).File("Grove", "a.png", "mine");
    }

    private static Task<bool> Write(AppHarness app, string content) =>
        app.Shell.RunGameWriteAsync(
            "Applying",
            GroveA,
            (_, _) =>
            {
                File.WriteAllText(app.InGame("Grove", "a.png"), content);
                return Task.CompletedTask;
            },
            "Applied.");

    [Fact]
    public void ChangingTheLibraryDropsTheUndoOfTheOldOne() =>
        AppHarness.Run(Arrange, async app =>
        {
            await app.Shell.RunLibraryWriteAsync(
                "Deleting",
                [Path.Combine("packs", "Mine", "Grove", "a.png")],
                (_, _) => Task.CompletedTask,
                "Deleted.");
            Assert.True(app.Shell.Status.CanUndo);
            var other = Path.Combine(app.Root, "other");
            new FakeGameTree(Path.Combine(other, "packs", "Mine")).File("Grove", "a.png", "of the other library");
            app.Dialogs.Folder = other;

            await app.Shell.SettingsPage.ChangeLibraryCommand.ExecuteAsync(null);
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.True(File.Exists(Path.Combine(other, "packs", "Mine", "Grove", "a.png")));
            Assert.False(app.Shell.Status.CanUndo);
        });

    [Fact]
    public void ChangingTheGameFolderDropsTheUndoOfTheOldOne() =>
        AppHarness.Run(Arrange, async app =>
        {
            await Write(app, "applied");
            var other = Path.Combine(app.Root, "other game", "mapArt");
            new FakeGameTree(other).File("Grove", "a.png", "of the other game");
            app.Dialogs.Folder = other;

            await app.Shell.SettingsPage.ChangeGameCommand.ExecuteAsync(null);
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.Equal("of the other game", File.ReadAllText(Path.Combine(other, "Grove", "a.png")));
        });

    [Fact]
    public void PickingTheSameLibraryKeepsTheUndo() =>
        AppHarness.Run(Arrange, async app =>
        {
            await Write(app, "applied");
            app.Dialogs.Folder = app.Library;

            await app.Shell.SettingsPage.ChangeLibraryCommand.ExecuteAsync(null);

            Assert.True(app.Shell.Status.CanUndo);
        });

    [Fact]
    public void AWriteThatBreaksOffPartWayOffersUndoAndDoesNotSayNothingChanged() =>
        AppHarness.Run(Arrange, async app =>
        {
            await app.Shell.RunGameWriteAsync(
                "Applying",
                GroveA,
                (_, _) =>
                {
                    File.WriteAllText(app.InGame("Grove", "a.png"), "half");
                    throw new InvalidOperationException("broke off");
                },
                "Applied.");

            Assert.Equal(StatusKind.Error, app.Shell.Status.Kind);
            Assert.DoesNotContain("Nothing changed", app.Shell.Status.Text);
            Assert.True(app.Shell.Status.CanUndo);

            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.Equal("game", File.ReadAllText(app.InGame("Grove", "a.png")));
        });

    [Fact]
    public void RetryKeepsTheFilesAsTheyWereBeforeTheFirstTry() =>
        AppHarness.Run(Arrange, async app =>
        {
            var tries = 0;
            await app.Shell.RunGameWriteAsync(
                "Applying",
                GroveA,
                (_, _) =>
                {
                    File.WriteAllText(app.InGame("Grove", "a.png"), "applied");
                    return ++tries == 1 ? throw new InvalidOperationException("broke off") : Task.CompletedTask;
                },
                "Applied.");

            await app.Shell.Status.RetryCommand.ExecuteAsync(null);
            Assert.Equal(StatusKind.Done, app.Shell.Status.Kind);
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.Equal("game", File.ReadAllText(app.InGame("Grove", "a.png")));
        });

    [Fact]
    public void ALibraryWriteThatBreaksOffPartWayOffersUndo() =>
        AppHarness.Run(Arrange, async app =>
        {
            var file = app.InPack("Mine", "Grove", "a.png");
            await app.Shell.RunLibraryWriteAsync(
                "Deleting",
                [Path.Combine("packs", "Mine", "Grove", "a.png")],
                (_, _) =>
                {
                    File.Delete(file);
                    throw new IOException("in use");
                },
                "Deleted.");

            Assert.True(app.Shell.Status.CanUndo);
            await app.Shell.Status.UndoCommand.ExecuteAsync(null);

            Assert.Equal("mine", File.ReadAllText(file));
        });

    /// <summary>The second write replaces the first one's snapshot and then stops without a line of its own, which
    /// used to leave the first one's Undo and Retry standing over a snapshot that is not theirs.</summary>
    [Fact]
    public void AWriteStoppedByAMissingGameFolderDoesNotLeaveAnOlderRetryStanding() =>
        AppHarness.Run(Arrange, async app =>
        {
            await app.Shell.RunGameWriteAsync(
                "First", GroveA, (_, _) => throw new InvalidOperationException("broke off"), "Applied.");
            Assert.True(app.Shell.Status.CanRetry);

            await app.Shell.RunGameWriteAsync(
                "Second",
                [Path.Combine("Wharf", "w.png")],
                (_, _) =>
                {
                    Directory.Delete(app.Game, recursive: true);
                    throw new DirectoryNotFoundException("gone");
                },
                "Applied.");

            Assert.False(app.Shell.Status.CanRetry);
            Assert.DoesNotContain("First", app.Shell.Status.Text);
        });

    [Fact]
    public void ALibraryWriteThatFailsWhileTheGameFolderIsGoneKeepsItsOwnReason() =>
        AppHarness.Run(Arrange, async app =>
        {
            Directory.Delete(app.Game, recursive: true);
            await app.Shell.RescanAsync();

            await app.Shell.RunLibraryWriteAsync(
                "Deleting",
                [Path.Combine("packs", "Mine", "Grove", "a.png")],
                (_, _) => throw new IOException("in use"),
                "Deleted.");

            Assert.Contains("in use", app.Shell.Status.Text);
        });

    [Fact]
    public void AnApplyStillRescansWhenTheSettingsFileIsInUse() =>
        AppHarness.Run(Arrange, async app =>
        {
            using (File.Open(app.Services.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var before = app.Shell.Snapshot;

                await app.Shell.RunGameWriteAsync(
                    "Applying", GroveA, (_, _) => Task.CompletedTask, "Applied.", packName: "Default");

                Assert.NotSame(before, app.Shell.Snapshot);
            }
        });

    /// <summary>The map-select pictures are drawn side by side, so the game's own must all be kept before any is
    /// replaced, each map must get its own picture, and Undo must put every one of them back.</summary>
    [Fact]
    public void MapSelectPicturesOfAnApplyAreKeptFirstAndComeBackWithUndo()
    {
        string[] names = ["Grove", "Wharf"];
        string Picture(AppHarness app, string name) => Path.Combine(app.GameRoot, "images", "thumbnails", name + ".jpg");
        AppHarness.Run(
            app =>
            {
                foreach (var name in names)
                {
                    new FakeGameTree(Path.Combine(app.GameRoot, "images")).File("thumbnails", name + ".jpg", "the game's " + name);
                }

                SyntheticImage.SavePng(app.InGame("Backgrounds", "BG_Grove.jpg"), 100, 50, (_, _) => (255, 0, 0, 255));
                SyntheticImage.SavePng(app.InGame("Backgrounds", "BG_Wharf.jpg"), 100, 50, (_, _) => (0, 0, 255, 255));
            },
            async app =>
            {
                await app.Shell.RunGameWriteAsync(
                    "Applying", GroveA, (_, _) => Task.CompletedTask, "Applied.", artMaps: app.Shell.Snapshot!.Catalog.Maps);

                foreach (var name in names)
                {
                    Assert.Equal(
                        "the game's " + name,
                        File.ReadAllText(Path.Combine(app.AppData, ThumbnailWriter.OriginalsFolderName, name + ".jpg")));
                    var (r, _, b) = SyntheticImage.PixelAt(SyntheticImage.DecodeJpeg(File.ReadAllBytes(Picture(app, name))), 100, 80);
                    Assert.Equal(name == "Grove", r > b);
                }

                await app.Shell.Status.UndoCommand.ExecuteAsync(null);

                Assert.All(names, name => Assert.Equal("the game's " + name, File.ReadAllText(Picture(app, name))));
            });
    }
}
