using System.Windows.Media;
using System.Windows.Media.Imaging;
using BhMaps.App.Services;
using BhMaps.App.ViewModels;
using BhMaps.Core.Hashing;
using BhMaps.Core.Imaging;
using BhMaps.Core.LevelData;
using BhMaps.Core.Operations;
using BhMaps.Core.Settings;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>One file the app cannot read, or reads halfway, costs that file and nothing else.</summary>
public class BadFileTests
{
    /// <summary>A GIF that ends before its first picture. Windows opens it and then has no frame to give.</summary>
    private static string EmptyGif(string path)
    {
        File.WriteAllBytes(path, [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0, 0x3B]);
        return path;
    }

    [Fact]
    public void ADamagedPictureIsOneFailureOfAnImport()
    {
        using var tmp = new TempDir();
        var bad = EmptyGif(tmp.Sub("bad.gif"));
        var good = SyntheticImage.SaveQuadrants(tmp.Sub("good.png"), 40, 20);

        var result = PictureImporter.Import([bad, good], tmp.Sub("library"), "Mine", PictureFit.Fill);

        Assert.Equal(["good.jpg"], result.Written);
        Assert.Single(result.Failures);
    }

    [Fact]
    public void ADamagedPictureIsOneFailureOfAnApply()
    {
        using var tmp = new TempDir();

        var result = BackgroundApplier.Apply(EmptyGif(tmp.Sub("bad.gif")), tmp.Sub("game"), ["BG_Grove.jpg"]);

        Assert.Equal(0, result.Copied);
        Assert.Single(result.Failures);
    }

    [Fact]
    public void ANewlyDismissedNoteSurvivesTheNextSave()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("settings.json");
        SettingsStore.Save(path, AppSettings.Default with { DismissedTransparentNotes = new Dictionary<string, int> { ["dark"] = 1 } });

        var next = SettingsStore.Load(path) with { DismissedTransparentNotes = new Dictionary<string, int> { ["dark"] = 1, ["demo"] = 4 } };
        SettingsStore.Save(path, next);

        Assert.True(SettingsStore.Load(path).IsTransparentNoteDismissed("demo", 4));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Size\":3,\"MtimeTicks\":0,\"Sha256\":null}")]
    public void AnEmptyHashEntryIsComputedAgain(string entry)
    {
        using var tmp = new TempDir();
        var file = tmp.Sub("a.png");
        File.WriteAllText(file, "abc");
        var cache = tmp.Sub("hashcache.json");
        File.WriteAllText(cache, $"{{{System.Text.Json.JsonSerializer.Serialize(file)}:{entry}}}");

        Assert.Equal(FileHasher.Hash(file), HashCache.Load(cache).GetOrCompute(file, 3, 0));
    }

    /// <summary>A phone writes the picture lying down and says in the file which way is up.</summary>
    private static void SaveTurned(string path, int width, int height, ushort orientation)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Bgr: the left half red, the right half blue.
                pixels[(((y * width) + x) * 3) + (x < width / 2 ? 2 : 0)] = 255;
            }
        }

        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", orientation);
        var encoder = new JpegBitmapEncoder { QualityLevel = 100 };
        encoder.Frames.Add(BitmapFrame.Create(
            BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3), null, metadata, null));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(3, false, false)]
    [InlineData(4, true, false)]
    [InlineData(5, true, true)]
    [InlineData(6, true, true)]
    [InlineData(7, false, true)]
    [InlineData(8, false, true)]
    public void APhonePictureStandsUp(int orientation, bool redFirst, bool turned)
    {
        using var tmp = new TempDir();
        SaveTurned(tmp.Sub("phone.jpg"), 80, 40, (ushort)orientation);

        var source = BackgroundFitter.LoadSource(tmp.Sub("phone.jpg"));

        Assert.Equal(turned ? (40, 80) : (80, 40), (source.PixelWidth, source.PixelHeight));
        var first = SyntheticImage.PixelAt(source, 10, 10);
        Assert.Equal(redFirst, first.R > first.B);
    }

    /// <summary>The game does not read the turn, so a picture of the right size is still written out upright.</summary>
    [Fact]
    public void ATurnedPictureOfTheGamesSizeIsWrittenUpright()
    {
        using var tmp = new TempDir();
        SaveTurned(tmp.Sub("phone.jpg"), BackgroundFitter.OutputWidth, BackgroundFitter.OutputHeight, 3);

        BackgroundApplier.Apply(tmp.Sub("phone.jpg"), tmp.Sub("game"), ["BG_Grove.jpg"]);

        var written = SyntheticImage.DecodeJpeg(File.ReadAllBytes(Path.Combine(tmp.Sub("game"), "Backgrounds", "BG_Grove.jpg")));
        var left = SyntheticImage.PixelAt(written, 100, 100);
        Assert.True(left.B > left.R);
    }

    [Fact]
    public void ALockedPackFileDoesNotStopTheScan() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InGame("Grove", "a.png"), 20, 10);
                SyntheticImage.SaveQuadrants(app.InPack("Mine", "Grove", "a.png"), 20, 10);
                SyntheticImage.SaveQuadrants(app.InPack("Other", "Grove", "a.png"), 30, 10);
            },
            async app =>
            {
                var locked = app.InPack("Other", "Grove", "a.png");
                SyntheticImage.SaveQuadrants(locked, 40, 10);
                using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    SyntheticImage.SaveQuadrants(app.InPack("New", "Grove", "a.png"), 50, 10);
                    await app.Shell.RescanAsync();
                }

                Assert.Empty(app.Dialogs.Errors);
                Assert.Contains(app.Shell.Snapshot!.Packs, p => p.Name == "New");
            });

    /// <summary>The scan could not tell whose art the locked file is, so it does not go into Default as the game's own.
    /// </summary>
    [Fact]
    public void ALockedGameFileIsNotTakenForTheGamesOwn() =>
        AppHarness.Run(
            app =>
            {
                SyntheticImage.SaveQuadrants(app.InGame("Grove", "a.png"), 20, 10);
                SyntheticImage.SaveQuadrants(app.InPack("Default", "Grove", "a.png"), 20, 10);
                SyntheticImage.SaveQuadrants(app.InPack("Mine", "Grove", "b.png"), 30, 10);
            },
            async app =>
            {
                var modded = app.InGame("Grove", "b.png");
                File.Copy(app.InPack("Mine", "Grove", "b.png"), modded);
                using (File.Open(modded, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await app.Shell.RescanAsync();
                }

                // A try at copying it would have failed on the lock and said so.
                Assert.Empty(app.Dialogs.Failures);
                Assert.False(File.Exists(app.InPack("Default", "Grove", "b.png")));
            });

    [Fact]
    public void ALockedFileDoesNotStopARefreshOfTheRest() =>
        AppHarness.Run(
            app =>
            {
                foreach (var name in new[] { "a.png", "b.png" })
                {
                    SyntheticImage.SaveQuadrants(app.InGame("Grove", name), 20, 10);
                    SyntheticImage.SaveQuadrants(app.InPack("Mine", "Grove", name), 30, 10);
                }
            },
            async app =>
            {
                var pack = app.Shell.Snapshot!.Packs.Single(p => p.Name == "Mine");
                await app.Shell.Maps.ApplyPackToAsync(app.Shell.Snapshot.Catalog.Maps, pack);
                SyntheticImage.SaveQuadrants(app.InPack("Mine", "Grove", "a.png"), 40, 10);
                SyntheticImage.SaveQuadrants(app.InPack("Mine", "Grove", "b.png"), 40, 10);

                using (File.Open(app.InPack("Mine", "Grove", "b.png"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await app.Shell.RefreshGameCommand.ExecuteAsync(null);
                }

                Assert.Empty(app.Dialogs.Errors);
                Assert.Equal(
                    File.ReadAllBytes(app.InPack("Mine", "Grove", "a.png")), File.ReadAllBytes(app.InGame("Grove", "a.png")));
            });

    [Fact]
    public void TheEditorsSourceRowShowsAPhonePictureUpright() =>
        AppHarness.Run(
            _ => { },
            async app =>
            {
                var phone = Path.Combine(app.Root, "phone.jpg");
                SaveTurned(phone, 80, 40, 6);
                var editor = new BackgroundEditorViewModel(
                    app.Services, app.Dialogs, [MapSlotChoice.AllMaps], [], new BackgroundEditorRequest(phone, null, null));

                for (var i = 0; i < 200 && editor.SourceDetail.Length == 0; i++)
                {
                    await Task.Delay(20);
                }

                Assert.EndsWith("40 x 80", editor.SourceDetail);
                var thumbnail = Assert.IsAssignableFrom<BitmapSource>(editor.SourceThumbnail);
                Assert.True(thumbnail.PixelHeight > thumbnail.PixelWidth);
            });

    /// <summary>Steam still writing one of the four files: what was read is shown, but not kept for the next start.
    /// </summary>
    [Fact]
    public void AHalfReadGameIsReadAgain() =>
        AppHarness.Run(
            _ => { },
            async app =>
            {
                var folder = Path.Combine(app.Root, "other appdata");
                Directory.CreateDirectory(folder);
                var service = new LevelDataService(folder, () => app.GameRoot);
                using (File.Open(Path.Combine(app.GameRoot, "Init.swz"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await service.RefreshAsync();
                }

                Assert.Empty(service.Model!.Types);
                Assert.True(service.IsStale());
                Assert.False(new LevelDataService(folder, () => app.GameRoot).LoadCached());

                await service.RefreshAsync();

                Assert.NotEmpty(service.Model!.Types);
                Assert.False(service.IsStale());
                Assert.True(new LevelDataService(folder, () => app.GameRoot).LoadCached());
            });
}
