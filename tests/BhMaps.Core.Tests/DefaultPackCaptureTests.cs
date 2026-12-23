using BhMaps.Core.Model;
using BhMaps.Core.Operations;
using BhMaps.Core.Scanning;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>The Default pack is what every reset puts back, so a capture that goes wrong must leave the old one.</summary>
public class DefaultPackCaptureTests
{
    private static string PackPath(string libraryPath, params string[] parts) =>
        Path.Combine([PackScanner.PacksRoot(libraryPath), DefaultPack.Name, .. parts]);

    private static string[] PackFolders(string libraryPath) =>
        [.. Directory.GetDirectories(PackScanner.PacksRoot(libraryPath)).Select(d => Path.GetFileName(d)!)];

    [Fact]
    public void Capture_KeepsTheWholeOldPackWhenOneOfItsFilesIsInUse()
    {
        using var tmp = new TempDir();
        var game = Path.Combine(tmp.Path, "game");
        FakeGameTree.Standard(game);
        var lib = Path.Combine(tmp.Path, "lib");
        new FakeGameTree(PackPath(lib)).File("Grove", "a.png", "old-a").File("Zombie", "z.png", "old-z");

        ApplyResult result;
        using (File.Open(PackPath(lib, "Zombie", "z.png"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = DefaultPack.Capture(game, lib);
        }

        Assert.Equal(1, result.Failed);
        Assert.Equal("old-a", File.ReadAllText(PackPath(lib, "Grove", "a.png")));
        Assert.Equal("old-z", File.ReadAllText(PackPath(lib, "Zombie", "z.png")));
        Assert.Equal([DefaultPack.Name], PackFolders(lib));
    }

    [Fact]
    public void Capture_KeepsTheOldPackWhenAGameFileCouldNotBeCopied()
    {
        using var tmp = new TempDir();
        var game = Path.Combine(tmp.Path, "game");
        FakeGameTree.Standard(game);
        var lib = Path.Combine(tmp.Path, "lib");
        new FakeGameTree(PackPath(lib)).File("BloodMoon", "BloodMoon_PlatformA01.png", "old");

        ApplyResult result;
        using (File.Open(Path.Combine(game, "BloodMoon", "BloodMoon_PlatformA01.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = DefaultPack.Capture(game, lib);
        }

        Assert.True(result.Failed > 0);
        Assert.Equal("old", File.ReadAllText(PackPath(lib, "BloodMoon", "BloodMoon_PlatformA01.png")));
        Assert.Equal([DefaultPack.Name], PackFolders(lib));
    }

    [Fact]
    public void Capture_KeepsWhatItGotWhenThereWasNoOldPack()
    {
        using var tmp = new TempDir();
        var game = Path.Combine(tmp.Path, "game");
        FakeGameTree.Standard(game);
        var lib = Path.Combine(tmp.Path, "lib");

        ApplyResult result;
        using (File.Open(Path.Combine(game, "BloodMoon", "BloodMoon_PlatformA01.png"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = DefaultPack.Capture(game, lib);
        }

        Assert.Equal(12, result.Copied);
        Assert.Equal(1, result.Failed);
        Assert.Equal([DefaultPack.Name], PackFolders(lib));
    }

    [Fact]
    public void Capture_TakesTheGamesOwnFileAndNotABackupKeptInAFolderBelowIt()
    {
        using var tmp = new TempDir();
        var game = Path.Combine(tmp.Path, "game");
        new FakeGameTree(game)
            .File("Backgrounds", "BG_Space.jpg", "live")
            .File("Grove", "a.png", "live-a");

        // Somebody's own backup inside the game folder. "Backup" sorts before "BG_Space", so it used to win.
        new FakeGameTree(Path.Combine(game, "Backgrounds")).File("Backup", "BG_Space.jpg", "backup");
        var lib = Path.Combine(tmp.Path, "lib");

        DefaultPack.Capture(game, lib);

        Assert.Equal("live", File.ReadAllText(PackPath(lib, "Backgrounds", "BG_Space.jpg")));
    }

    [Fact]
    public void Capture_WithNothingToCopyMakesNoPack()
    {
        using var tmp = new TempDir();
        var lib = Path.Combine(tmp.Path, "lib");

        var result = DefaultPack.Capture(tmp.Sub("game"), lib);

        Assert.True(DefaultPack.NothingCaptured(result));
        Assert.False(DefaultPack.Exists(lib));
    }

    [Fact]
    public void ALeftoverBesideTheRealPackIsClearedSoADeletedDefaultStaysDeleted()
    {
        using var tmp = new TempDir();
        var lib = Path.Combine(tmp.Path, "lib");
        new FakeGameTree(PackPath(lib)).File("Grove", "a.png", "new");
        new FakeGameTree(Path.Combine(PackScanner.PacksRoot(lib), DefaultPack.Name + ".replaced")).File("Grove", "a.png", "old");

        DefaultPack.Recover(lib);
        Assert.Null(PackDeleter.Delete(lib, DefaultPack.Name));
        DefaultPack.Recover(lib);

        Assert.False(DefaultPack.Exists(lib));
    }

    [Fact]
    public void APackLeftUnderItsTemporaryNameCountsAndIsPutBack()
    {
        using var tmp = new TempDir();
        var lib = Path.Combine(tmp.Path, "lib");
        new FakeGameTree(Path.Combine(PackScanner.PacksRoot(lib), DefaultPack.Name + ".replaced")).File("Grove", "a.png", "vanilla");

        Assert.True(DefaultPack.Exists(lib));
        DefaultPack.Recover(lib);

        Assert.Equal("vanilla", File.ReadAllText(PackPath(lib, "Grove", "a.png")));
        Assert.Equal([DefaultPack.Name], PackFolders(lib));
    }
}
