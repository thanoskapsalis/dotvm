namespace DotVm.Platform;

internal static class FileSystemUtil
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Resolves every symlink in <paramref name="path"/> (like realpath(3)). Missing parts are kept as-is.</summary>
    public static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var segments = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        var hops = 0;
        for (var i = 0; i < segments.Length; i++)
        {
            var next = Path.Combine(current, segments[i]);
            FileSystemInfo info = new FileInfo(next);
            if (info.LinkTarget is not null && hops++ < 40)
            {
                var target = info.LinkTarget;
                var resolved = Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(current, target));
                // Re-resolve the target (it may contain links itself), then continue with the remaining segments.
                var rest = string.Join(Path.DirectorySeparatorChar, segments[(i + 1)..]);
                return RealPath(rest.Length == 0 ? resolved : Path.Combine(resolved, rest));
            }

            current = next;
        }

        return current;
    }

    public static bool PathEquals(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), PathComparison);

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="directory"/>.</summary>
    public static bool IsUnder(string path, string directory)
    {
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(dir, PathComparison);
    }

    /// <summary>True for files, directories and (possibly dangling) symlinks.</summary>
    public static bool EntryExists(string path)
    {
        var info = new FileInfo(path);
        return info.Exists || Directory.Exists(path) || info.LinkTarget is not null;
    }

    /// <summary>Deletes a file, symlink or directory tree. Symlinks are removed, never followed.</summary>
    public static void DeleteEntry(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null || file.Exists)
        {
            file.Delete();
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Removes empty directories from <paramref name="start"/> upwards, stopping at <paramref name="stopAt"/>.</summary>
    public static void PruneEmptyParents(string start, string stopAt)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null && IsUnder(dir.FullName, stopAt))
        {
            if (!dir.Exists || dir.EnumerateFileSystemInfos().Any())
            {
                if (dir.Exists) break;
            }
            else
            {
                dir.Delete();
            }

            dir = dir.Parent;
        }
    }
}
