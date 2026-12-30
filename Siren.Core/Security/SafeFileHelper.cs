using System.Security.Cryptography;

namespace Siren.Core.Security;

public static class SafeFileHelper
{
    public static void ValidateSinglePathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment)
            || segment is "." or ".."
            || segment.Contains('/')
            || segment.Contains('\\')
            || segment.Contains(':')
            || segment.Contains('\0'))
        {
            throw new ArgumentException("Invalid path segment.", nameof(segment));
        }

        foreach (var ch in segment)
        {
            if (char.IsControl(ch))
            {
                throw new ArgumentException("Path segment contains control characters.", nameof(segment));
            }
        }
    }

    public static string ResolveContainedPath(string baseDirectory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new ArgumentException("Base directory must not be empty.", nameof(baseDirectory));
        }

        ValidateSinglePathSegment(fileName);

        var fullBase = Path.GetFullPath(baseDirectory);
        var separator = Path.DirectorySeparatorChar;
        if (!fullBase.EndsWith(separator))
        {
            fullBase += separator;
        }

        var fullPath = Path.GetFullPath(Path.Combine(fullBase, fileName));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(fullBase, comparison))
        {
            throw new UnauthorizedAccessException("Resolved path escapes base directory.");
        }

        return fullPath;
    }

    public static void EnsureNotUncPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path must not be empty.", nameof(path));
        }

        foreach (var ch in path)
        {
            if (char.IsControl(ch))
            {
                throw new ArgumentException("Path contains control characters.", nameof(path));
            }
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("UNC/network paths are not allowed.");
        }
    }

    public static void EnsureNotSymlink(string path)
    {
        // Do not gate LinkTarget on Exists so dangling symlinks are also rejected.
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw new UnauthorizedAccessException($"Refusing to access symlink or reparse point: {path}");
        }

        var dirInfo = new DirectoryInfo(path);
        if (dirInfo.LinkTarget is not null || (dirInfo.Exists && dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw new UnauthorizedAccessException($"Refusing to access symlink directory: {path}");
        }
    }

    public static void EnsureDirectoryNotSymlink(string directoryPath)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        if (dirInfo.LinkTarget is not null || (dirInfo.Exists && dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw new UnauthorizedAccessException($"Refusing to use symlink directory: {directoryPath}");
        }
    }

    public static void CreatePrivateDirectory(string directoryPath)
    {
        EnsureDirectoryNotSymlink(directoryPath);
        if (Directory.Exists(directoryPath))
        {
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(
                directoryPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            Directory.CreateDirectory(directoryPath);
        }
    }

    public static byte[] ReadBytesBounded(string path, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        EnsureNotSymlink(path);

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > maxBytes)
        {
            throw new InvalidDataException($"File exceeds maximum allowed size of {maxBytes} bytes.");
        }

        return ReadStreamBounded(fs, maxBytes);
    }

    public static async Task<byte[]> ReadBytesBoundedAsync(string path, int maxBytes, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        EnsureNotSymlink(path);

        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (fs.Length > maxBytes)
        {
            throw new InvalidDataException($"File exceeds maximum allowed size of {maxBytes} bytes.");
        }

        return await ReadStreamBoundedAsync(fs, maxBytes, ct).ConfigureAwait(false);
    }

    public static byte[] ReadStreamBounded(Stream stream, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        using var ms = new MemoryStream();
        var buffer = new byte[Math.Min(8192, maxBytes)];
        long total = 0;

        while (true)
        {
            var remainingPlusOne = (int)Math.Min(buffer.Length, (long)maxBytes - total + 1);
            var read = stream.Read(buffer, 0, remainingPlusOne);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Stream exceeds maximum allowed size of {maxBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    public static async Task<byte[]> ReadStreamBoundedAsync(Stream stream, int maxBytes, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        using var ms = new MemoryStream();
        var buffer = new byte[Math.Min(8192, maxBytes)];
        long total = 0;

        while (true)
        {
            var remainingPlusOne = (int)Math.Min(buffer.Length, (long)maxBytes - total + 1);
            var read = await stream.ReadAsync(buffer.AsMemory(0, remainingPlusOne), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Stream exceeds maximum allowed size of {maxBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    public static void AtomicWriteBytes(string destinationPath, ReadOnlySpan<byte> data)
    {
        var directory = Path.GetDirectoryName(destinationPath)
                        ?? throw new ArgumentException("Destination path must include a directory.", nameof(destinationPath));

        CreatePrivateDirectory(directory);
        EnsureNotSymlink(destinationPath);

        var tempName = $".tmp-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12))}";
        var tempPath = Path.Combine(directory, tempName);

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using (var fs = new FileStream(tempPath, options))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup for temp/cache files.
        }
    }
}
