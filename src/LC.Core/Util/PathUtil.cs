namespace LC.Core.Util;

/// <summary>Path helpers with strict containment checks (zip-slip and traversal defence).</summary>
public static class PathUtil
{
    /// <summary>Converts any path to a manifest-relative forward-slash path.</summary>
    public static string ToRelative(string root, string fullPath)
    {
        var rel = Path.GetRelativePath(root, fullPath);
        return Glob.Normalize(rel);
    }

    /// <summary>
    /// Resolves a manifest-relative path beneath <paramref name="root"/> and guarantees
    /// the result stays inside the root. Throws <see cref="PathTraversalException"/> otherwise.
    /// </summary>
    public static string ResolveInside(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new PathTraversalException("Empty relative path.");

        if (Path.IsPathRooted(relativePath))
            throw new PathTraversalException($"Relative path is rooted: {relativePath}");
        if (relativePath.StartsWith('/') || relativePath.StartsWith('\\'))
            throw new PathTraversalException($"Relative path is rooted: {relativePath}");

        var normalized = Glob.Normalize(relativePath);
        if (normalized.Split('/').Any(s => s == ".." || s == "."))
            throw new PathTraversalException($"Relative path contains traversal: {relativePath}");

        if (Path.IsPathRooted(normalized))
            throw new PathTraversalException($"Relative path is rooted: {relativePath}");

        var rootFull = Path.GetFullPath(root);
        var combined = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(combined, rootFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new PathTraversalException($"Path escapes root: {relativePath}");
        }

        return combined;
    }

    public static bool IsInside(string root, string fullPath)
    {
        var rootFull = Path.GetFullPath(root);
        var combined = Path.GetFullPath(fullPath);
        var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        return combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Makes paths comparable/ordered consistently across Windows/Linux.</summary>
    public static string SortKey(string relativePath) => Glob.Normalize(relativePath).ToLowerInvariant();

    public static string ExpandEnvironment(string value) =>
        Environment.ExpandEnvironmentVariables(value.Replace("%LAUNCHER_DIR%", AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)
                                                       .Replace("${LAUNCHER_DIR}", AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ensures the given directory exists and is writable.</summary>
    public static void EnsureDirectory(string path) => Directory.CreateDirectory(path);

    /// <summary>Windows-safe directory creation that also handles long paths.</summary>
    public static void EnsureParentDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    /// <summary>Deletes a directory tree, tolerating read-only files and long paths.</summary>
    public static void DeleteDirectorySafe(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
        }
        catch { }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(150);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                Thread.Sleep(150);
            }
        }
    }

    public static long GetDirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(f).Length; } catch { }
        }
        return total;
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}

public sealed class PathTraversalException(string message) : Exception(message);
