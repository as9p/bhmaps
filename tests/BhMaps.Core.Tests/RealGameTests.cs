using BhMaps.Core.Imaging;
using BhMaps.Core.LevelData;
using BhMaps.Core.Maps;

namespace BhMaps.Core.Tests;

/// <summary>
/// Opt-in checks against the real install. Set BHMAPS_REAL_GAME to the Brawlhalla folder to run them.
/// They only read the four data files and the mapArt images; they never write anything.
/// </summary>
public class RealGameTests
{
    internal static string? Root()
    {
        var root = Environment.GetEnvironmentVariable("BHMAPS_REAL_GAME");
        return string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) ? null : root;
    }

    [RealGameFact]
    public void KeyIsFoundAndAboutOneHundredAndTwentyLevelsParse()
    {
        var root = Root()!;
        var result = LevelDataReader.Read(root, knownKey: null);

        Assert.True(result.Available, result.Error);
        Assert.NotEqual(0u, result.Key);
        Assert.InRange(result.Model!.Levels.Count, 90, 200);
    }

    [RealGameFact]
    public void TheSwfNamesTheGameVersion()
    {
        var root = Root()!;
        var version = GameVersion.Read(Path.Combine(root, "BrawlhallaAir.swf"));

        Assert.NotNull(version);
        Assert.Matches(@"^\d+\.\d+$", version);
    }

    [RealGameFact]
    public void GroveReadsAsTwilightGrove()
    {
        var root = Root()!;
        var catalog = MapCatalog.Build(LevelDataReader.Read(root, null).Model!);
        var grove = catalog.ByFolder("Grove");

        Assert.NotNull(grove);
        Assert.Equal("Twilight Grove", grove!.DisplayName);
    }

    /// <summary>Enigma hangs every one of its unthemed platform images off the Platform element itself except
    /// Platform_Steam2B.png: five draws over four files, measured against the shipped LevelDesc_Enigma.xml.</summary>
    [RealGameFact]
    public void EnigmaCollectsEveryUnthemedPlatformInput()
    {
        var root = Root()!;
        var catalog = MapCatalog.Build(LevelDataReader.Read(root, null).Model!);
        var enigma = catalog.ByFolder("Enigma");
        Assert.NotNull(enigma);

        var inputs = MapCompositor.CollectInputs(enigma!.BaseLevel, new AssetSources(Path.Combine(root, "mapArt")));
        var platforms = inputs
            .Where(p => !p.Contains(@"\Backgrounds\", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.InRange(platforms.Count, 5, 100);
        Assert.InRange(platforms.Distinct(StringComparer.OrdinalIgnoreCase).Count(), 4, 100);
    }

    /// <summary>SmallDragon (Shadowscar Landing) turns six of its drawn pieces on the Asset element itself, the wings
    /// by about 165 degrees, which the compositor has to draw turned.</summary>
    [RealGameFact]
    public void SmallDragonReadsTheRotationOnItsAssets()
    {
        var root = Root()!;
        var level = LevelDataReader.Read(root, null).Model!.Levels.Single(l => l.LevelName == "SmallDragon");
        var turned = MapCompositor.Walk(level).Where(p => p.Asset.Rotation != 0).ToList();

        Assert.Equal(6, turned.Count);
        Assert.Contains(turned, p => p.Asset.AssetName == "Drag_wing_FarBack.png" && p.Asset.Rotation == 167.5);
    }

    [RealGameTheory]
    [InlineData("Grove")]
    [InlineData("Blackguard")]
    [InlineData("Enigma")]
    public void RealCompositesHaveANonEmptyPlatformLayer(string folder)
    {
        var root = Root()!;
        var mapArt = Path.Combine(root, "mapArt");
        var catalog = MapCatalog.Build(LevelDataReader.Read(root, null).Model!);
        var map = catalog.ByFolder(folder);
        Assert.NotNull(map);

        var sources = new AssetSources(mapArt);
        var withPlatforms = MapCompositor.Render(map!.BaseLevel, 640, 360, sources);
        var backgroundOnly = MapCompositor.Render(
            map.BaseLevel with { Platforms = Array.Empty<PlatformNode>() }, 640, 360, sources);

        Assert.NotEqual(
            Helpers.SyntheticImage.MeanLuminance(backgroundOnly),
            Helpers.SyntheticImage.MeanLuminance(withPlatforms),
            precision: 2);
    }

    /// <summary>3.0: the maps only a game mode uses, which the Minigames chip holds and All leaves out. Ten
    /// folders on the real data; every other folder in the mode set is a map a player can also pick.</summary>
    [RealGameFact]
    public void TheMinigameMapsAreTheTenModeOnlyFolders()
    {
        var root = Root()!;
        var catalog = MapCatalog.Build(LevelDataReader.Read(root, null).Model!);
        var minigames = catalog.Maps.Where(MapCatalog.IsMinigame).Select(m => m.FolderName).Order().ToList();

        Assert.Equal(
            [
                "Bombsketball", "Brawlball", "Buddy", "Horde", "HordeTwo",
                "Ring", "Soccer", "StreetFighter2", "VolleyBattle", "Zombie",
            ],
            minigames);

        var alsoPlayable = catalog.Maps
            .Where(m => m.Sets.Contains(MapCatalog.MinigameSetName, StringComparer.OrdinalIgnoreCase))
            .Where(m => !minigames.Contains(m.FolderName));

        Assert.All(alsoPlayable, m => Assert.False(MapCatalog.IsMinigame(m)));
    }
}

/// <summary>Reported as skipped, not as passed, on a machine without BHMAPS_REAL_GAME.</summary>
public sealed class RealGameFactAttribute : FactAttribute
{
    internal const string Why = "Set BHMAPS_REAL_GAME to the Brawlhalla folder to run it.";

    public RealGameFactAttribute() => Skip = RealGameTests.Root() is null ? Why : null;
}

/// <summary><see cref="RealGameFactAttribute"/> for a test with data.</summary>
public sealed class RealGameTheoryAttribute : TheoryAttribute
{
    public RealGameTheoryAttribute() => Skip = RealGameTests.Root() is null ? RealGameFactAttribute.Why : null;
}
