using BhMaps.Core.Operations;
using BhMaps.Core.Scanning;
using BhMaps.Core.Tests.Helpers;

namespace BhMaps.Core.Tests;

/// <summary>Files unpacked from a zip or copied off a disc can carry the read-only attribute, and a copy carries it
/// along. None of the app's own writes may trip over it.</summary>
public sealed class ReadOnlyFileTests : IDisposable
{
    private readonly TempDir _tmp = new();

    private string Game => Path.Combine(_tmp.Path, "game");

    private string Library => Path.Combine(_tmp.Path, "lib");

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_tmp.Path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _tmp.Dispose();
    }

    private static void ReadOnly(string path) => File.SetAttributes(path, FileAttributes.ReadOnly);

    private BhMaps.Core.Model.Pack Pack(string name) => PackScanner.ScanAll(Library).Single(p => p.Name == name);

    [Fact]
    public void ApplyPack_OfAReadOnlyFile_CanBeAppliedOverAgain()
    {
        new FakeGameTree(Game).File("Grove", "a.png", "game");
        new FakeGameTree(Path.Combine(Library, "packs", "zip")).File("Grove", "a.png", "zip");
        new FakeGameTree(Path.Combine(Library, "packs", "other")).File("Grove", "a.png", "other");
        ReadOnly(Path.Combine(Library, "packs", "zip", "Grove", "a.png"));

        Assert.Equal(0, PackApplier.ApplyPack(Pack("zip"), Game).Failed);
        var second = PackApplier.ApplyPack(Pack("other"), Game);

        Assert.Equal(0, second.Failed);
        Assert.Equal("other", File.ReadAllText(Path.Combine(Game, "Grove", "a.png")));
    }

    [Fact]
    public void BackgroundApplier_WritesOverAReadOnlyGameFile()
    {
        new FakeGameTree(Game).File("Backgrounds", "BG_Grove.jpg", "game");
        ReadOnly(Path.Combine(Game, "Backgrounds", "BG_Grove.jpg"));
        var picture = SyntheticImage.SaveQuadrants(_tmp.Sub("pictures", "p.png"), 64, 36);

        Assert.Equal(0, BackgroundApplier.Apply(picture, Game, ["BG_Grove.jpg"]).Failed);
    }

    [Fact]
    public void GameResetter_DeletesAReadOnlyGameFile()
    {
        new FakeGameTree(Game).File("Grove", "a.png", "game");
        ReadOnly(Path.Combine(Game, "Grove", "a.png"));

        Assert.Equal(0, GameResetter.ResetFolder(Game, "Grove").Failed);
        Assert.False(File.Exists(Path.Combine(Game, "Grove", "a.png")));
    }

    [Fact]
    public void Undo_PutsAReadOnlyGameFileBackAndClearsItsSession()
    {
        new FakeGameTree(Game).File("Grove", "a.png", "before");
        var file = Path.Combine(Game, "Grove", "a.png");
        ReadOnly(file);
        var store = new UndoStore(Path.Combine(_tmp.Path, "appdata"));
        var session = store.Begin();
        session.Capture(Game, [Path.Combine("Grove", "a.png"), Path.Combine("Grove", "b.png")]);
        File.SetAttributes(file, FileAttributes.Normal);
        File.WriteAllText(file, "after");
        File.WriteAllText(Path.Combine(Game, "Grove", "b.png"), "new");
        ReadOnly(file);
        ReadOnly(Path.Combine(Game, "Grove", "b.png"));

        var result = store.Restore(session, Game);

        Assert.Equal(0, result.Failed);
        Assert.Equal("before", File.ReadAllText(file));
        Assert.False(File.Exists(Path.Combine(Game, "Grove", "b.png")));
        Assert.Null(store.Latest);
    }

    [Fact]
    public void PackDeleter_DeletesAPackHoldingAReadOnlyFile()
    {
        new FakeGameTree(Path.Combine(Library, "packs", "zip")).File("Grove", "a.png", "a").File("Zombie", "z.png", "z");
        ReadOnly(Path.Combine(Library, "packs", "zip", "Zombie", "z.png"));

        Assert.Null(PackDeleter.Delete(Library, "zip"));
        Assert.False(Directory.Exists(Path.Combine(Library, "packs", "zip")));
    }

    [Fact]
    public void Capture_ReplacesAPackHoldingAReadOnlyFile()
    {
        new FakeGameTree(Game).File("Grove", "a.png", "game");
        new FakeGameTree(Path.Combine(Library, "packs", "Default")).File("Grove", "a.png", "old");
        ReadOnly(Path.Combine(Library, "packs", "Default", "Grove", "a.png"));

        Assert.Equal(0, DefaultPack.Capture(Game, Library).Failed);
        Assert.Equal("game", File.ReadAllText(Path.Combine(Library, "packs", "Default", "Grove", "a.png")));
        Assert.Equal(["Default"], Directory.GetDirectories(Path.Combine(Library, "packs")).Select(d => Path.GetFileName(d)!));
    }
}
