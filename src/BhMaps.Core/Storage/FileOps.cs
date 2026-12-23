namespace BhMaps.Core.Storage;

/// <summary>Copies, writes and deletes that a read-only or hidden target does not stop. A picture out of a zip can
/// carry the read-only attribute, Windows copies it along with the file, and from then on every write over that
/// file and every delete of it is refused.</summary>
public static class FileOps
{
    private const FileAttributes Blocking = FileAttributes.ReadOnly | FileAttributes.Hidden;

    /// <summary>File.Copy with overwrite. The copy is left writable whatever the source was.</summary>
    public static void Copy(string source, string target)
    {
        MakeWritable(target);
        File.Copy(source, target, overwrite: true);
        MakeWritable(target);
    }

    public static void WriteAllBytes(string target, byte[] bytes)
    {
        MakeWritable(target);
        File.WriteAllBytes(target, bytes);
    }

    public static void Delete(string path)
    {
        MakeWritable(path);
        File.Delete(path);
    }

    /// <summary>Directory.Delete with everything below it, read-only files included. A link inside the folder is
    /// removed as a link: nothing behind it is touched.</summary>
    public static void DeleteFolder(string directory)
    {
        // The enumeration below only skips links it meets on the way, not one it is started on.
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(directory, recursive: true);
            return;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", options))
        {
            MakeWritable(path);
        }

        MakeWritable(directory);
        Directory.Delete(directory, recursive: true);
    }

    public static void MakeWritable(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }

        // A link is left as it is: its attributes are not what stops the write.
        if ((attributes & Blocking) != 0 && (attributes & FileAttributes.ReparsePoint) == 0)
        {
            File.SetAttributes(path, attributes & ~Blocking);
        }
    }
}
