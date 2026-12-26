using BhMaps.Core.Imaging;
using BhMaps.Core.Operations;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

public class PictureImporterTests
{
    private const int W = BackgroundFitter.OutputWidth;
    private const int H = BackgroundFitter.OutputHeight;
    private static string Lib(TempDir tmp) => Path.Combine(tmp.Path, "lib");

    private static string PackFile(TempDir tmp, string packName, string fileName) =>
        Path.Combine(Lib(tmp), "packs", packName, "Backgrounds", fileName);

    [Fact]
    public void ToFitOptions_MapsTheFourLabelsOntoTheFitterModes()
    {
        Assert.Equal(new FitOptions(FitMode.Stretch), PictureImporter.ToFitOptions(PictureFit.Stretch));
        Assert.Equal(new FitOptions(FitMode.Center), PictureImporter.ToFitOptions(PictureFit.Center));
        Assert.Equal(new FitOptions(FitMode.Cover), PictureImporter.ToFitOptions(PictureFit.Fill));
        Assert.Equal(new FitOptions(FitMode.Contain), PictureImporter.ToFitOptions(PictureFit.Fit));
    }

    [Fact]
    public void Contain_GrowsASmallPictureToTheCanvas()
    {
        var upscaled = BackgroundFitter.DestinationRect(100, 100, new FitOptions(FitMode.Contain), W, H);
        Assert.Equal(H, upscaled.Width, 0.01);
        Assert.Equal(H, upscaled.Height, 0.01);
        Assert.Equal((W - H) / 2.0, upscaled.X, 0.01);
        Assert.Equal(0, upscaled.Y, 0.01);
    }

    [Fact]
    public void Import_WritesEachPictureAsA2048x1151JpegInThePacksBackgroundsFolder()
    {
        using var tmp = new TempDir();
        var one = SyntheticImage.SaveQuadrants(tmp.Sub("src", "one.png"), 800, 200);
        var two = SyntheticImage.SaveQuadrants(tmp.Sub("src", "two.png"), 200, 800);

        var result = PictureImporter.Import([one, two], Lib(tmp), "shots", PictureFit.Fill);

        Assert.Equal(2, result.Copied);
        Assert.Empty(result.Failures);
        foreach (var name in new[] { "one.jpg", "two.jpg" })
        {
            var written = PackFile(tmp, "shots", name);
            Assert.True(File.Exists(written), written);
            var decoded = SyntheticImage.DecodeJpeg(File.ReadAllBytes(written));
            Assert.Equal(W, decoded.PixelWidth);
            Assert.Equal(H, decoded.PixelHeight);
        }
    }

    [Fact]
    public void Import_KeepsTheSourceFileNameAndSwapsTheExtensionForJpg()
    {
        using var tmp = new TempDir();
        var src = SyntheticImage.SaveQuadrants(tmp.Sub("src", "photo.png"), 100, 60);

        Assert.Equal("photo.jpg", PictureImporter.TargetFileName(src));
        Assert.Equal("holiday.jpg", PictureImporter.TargetFileName(Path.Combine("d", "holiday.jpg")));
        Assert.Equal("my.photo.v2.jpg", PictureImporter.TargetFileName(Path.Combine("d", "my.photo.v2.png")));

        var result = PictureImporter.Import([src], Lib(tmp), "shots", PictureFit.Fit);

        Assert.Equal(1, result.Copied);
        Assert.True(File.Exists(PackFile(tmp, "shots", "photo.jpg")));
        Assert.False(File.Exists(PackFile(tmp, "shots", "photo.png")));
    }

    [Fact]
    public void Import_OverwritesAnExistingFileOfTheSameName()
    {
        using var tmp = new TempDir();
        var src = SyntheticImage.SaveQuadrants(tmp.Sub("src", "one.png"), 100, 60);
        var target = PackFile(tmp, "shots", "one.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "old");

        var result = PictureImporter.Import([src], Lib(tmp), "shots", PictureFit.Stretch);

        Assert.Equal(1, result.Copied);
        Assert.Empty(result.Failures);
        var decoded = SyntheticImage.DecodeJpeg(File.ReadAllBytes(target));
        Assert.Equal(W, decoded.PixelWidth);
        Assert.Equal(H, decoded.PixelHeight);
    }

    [Fact]
    public void Import_NeverMovesOrDeletesASourceFile()
    {
        using var tmp = new TempDir();
        var src = SyntheticImage.SaveQuadrants(tmp.Sub("src", "one.png"), 100, 60);
        var before = File.ReadAllBytes(src);

        var result = PictureImporter.Import([src], Lib(tmp), "shots", PictureFit.Fill);

        Assert.Equal(1, result.Copied);
        Assert.True(File.Exists(src));
        Assert.Equal(before, File.ReadAllBytes(src));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(src)!));
    }

    [Fact]
    public void Import_RejectsAnInvalidPackName()
    {
        using var tmp = new TempDir();
        var src = SyntheticImage.SaveQuadrants(tmp.Sub("src", "one.png"), 100, 60);

        Assert.Throws<ArgumentException>(() => PictureImporter.Import([src], Lib(tmp), "a\\b", PictureFit.Fit));

        Assert.False(Directory.Exists(Path.Combine(Lib(tmp), "packs")));
    }

    [Fact]
    public void Import_RecordsAFailureAndContinuesWhenOneSourceIsNotAnImage()
    {
        using var tmp = new TempDir();
        var one = SyntheticImage.SaveQuadrants(tmp.Sub("src", "one.png"), 100, 60);
        var notes = tmp.Sub("src", "notes.txt");
        File.WriteAllText(notes, "not an image");
        var two = SyntheticImage.SaveQuadrants(tmp.Sub("src", "two.png"), 60, 100);

        var result = PictureImporter.Import([one, notes, two], Lib(tmp), "shots", PictureFit.Fit);

        Assert.Equal(2, result.Copied);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(PackFile(tmp, "shots", "notes.jpg"), failure.Path);
        Assert.NotEmpty(failure.Error);
        Assert.True(File.Exists(PackFile(tmp, "shots", "one.jpg")));
        Assert.True(File.Exists(PackFile(tmp, "shots", "two.jpg")));
        Assert.False(File.Exists(PackFile(tmp, "shots", "notes.jpg")));
    }

    [Fact]
    public void Import_ReportsProgressPerPicture()
    {
        using var tmp = new TempDir();
        var one = SyntheticImage.SaveQuadrants(tmp.Sub("src", "one.png"), 100, 60);
        var two = SyntheticImage.SaveQuadrants(tmp.Sub("src", "two.png"), 60, 100);
        var progress = new List<string>();

        var result = PictureImporter.Import([one, two], Lib(tmp), "shots", PictureFit.Fill, new SyncProgress(progress));

        Assert.Equal(2, result.Copied);
        Assert.Equal(new[] { Path.Combine("Backgrounds", "one.jpg"), Path.Combine("Backgrounds", "two.jpg") }, progress);
    }

    [Fact]
    public void Import_SuffixesSameCallCollisionsSoBothPicturesSurvive()
    {
        using var tmp = new TempDir();
        var one = SyntheticImage.SaveQuadrants(tmp.Sub("a", "photo.png"), 100, 60);
        var two = SyntheticImage.SaveQuadrants(tmp.Sub("b", "photo.JPG"), 60, 100);

        var result = PictureImporter.Import([one, two], Lib(tmp), "shots", PictureFit.Fit);

        Assert.Equal(2, result.Copied);
        Assert.Empty(result.Failures);
        Assert.True(File.Exists(PackFile(tmp, "shots", "photo.jpg")));
        Assert.True(File.Exists(PackFile(tmp, "shots", "photo (2).jpg")));
    }

    [Fact]
    public void Import_ReportsTheNamesItWroteWithTheSuffixEachOneTook()
    {
        using var tmp = new TempDir();
        var one = SyntheticImage.SaveQuadrants(tmp.Sub("a", "photo.png"), 100, 60);
        var notes = tmp.Sub("a", "notes.txt");
        File.WriteAllText(notes, "not an image");
        var two = SyntheticImage.SaveQuadrants(tmp.Sub("b", "photo.jpg"), 60, 100);

        var result = PictureImporter.Import([one, notes, two], Lib(tmp), "shots", PictureFit.Fill);

        // Source order, the collision suffix the second one actually took, and no entry for the source that failed.
        Assert.Equal(new[] { "photo.jpg", "photo (2).jpg" }, result.Written);
        Assert.Single(result.Failures);
    }

    /// <summary>Pictures are fitted a few at a time, so with more than one group each file must still hold its own
    /// picture, in order, with a broken one in the middle.</summary>
    [Fact]
    public void Import_ManyPictures_EachFileHoldsItsOwnPicture()
    {
        using var tmp = new TempDir();
        var sources = new List<string>();
        var expected = new List<string>();
        for (var i = 0; i < 11; i++)
        {
            if (i == 5)
            {
                sources.Add(tmp.Sub("src", "broken.png"));
                File.WriteAllText(sources[^1], "not an image");
                continue;
            }

            // Sizes far apart, so a small picture is ready long before the big one ahead of it.
            var size = i % 2 == 0 ? 1600 : 40;
            sources.Add(SyntheticImage.SaveQuadrants(tmp.Sub("src" + i, "photo.png"), size + (i * 20), size));
            expected.Add(expected.Count == 0 ? "photo.jpg" : $"photo ({expected.Count + 1}).jpg");
        }

        var result = PictureImporter.Import(sources, Lib(tmp), "shots", PictureFit.Fit);

        Assert.Equal(expected, result.Written);
        Assert.Equal("broken.jpg", Path.GetFileName(Assert.Single(result.Failures).Path));
        sources.RemoveAt(5);
        for (var i = 0; i < sources.Count; i++)
        {
            Assert.Equal(
                BackgroundFitter.Fit(sources[i], PictureImporter.ToFitOptions(PictureFit.Fit)),
                File.ReadAllBytes(PackFile(tmp, "shots", expected[i])));
        }
    }

    /// <summary>The second source is the pack's own photo.jpg, which the first one replaces.</summary>
    [Fact]
    public void Import_ASourceThatAnEarlierOneReplaces_KeepsItsPicture()
    {
        using var tmp = new TempDir();
        var fresh = SyntheticImage.SaveQuadrants(tmp.Sub("src", "photo.png"), 100, 60);
        var inPack = SyntheticImage.SaveQuadrants(PackFile(tmp, "shots", "photo.jpg"), 60, 100);
        var own = BackgroundFitter.Fit(inPack, PictureImporter.ToFitOptions(PictureFit.Fit));

        var result = PictureImporter.Import([fresh, inPack], Lib(tmp), "shots", PictureFit.Fit);

        Assert.Empty(result.Failures);
        Assert.Equal(own, File.ReadAllBytes(PackFile(tmp, "shots", "photo (2).jpg")));
    }
}
