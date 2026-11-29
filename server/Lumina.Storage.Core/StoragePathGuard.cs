namespace Lumina.Storage.Core;

public static class StoragePathGuard
{
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            throw new ArgumentException("Invalid filesystem path.", nameof(path));

        var full = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, PathComparison))
            return full;

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsWithinDirectory(string candidatePath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
            return false;
        if (candidatePath.Contains('\0') || rootPath.Contains('\0'))
            return false;

        try
        {
            var candidate = NormalizePath(candidatePath);
            var root = NormalizePath(rootPath);

            if (string.Equals(candidate, root, PathComparison))
                return true;

            var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            return candidate.StartsWith(rootWithSep, PathComparison);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAllowedReadPath(
        string candidatePath,
        IEnumerable<StorageShareRootDto> roots,
        string? managedOutputDir)
    {
        if (!string.IsNullOrWhiteSpace(managedOutputDir) && IsWithinDirectory(candidatePath, managedOutputDir))
            return true;

        foreach (var root in roots)
        {
            if (!string.IsNullOrWhiteSpace(root.Path) && IsWithinDirectory(candidatePath, root.Path))
                return true;
        }

        return false;
    }

    public static bool IsAllowedWritePath(
        string candidatePath,
        IEnumerable<StorageShareRootDto> roots,
        string? managedOutputDir)
    {
        if (!string.IsNullOrWhiteSpace(managedOutputDir) && IsWithinDirectory(candidatePath, managedOutputDir))
            return true;

        foreach (var root in roots)
        {
            if (!root.ReadOnly && !string.IsNullOrWhiteSpace(root.Path) && IsWithinDirectory(candidatePath, root.Path))
                return true;
        }

        return false;
    }

    public static string CombineSafeChildPath(string rootDir, string relativeChild)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || rootDir.Contains('\0'))
            throw new UnauthorizedAccessException("Invalid root directory.");
        if (string.IsNullOrWhiteSpace(relativeChild) || relativeChild.Contains('\0'))
            throw new UnauthorizedAccessException("Invalid relative child path.");

        if (Path.IsPathRooted(relativeChild))
            throw new UnauthorizedAccessException("Absolute child paths are not permitted.");

        var normalizedRoot = NormalizePath(rootDir);
        var combined = Path.GetFullPath(Path.Combine(normalizedRoot, relativeChild));
        if (!IsWithinDirectory(combined, normalizedRoot))
            throw new UnauthorizedAccessException($"Path traversal detected: '{relativeChild}'.");

        return combined;
    }

    public static string EnsureUniqueFilePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{name}_{Guid.NewGuid():N}{ext}");
    }
}
