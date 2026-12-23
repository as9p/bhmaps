using BhMaps.App.ViewModels;
using BhMaps.Core.Imaging;
using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;
using BhMaps.Core.Operations;
using BhMaps.Core.Packs;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>Opening a pack's platforms in the editor and saving them again must leave the art as it was: a save
/// writes over the pack's files, so whatever the editor failed to load is gone.</summary>
public class PlatformEditorSaveTests
{
    private static readonly string A = Path.Combine("Grove", "a.png");

    private static readonly string B = Path.Combine("Grove", "b.png");

    /// <summary>Grove with two pieces side by side.</summary>
    private static MapEntry Grove()
    {
        var level = new LevelDesc(
            "Grove",
            "Grove",
            new CameraBounds(0, 0, 100, 50),
            [new LevelBackground("BG_Grove.jpg", null, null)],
            [new PlatformNode(0, 0, 1, 1, 1, 0, null, [new LevelAsset("a.png", 0, 0, 20, 10), new LevelAsset("b.png", 50, 0, 20, 10)], [])]);
        return new MapEntry("Grove", "Grove", level, [level], [], ["BG_Grove.jpg"], [A, B]);
    }

    private static void Png(string path, byte red, byte green, byte blue) =>
        SyntheticImage.SavePng(path, 20, 10, (_, _) => (red, green, blue, 255));

    /// <summary>Grey pieces in the game and the Default pack, green ones in the pack Mine.</summary>
    private static void Arrange(AppHarness app)
    {
        foreach (var piece in new[] { A, B })
        {
            Png(app.InGame(piece), 128, 128, 128);
            Png(app.InPack("Default", piece), 128, 128, 128);
            Png(app.InPack("Mine", piece), 0, 200, 0);
        }
    }

    private static string Picture(AppHarness app, string name, byte red, byte green, byte blue)
    {
        var path = Path.Combine(app.Root, name);
        Png(path, red, green, blue);
        return path;
    }

    private static void Remember(AppHarness app, PlatformPieceEntry a, PlatformPieceEntry b)
    {
        var record = new PlatformEditRecord();
        record.SetMap("Grove", DateTimeOffset.UnixEpoch, new Dictionary<string, PlatformPieceEntry> { [A] = a, [B] = b });
        record.Save(app.InPack("Mine"));
    }

    private static PlatformEditorViewModel Open(AppHarness app)
    {
        var snapshot = app.Shell.Snapshot!;
        return new PlatformEditorViewModel(
            app.Services,
            app.Dialogs,
            snapshot.Packs,
            snapshot.MapStatuses,
            new PlatformEditorRequest([Grove()], snapshot.Packs.Single(p => p.Name == "Mine")));
    }

    private static async Task OpenAndSave(AppHarness app, Action<PlatformEditorViewModel>? change = null)
    {
        var editor = Open(app);
        change?.Invoke(editor);
        await editor.SaveOnlyCommand.ExecuteAsync(null);
        Assert.Empty(app.Dialogs.Errors);
        Assert.NotNull(editor.Saved);
        editor.Cleanup();
    }

    private static (byte R, byte G, byte B) Colour(AppHarness app, string piece) =>
        SyntheticImage.PixelAt(SyntheticImage.DecodePng(app.InPack("Mine", piece)), 10, 5);

    [Fact]
    public void SavingAPacksOwnArtTwiceKeepsIt() =>
        AppHarness.Run(Arrange, async app =>
        {
            await OpenAndSave(app);
            Assert.Equal((0, 200, 0), Colour(app, A));

            await OpenAndSave(app);

            Assert.Equal((0, 200, 0), Colour(app, A));
        });

    [Fact]
    public void SavingAPacksOwnArtWithAChangeKeepsTheChangeAndTheArt() =>
        AppHarness.Run(Arrange, async app =>
        {
            await OpenAndSave(app, editor => editor.Pieces[0].Darken = 50);
            var once = Colour(app, A);
            Assert.InRange(once.G, 60, 140);

            await OpenAndSave(app);

            Assert.Equal(once, Colour(app, A));
        });

    [Fact]
    public void AnUntouchedPieceStillReopensWithItsValues() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                File.Copy(app.InGame(A), app.InPack("Mine", A), overwrite: true);
            },
            async app =>
            {
                await OpenAndSave(app, editor => editor.Pieces[0].Darken = 50);

                var editor = Open(app);

                Assert.Equal(50, editor.Pieces[0].Darken);
                Assert.Equal(app.InPack("Default", A), editor.Pieces[0].OriginalPath);
                editor.Cleanup();
            });

    /// <summary>What 3.11.3 and before wrote down for a pack's own art: Own with every value at rest.</summary>
    [Fact]
    public void ARecordFromAnOlderVersionOpensOnThePacksArt() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var entry = new PlatformPieceEntry { Art = PlatformArt.Own, Hash = Hashing.FileHasher.Hash(app.InPack("Mine", A)) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), Colour(app, A));
            });

    /// <summary>The same with a slider moved: the values are of the pack's art, not of the Default pack's.</summary>
    [Fact]
    public void AnOlderRecordWithValuesOverOwnArtKeepsTheSavedArt() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var entry = new PlatformPieceEntry
                {
                    Art = PlatformArt.Own,
                    Darken = 50,
                    Hash = Hashing.FileHasher.Hash(app.InPack("Mine", A)),
                };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), Colour(app, A));
            });

    /// <summary>Art that is the untouched piece plus something drawn where that piece is empty is still the pack's
    /// own, although every pixel the two share fits the values.</summary>
    [Fact]
    public void AnOlderRecordOverArtWithAdditionsKeepsTheAdditions() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                SyntheticImage.SavePng(app.InPack("Default", A), 20, 10, (x, _) => (128, 128, 128, (byte)(x < 10 ? 255 : 0)));
                SyntheticImage.SavePng(app.InPack("Mine", A), 20, 10, (x, _) => x < 10 ? ((byte)64, (byte)64, (byte)64, (byte)255) : ((byte)0, (byte)200, (byte)0, (byte)255));
                var entry = new PlatformPieceEntry { Art = PlatformArt.Own, Darken = 50, Hash = Hashing.FileHasher.Hash(app.InPack("Mine", A)) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), SyntheticImage.PixelAt(SyntheticImage.DecodePng(app.InPack("Mine", A)), 15, 5));
            });

    [Fact]
    public void ASmallMarkOnALargePieceIsStillOwnArt() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                SyntheticImage.SavePng(app.InPack("Default", A), 400, 100, (_, _) => (128, 128, 128, 255));
                SyntheticImage.SavePng(
                    app.InPack("Mine", A), 400, 100, (x, y) => x < 5 && y < 5 ? ((byte)0, (byte)200, (byte)0, (byte)255) : ((byte)64, (byte)64, (byte)64, (byte)255));
                var entry = new PlatformPieceEntry { Art = PlatformArt.Own, Darken = 50, Hash = Hashing.FileHasher.Hash(app.InPack("Mine", A)) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), SyntheticImage.PixelAt(SyntheticImage.DecodePng(app.InPack("Mine", A)), 2, 2));
            });

    [Fact]
    public void AnOwnPieceOfAnotherSizeFadedToNothingReopensAtZero() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                SyntheticImage.SavePng(app.InPack("Mine", A), 30, 15, (_, _) => (0, 200, 0, 255));
            },
            async app =>
            {
                await OpenAndSave(app, editor => editor.Pieces[0].Opacity = 0);
                await OpenAndSave(app);

                Assert.Equal(0, PlatformEditRecord.Load(app.InPack("Mine")).Entry("Grove", A)!.Opacity);
            });

    /// <summary>A picture laid on a pack's own piece takes that piece's shape and shows its art around the
    /// picture. The untouched piece has neither.</summary>
    [Theory]
    [InlineData(PlatformArt.EachPiece)]
    [InlineData(PlatformArt.Across)]
    public void APictureOnAPacksOwnPieceKeepsThePieceAroundIt(PlatformArt art) =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                SyntheticImage.SavePng(
                    app.InPack("Mine", A), 20, 10, (x, _) => x is > 5 and < 15 ? ((byte)200, (byte)0, (byte)0, (byte)255) : ((byte)0, (byte)200, (byte)0, (byte)255));
                var picture = Path.Combine(app.Root, "square.png");
                SyntheticImage.SavePng(picture, 10, 10, (_, _) => (200, 0, 0, 255));
                var entry = new PlatformPieceEntry
                {
                    Art = art,
                    Picture = picture,
                    Fit = PictureFit.Fit,
                    Hash = Hashing.FileHasher.Hash(app.InPack("Mine", A)),
                };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), SyntheticImage.PixelAt(SyntheticImage.DecodePng(app.InPack("Mine", A)), 1, 5));
            });

    [Fact]
    public void APictureOnAnUntouchedPieceReopensAsThePicture() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                File.Copy(app.InGame(A), app.InPack("Mine", A), overwrite: true);
                var entry = new PlatformPieceEntry { Art = PlatformArt.EachPiece, Picture = Picture(app, "red.png", 200, 0, 0), Darken = 30 };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);
                await OpenAndSave(app);

                var saved = PlatformEditRecord.Load(app.InPack("Mine")).Entry("Grove", A)!;
                Assert.Equal((PlatformArt.EachPiece, (int?)30), (saved.Art, saved.Darken));
            });

    /// <summary>A save that stops halfway has already put the values into the first files, so trying again must
    /// not lay them on a second time.</summary>
    [Fact]
    public void SavingAgainAfterAFailedSaveAppliesTheValuesOnce() =>
        AppHarness.Run(Arrange, async app =>
        {
            var editor = Open(app);
            editor.Pieces[0].Darken = 50;
            using (File.Open(app.InPack("Mine", B), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                editor.Pieces[1].Darken = 50;
                await editor.SaveOnlyCommand.ExecuteAsync(null);
            }

            Assert.Single(app.Dialogs.Errors);
            Assert.Null(editor.Saved);
            await editor.SaveOnlyCommand.ExecuteAsync(null);
            editor.Cleanup();

            Assert.InRange(Colour(app, A).G, 90, 110);
            Assert.InRange(Colour(app, B).G, 90, 110);
        });

    /// <summary>Two maps of one batch share a file. It is written once, for the first of them, and the row of the
    /// second starts from it too.</summary>
    [Fact]
    public void AFailedBatchAppliesTheValuesOfASharedFileOnce() =>
        AppHarness.Run(Arrange, async app =>
        {
            var snapshot = app.Shell.Snapshot!;
            var editor = new PlatformEditorViewModel(
                app.Services,
                app.Dialogs,
                snapshot.Packs,
                snapshot.MapStatuses,
                new PlatformEditorRequest([Grove(), Grove()], snapshot.Packs.Single(p => p.Name == "Mine")));
            editor.Pieces[0].Darken = 50;
            editor.CurrentIndex = 1;
            editor.Pieces[0].Darken = 50;
            editor.CurrentIndex = 0;
            using (File.Open(app.InPack("Mine", B), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                editor.Pieces[1].Darken = 50;
                await editor.SaveOnlyCommand.ExecuteAsync(null);
            }

            Assert.Single(app.Dialogs.Errors);
            editor.CurrentIndex = 1;
            await editor.SaveOnlyCommand.ExecuteAsync(null);
            editor.Cleanup();

            Assert.InRange(Colour(app, A).G, 90, 110);
        });

    /// <summary>Start fresh while the remembered picture is still loading must not be undone by it.</summary>
    [Fact]
    public void StartFreshDuringTheLoadWins() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var entry = new PlatformPieceEntry { Art = PlatformArt.Across, Picture = Picture(app, "red.png", 200, 0, 0) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                var editor = Open(app);
                var pressed = false;
                editor.PropertyChanged += (_, e) =>
                {
                    // Raised once the picture is read and before the pieces are cut from it.
                    if (e.PropertyName == nameof(editor.CanUseFit) && !pressed)
                    {
                        pressed = true;
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => editor.StartFreshCommand.Execute(null));
                    }
                };
                await editor.SaveOnlyCommand.ExecuteAsync(null);

                Assert.True(pressed);
                Assert.Equal("", editor.ImageError);
                Assert.All(editor.Pieces, p => Assert.Equal((PieceArt.Original, ""), (p.Art, p.Note)));
                editor.Cleanup();
            });

    [Fact]
    public void StartFreshFromTheMapsPageGoesBackToThePacksArt() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var entry = new PlatformPieceEntry { Art = PlatformArt.Own, Hash = Hashing.FileHasher.Hash(app.InPack("Mine", A)) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                var snapshot = app.Shell.Snapshot!;
                var editor = new PlatformEditorViewModel(
                    app.Services,
                    app.Dialogs,
                    snapshot.Packs,
                    snapshot.MapStatuses,
                    new PlatformEditorRequest([Grove()], null, SourcePack: snapshot.Packs.Single(p => p.Name == "Mine")));

                editor.StartFreshCommand.Execute(null);
                await editor.SaveOnlyCommand.ExecuteAsync(null);
                editor.Cleanup();

                Assert.Equal((0, 200, 0), Colour(app, A));
            });

    /// <summary>The Maps page opens the editor without a pack, and Save goes back into the pack whose values it
    /// found, while the game may be wearing something else for one piece.</summary>
    [Fact]
    public void OpenedFromTheMapsPageItReadsThePackItSavesInto() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                File.Copy(app.InPack("Mine", A), app.InGame(A), overwrite: true);
                var entry = new PlatformPieceEntry { Art = PlatformArt.WorkingCopy, Hash = Hashing.FileHasher.Hash(app.InPack("Mine", B)) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                var snapshot = app.Shell.Snapshot!;
                var editor = new PlatformEditorViewModel(
                    app.Services,
                    app.Dialogs,
                    snapshot.Packs,
                    snapshot.MapStatuses,
                    new PlatformEditorRequest([Grove()], null, SourcePack: snapshot.Packs.Single(p => p.Name == "Mine")));
                Assert.Equal("Mine", editor.PackName);

                await editor.SaveOnlyCommand.ExecuteAsync(null);
                editor.Cleanup();

                Assert.Equal((0, 200, 0), Colour(app, B));
            });

    [Fact]
    public void ACutThatFailsOnOnePieceKeepsTheOthersSavedFiles() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                File.WriteAllText(app.InPack("Default", B), "not a picture");
                var entry = new PlatformPieceEntry { Art = PlatformArt.Across, Picture = Picture(app, "red.png", 200, 0, 0) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), Colour(app, A));
                Assert.Equal((0, 200, 0), Colour(app, B));
            });

    [Fact]
    public void APieceWhosePictureIsGoneKeepsItsSavedFile() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var entry = new PlatformPieceEntry { Art = PlatformArt.EachPiece, Picture = Path.Combine(app.Root, "gone.png") };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), Colour(app, A));
            });

    [Theory]
    [InlineData(PlatformArt.EachPiece)]
    [InlineData(PlatformArt.Across)]
    public void OneUnreadablePictureCostsNoPieceItsArt(PlatformArt art) =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var broken = Path.Combine(app.Root, "broken.png");
                File.WriteAllText(broken, "not a picture");
                Remember(
                    app,
                    new PlatformPieceEntry { Art = art, Picture = broken, Darken = 50 },
                    new PlatformPieceEntry { Art = art, Picture = Picture(app, "red.png", 200, 0, 0) });
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((0, 200, 0), Colour(app, A));
                Assert.Equal((200, 0, 0), Colour(app, B));
            });

    [Fact]
    public void SavingAtOnceWaitsForTheRememberedPictures() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var entry = new PlatformPieceEntry { Art = PlatformArt.EachPiece, Picture = Picture(app, "red.png", 200, 0, 0) };
                Remember(app, entry, entry);
            },
            async app =>
            {
                await OpenAndSave(app);

                Assert.Equal((200, 0, 0), Colour(app, A));
                Assert.Equal((200, 0, 0), Colour(app, B));
            });

    [Fact]
    public void EachPieceKeepsTheFitItWasCutWith() =>
        AppHarness.Run(
            app =>
            {
                Arrange(app);
                var picture = Picture(app, "red.png", 200, 0, 0);
                Remember(
                    app,
                    new PlatformPieceEntry { Art = PlatformArt.EachPiece, Picture = picture, Fit = PictureFit.Fill, PanX = 0.2, PanY = 0.3, Zoom = 2 },
                    new PlatformPieceEntry { Art = PlatformArt.EachPiece, Picture = picture, Fit = PictureFit.Fit, PanX = 0.5, PanY = 0.5, Zoom = 1 });
            },
            async app =>
            {
                await OpenAndSave(app);

                var record = PlatformEditRecord.Load(app.InPack("Mine"));
                var (a, b) = (record.Entry("Grove", A)!, record.Entry("Grove", B)!);
                Assert.Equal((PictureFit.Fill, 0.2, 0.3, 2.0), (a.Fit, a.PanX, a.PanY, a.Zoom));
                Assert.Equal((PictureFit.Fit, 0.5, 0.5, 1.0), (b.Fit, b.PanX, b.PanY, b.Zoom));
            });
}
