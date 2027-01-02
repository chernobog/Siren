using System.Security.Cryptography;
using System.Text;
using Siren.Core.Security;

namespace Siren.Core.Audio;

public sealed class AudioDiskCache
{
    public const int MaxCacheFileBytes = WavParser.MaxAudioBytes;

    private readonly string cacheDirectory;
    private readonly Lock cacheLock = new();

    public AudioDiskCache(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory))
        {
            throw new ArgumentException("Cache directory must not be empty.", nameof(cacheDirectory));
        }

        this.cacheDirectory = Path.GetFullPath(cacheDirectory);
    }

    public string CacheDirectory => cacheDirectory;

    public const int MaxVariants = 6;

    public static string ComputeCacheFileName(
        string providerId,
        string voiceCanonicalKey,
        string text,
        AudioContainerFormat format,
        int variantIndex = 0,
        string? variantTag = null)
    {
        var ext = format == AudioContainerFormat.Mp3 ? "mp3" : "wav";
        string material;
        if (variantIndex <= 0)
        {
            // Keep exact legacy hash input for slot 0 so existing cached audio stays valid.
            material = $"{providerId}\0{voiceCanonicalKey}\0{text}";
        }
        else
        {
            var clamped = Math.Clamp(variantIndex, 1, MaxVariants - 1);
            material = string.IsNullOrEmpty(variantTag)
                ? $"{providerId}\0{voiceCanonicalKey}\0{text}\0v{clamped}"
                : $"{providerId}\0{voiceCanonicalKey}\0{text}\0v{clamped}\0{variantTag}";
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return $"{Convert.ToHexStringLower(hash)}.{ext}";
    }

    private static readonly AudioContainerFormat[] LookupOrder =
    [
        AudioContainerFormat.Wav,
        AudioContainerFormat.Mp3,
    ];

    public bool Exists(
        string providerId,
        string voiceCanonicalKey,
        string text,
        int variantIndex = 0,
        string? variantTag = null)
    {
        SafeFileHelper.EnsureDirectoryNotSymlink(cacheDirectory);
        if (!Directory.Exists(cacheDirectory))
        {
            return false;
        }

        foreach (var format in LookupOrder)
        {
            var fileName = ComputeCacheFileName(providerId, voiceCanonicalKey, text, format, variantIndex, variantTag);
            var fullPath = SafeFileHelper.ResolveContainedPath(cacheDirectory, fileName);
            if (File.Exists(fullPath))
            {
                return true;
            }
        }

        return false;
    }

    public bool DeleteVariant(
        string providerId,
        string voiceCanonicalKey,
        string text,
        int variantIndex = 0,
        string? variantTag = null)
    {
        lock (cacheLock)
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(cacheDirectory);
            if (!Directory.Exists(cacheDirectory))
            {
                return false;
            }

            var removed = false;
            foreach (var format in LookupOrder)
            {
                var fileName = ComputeCacheFileName(providerId, voiceCanonicalKey, text, format, variantIndex, variantTag);
                var fullPath = SafeFileHelper.ResolveContainedPath(cacheDirectory, fileName);
                if (File.Exists(fullPath))
                {
                    SafeFileHelper.TryDeleteFile(fullPath);
                    removed = true;
                }
            }

            return removed;
        }
    }

    public async Task<AudioPayload?> TryGetAsync(
        string providerId,
        string voiceCanonicalKey,
        string text,
        CancellationToken ct = default,
        int variantIndex = 0,
        string? variantTag = null)
    {
        SafeFileHelper.EnsureDirectoryNotSymlink(cacheDirectory);
        if (!Directory.Exists(cacheDirectory))
        {
            return null;
        }

        foreach (var format in LookupOrder)
        {
            var fileName = ComputeCacheFileName(providerId, voiceCanonicalKey, text, format, variantIndex, variantTag);
            var fullPath = SafeFileHelper.ResolveContainedPath(cacheDirectory, fileName);

            if (!File.Exists(fullPath))
            {
                continue;
            }

            SafeFileHelper.EnsureNotSymlink(fullPath);
            var bytes = await SafeFileHelper.ReadBytesBoundedAsync(fullPath, MaxCacheFileBytes, ct).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                SafeFileHelper.TryDeleteFile(fullPath);
                continue;
            }

            if (format == AudioContainerFormat.Wav)
            {
                try
                {
                    _ = WavParser.Parse(bytes);
                }
                catch (InvalidDataException)
                {
                    SafeFileHelper.TryDeleteFile(fullPath);
                    continue;
                }
            }

            try
            {
                File.SetLastAccessTimeUtc(fullPath, DateTime.UtcNow);
            }
            catch
            {
                // Ignore non-fatal timestamp update errors.
            }

            return new AudioPayload(bytes, format);
        }

        return null;
    }

    public void Store(
        string providerId,
        string voiceCanonicalKey,
        string text,
        AudioPayload payload,
        int maxMegabytes,
        int variantIndex = 0,
        string? variantTag = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Data.Length == 0 || payload.Data.Length > MaxCacheFileBytes)
        {
            return;
        }

        var normalizedFormat = payload.Format == AudioContainerFormat.Mp3
            ? AudioContainerFormat.Mp3
            : AudioContainerFormat.Wav;

        var fileName = ComputeCacheFileName(providerId, voiceCanonicalKey, text, normalizedFormat, variantIndex, variantTag);

        lock (cacheLock)
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(cacheDirectory);
            var fullPath = SafeFileHelper.ResolveContainedPath(cacheDirectory, fileName);
            SafeFileHelper.AtomicWriteBytes(fullPath, payload.Data);
            EnforceSizeLimitCore(Math.Max(1, maxMegabytes) * 1024L * 1024L);
        }
    }

    public void Clear()
    {
        lock (cacheLock)
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(cacheDirectory);
            if (!Directory.Exists(cacheDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(cacheDirectory))
            {
                var info = new FileInfo(file);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
                {
                    continue;
                }

                SafeFileHelper.TryDeleteFile(file);
            }
        }
    }

    public long GetTotalSizeBytes()
    {
        lock (cacheLock)
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(cacheDirectory);
            if (!Directory.Exists(cacheDirectory))
            {
                return 0;
            }

            long total = 0;
            foreach (var file in Directory.EnumerateFiles(cacheDirectory))
            {
                var info = new FileInfo(file);
                if (info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is null)
                {
                    total += info.Length;
                }
            }

            return total;
        }
    }

    private void EnforceSizeLimitCore(long maxBytes)
    {
        var entries = new List<FileInfo>();
        long totalBytes = 0;

        foreach (var file in Directory.EnumerateFiles(cacheDirectory))
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
            {
                continue;
            }

            var ext = info.Extension;
            if (!ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            entries.Add(info);
            totalBytes += info.Length;
        }

        if (totalBytes <= maxBytes)
        {
            return;
        }

        entries.Sort((a, b) =>
        {
            var accessCmp = a.LastAccessTimeUtc.CompareTo(b.LastAccessTimeUtc);
            return accessCmp != 0 ? accessCmp : a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc);
        });

        foreach (var entry in entries)
        {
            if (totalBytes <= maxBytes)
            {
                break;
            }

            totalBytes -= entry.Length;
            SafeFileHelper.TryDeleteFile(entry.FullName);
        }
    }
}
