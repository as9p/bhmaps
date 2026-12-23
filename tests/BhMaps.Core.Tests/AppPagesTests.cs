using BhMaps.App.ViewModels;
using BhMaps.App.ViewModels.Pages;
using BhMaps.Core.Hashing;
using BhMaps.Core.Packs;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>What the pages offer and say after a click.</summary>
public class AppPagesTests
{
    private const string Slot = "BG_Grove.jpg";

    private static List<string> TitlesOn(AppHarness app, string folder) =>
        [.. app.Shell.Backgrounds.Rows.Single(r => r.FolderName == folder).Pictures.Select(p => p.Title)];

    /// <summary>Add pictures, then on one map: only that map's row is built again, but every row offers it.</summary>
    [Fact]
    public void ANewPictureOnOneMapIsOfferedOnEveryMap() =>
        AppHarness.Run(
            app =>
            {
                Directory.CreateDirectory(app.InGame("Grove"));
                Directory.CreateDirectory(app.InGame("Wharf"));
            },
            async app =>
            {
                var picture = app.InPack("Mine", "Backgrounds", "sunset.jpg");
                SyntheticImage.SaveQuadrants(picture, 40, 20);

                await app.Shell.ApplyPictureAsync(
                    picture, [app.Shell.Snapshot!.Catalog.Maps.Single(m => m.FolderName == "Grove")], "sunset", "Mine");

                Assert.Contains("sunset", TitlesOn(app, "Grove"));
                Assert.Contains("sunset", TitlesOn(app, "Wharf"));
                Assert.Equal("My Backgrounds (1)", app.Shell.Backgrounds.PicturesLabel);
            });

    /// <summary>The Default pack's own files are the game's, whichever way the page is brought up to date.</summary>
    [Fact]
    public void TheGamesOwnFilesNeverCountAsMyBackgrounds() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InPack("Default", "Backgrounds", "BG_Old.jpg"), 40, 20);
                SyntheticImage.SaveQuadrants(app.InGame("Backgrounds", "BG_Old.jpg"), 40, 20);
                Directory.CreateDirectory(app.InGame("Grove"));
            },
            async app =>
            {
                Assert.Equal("My Backgrounds (0)", app.Shell.Backgrounds.PicturesLabel);

                SyntheticImage.SaveQuadrants(app.InPack("Default", "Backgrounds", "BG_Older.jpg"), 60, 20);
                await app.Shell.RescanAsync(["Grove"]);

                Assert.Equal("My Backgrounds (0)", app.Shell.Backgrounds.PicturesLabel);
            });

    [Fact]
    public void ResetAllWithoutADefaultPackDoesNotSayDefaultPack() =>
        AppHarness.Run(
            app => SyntheticImage.SaveQuadrants(app.InGame("Grove", "a.png"), 20, 10),
            async app =>
            {
                Assert.Null(app.Shell.Snapshot!.DefaultPack);

                await app.Shell.Maps.ResetAllCommand.ExecuteAsync(null);

                Assert.False(File.Exists(app.InGame("Grove", "a.png")));
                Assert.DoesNotContain("Default pack", app.Shell.Status.Text);
            });

    /// <summary>A pack found outside packs\ is read-only, so nothing that takes art out of it is offered: the delete
    /// would fail and still put the map in the game back to default.</summary>
    [Fact]
    public void AReadOnlyPackOffersNoDeleteOrMove() =>
        AppHarness.Run(
            app =>
            {
                Directory.CreateDirectory(app.InGame("Grove"));
                SyntheticImage.SaveQuadrants(Path.Combine(app.Library, "Found", "mapArt", "Grove", "a.png"), 20, 10);
                SyntheticImage.SaveQuadrants(Path.Combine(app.Library, "Found", "mapArt", "Backgrounds", "sunset.jpg"), 40, 20);
            },
            app =>
            {
                var pack = app.Shell.Snapshot!.Packs.Single();
                Assert.True(pack.IsDiscovered);
                var page = app.Shell.PackDetail;
                page.Pack = pack;
                page.Refresh(app.Shell.Snapshot);

                foreach (var tile in page.Items.ToList())
                {
                    page.BuildTileMenu(tile);
                    Assert.DoesNotContain(tile.MenuItems, i => i.IsDestructive || i.Text.StartsWith("Move"));
                    page.CopyTileToClipboard(tile, cut: true);
                    Assert.Null(app.Shell.PackClipboard);
                }

                Assert.Equal(2, page.Items.Count);
                var picture = app.Shell.Backgrounds.Rows.SelectMany(r => r.Pictures).OfType<CustomPictureTileViewModel>().First();
                picture.RebuildMenu();
                Assert.DoesNotContain(picture.MenuItems, i => i.IsDestructive || i.Text == "Rename");
                return Task.CompletedTask;
            });

    /// <summary>The window's X during a write waits for it; during a scan it does not.</summary>
    [Fact]
    public void ClosingWaitsForAWriteAndNotForAScan() =>
        AppHarness.Run(
            app => Directory.CreateDirectory(app.InGame("Grove")),
            async app =>
            {
                Assert.True(app.Shell.AskToClose());

                var scan = app.Shell.RescanAsync();
                Assert.True(app.Shell.IsBusy);
                Assert.True(app.Shell.AskToClose());
                await scan;

                var gate = new TaskCompletionSource();
                var write = app.Shell.RunGameWriteAsync("Applying", [], (_, _) => gate.Task, "Applied.");
                await Task.Delay(50);
                Assert.False(app.Shell.AskToClose());
                gate.SetResult();
                await write;

                Assert.True(app.Shell.CloseWhenDone);
                Assert.True(app.Shell.AskToClose());
            });

    /// <summary>The scan a write ends with has steps of its own; closing between them would drop what the write still
    /// has to say, such as the files it could not write.</summary>
    [Fact]
    public void ClosingWaitsForTheWholeOfAWrite() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InGame("Grove", "p.png"), 40, 20);
                SyntheticImage.SaveQuadrants(app.InPack("Default", "Grove", "p.png"), 40, 20);
            },
            async app =>
            {
                Task write = Task.CompletedTask;
                var early = 0;
                var asked = 0;
                app.Shell.PropertyChanged += (_, e) =>
                {
                    // As the window does it: behind whatever the write goes on to do.
                    _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        () =>
                        {
                            if (app.Shell.CloseWhenDone && app.Shell.CanCloseNow)
                            {
                                asked++;
                                early += write.IsCompleted ? 0 : 1;
                            }
                        });
                };
                for (var i = 0; i < 10; i++)
                {
                    var gate = new TaskCompletionSource();
                    write = app.Shell.RunGameWriteAsync("Applying", [], (_, _) => gate.Task, "Applied.");
                    await Task.Delay(20);
                    Assert.False(app.Shell.AskToClose());
                    gate.SetResult();
                    await write;
                    await Task.Delay(20);
                    app.Shell.StayOpen();
                }

                Assert.NotEqual(0, asked);
                Assert.Equal(0, early);
            });

    /// <summary>A picture saved with Add as new has its values in it too, under its own entry.</summary>
    [Fact]
    public void EditingAPictureAddedAsNewDoesNotApplyTheSlotsValuesToIt() =>
        AppHarness.Run(
            app =>
            {
                var original = Path.Combine(app.Root, "original.jpg");
                SyntheticImage.SaveQuadrants(original, 400, 200);
                var record = new BackgroundEditRecord();
                foreach (var name in new[] { Slot, "Grove dark.jpg" })
                {
                    var file = app.InPack("Mine", "Backgrounds", name);
                    SyntheticImage.SaveQuadrants(file, 410, 200);
                    record.Set(
                        Path.Combine("Backgrounds", name),
                        new BackgroundSlotEntry { Picture = original, Darken = name == Slot ? 40 : 25, Hash = FileHasher.Hash(file) });
                }

                record.Save(app.InPack("Mine"));
            },
            async app =>
            {
                await app.Shell.RescanAsync();
                var editor = Editor(app, app.InPack("Mine", "Backgrounds", "Grove dark.jpg"), "Mine");

                Assert.Equal(Path.Combine(app.Root, "original.jpg"), editor.SourcePath);
                Assert.Equal(25, editor.DarkenPercent);
            });

    [Fact]
    public void TheBackgroundEditorStaysOpenWhileItSaves() =>
        AppHarness.Run(
            app => SyntheticImage.SaveQuadrants(app.InPack("Mine", "Backgrounds", "sunset.jpg"), 400, 200),
            async app =>
            {
                var editor = Editor(app, app.InPack("Mine", "Backgrounds", "sunset.jpg"), "Mine");
                var closableAtTheEnd = false;
                editor.CloseRequested += _ => closableAtTheEnd = editor.CanCloseWindow;

                var save = editor.SaveOnlyCommand.ExecuteAsync(null);

                Assert.False(editor.CanCloseWindow);
                Assert.False(editor.SaveAndApplyCommand.CanExecute(null));
                await save;
                Assert.True(closableAtTheEnd);
                Assert.True(File.Exists(app.InPack("Mine", "Backgrounds", Slot)));
            });

    private static BackgroundEditorViewModel Editor(AppHarness app, string path, string? packName) =>
        new(
            app.Services,
            app.Dialogs,
            [MapSlotChoice.AllMaps, new MapSlotChoice(Slot, "Twilight Grove")],
            ["Mine"],
            new BackgroundEditorRequest(path, packName, Slot, app.Shell.Snapshot!.Packs.Single(p => p.Name == "Mine")));

    /// <summary>Mine holds a background for Grove that was made from <paramref name="picture"/> with a darken.</summary>
    private static void Edited(AppHarness app, string picture)
    {
        var file = app.InPack("Mine", "Backgrounds", Slot);
        SyntheticImage.SaveQuadrants(file, 40, 20);
        Directory.CreateDirectory(app.InGame("Backgrounds"));
        File.Copy(file, app.InGame("Backgrounds", Slot));
        var record = BackgroundEditRecord.Load(app.InPack("Mine"));
        record.Set(
            Path.Combine("Backgrounds", Slot),
            new BackgroundSlotEntry { SavedAt = DateTimeOffset.Now, Picture = picture, Darken = 40, Hash = FileHasher.Hash(file) });
        record.Save(app.InPack("Mine"));
    }

    /// <summary>The saved file already has the darken in it, so the values go back on the picture it was made from.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EditingASavedBackgroundStartsFromItsPicture(bool fromTheGame) =>
        AppHarness.Run(
            app => Edited(app, SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "original.png"), 60, 30)),
            app =>
            {
                var editor = Editor(
                    app,
                    fromTheGame ? app.InGame("Backgrounds", Slot) : app.InPack("Mine", "Backgrounds", Slot),
                    fromTheGame ? null : "Mine");

                Assert.Equal(40, editor.DarkenPercent);
                Assert.Equal(Path.Combine(app.Root, "original.png"), editor.SourcePath);

                editor.StartFreshCommand.Execute(null);

                Assert.Equal(0, editor.DarkenPercent);
                Assert.Equal(Path.Combine(app.Root, "original.png"), editor.SourcePath);
                return Task.CompletedTask;
            });

    [Theory]
    [InlineData("gone")]
    [InlineData("itself")]
    [InlineData("replaced since")]
    public void ValuesAlreadyInTheFileAreNotAppliedAgain(string why) =>
        AppHarness.Run(
            app =>
            {
                var file = app.InPack("Mine", "Backgrounds", Slot);
                Edited(app, why == "itself" ? file : Path.Combine(app.Root, "original.png"));
                if (why == "replaced since")
                {
                    SyntheticImage.SaveQuadrants(Path.Combine(app.Root, "original.png"), 60, 30);
                    SyntheticImage.SaveQuadrants(file, 80, 20);
                }
            },
            app =>
            {
                var file = app.InPack("Mine", "Backgrounds", Slot);

                var editor = Editor(app, file, "Mine");

                Assert.Equal(file, editor.SourcePath);
                Assert.Equal(0, editor.DarkenPercent);
                Assert.False(editor.HasValuesFrom);
                Assert.Equal("Mine", editor.PackName);
                return Task.CompletedTask;
            });
}
