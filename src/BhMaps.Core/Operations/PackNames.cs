using BhMaps.Core.Scanning;

namespace BhMaps.Core.Operations;

public static class PackNames
{
    /// <summary>3.9.3: the name of every pack the app makes on its own.</summary>
    public const string DefaultStem = "Custom Pack";

    /// <summary>Every pack name a new pack must not reuse: the known ones, plus folders on disk no scan has picked up
    /// yet.</summary>
    public static IReadOnlyList<string> InUse(string libraryPath, IEnumerable<string> known)
    {
        var names = known.ToList();
        var root = PackScanner.PacksRoot(libraryPath);
        try
        {
            if (Directory.Exists(root))
            {
                names.AddRange(Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable packs folder leaves the known names, which is what an editor saves against anyway.
        }

        return names;
    }

    /// <summary>"Custom Pack" when no name in <paramref name="existing"/> is that (case-insensitive, as folder names
    /// are on Windows), else "Custom Pack 2", "Custom Pack 3", ... the first number not taken.</summary>
    public static string NextFree(IEnumerable<string> existing, string stem = DefaultStem)
    {
        var taken = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(stem))
        {
            return stem;
        }

        for (var n = 2; ; n++)
        {
            var name = $"{stem} {n}";
            if (!taken.Contains(name))
            {
                return name;
            }
        }
    }
}
