using Siren.Core.Audio;
using Xunit;

namespace Siren.Tests;

public sealed class AudioDiskCacheTests : IDisposable
{
    private readonly string tempDir;

    public AudioDiskCacheTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"siren-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StoresRetrievesAndClearsBySha256Key()
    {
        var cache = new AudioDiskCache(tempDir);
        var payload = new AudioPayload(WavParser.WrapPcmAsWav(new byte[32], 16000, 1, 16), AudioContainerFormat.Wav);

        cache.Store("OpenAi", "k1", "Tank Buster", payload, maxMegabytes: 10);
        var loaded = await cache.TryGetAsync("OpenAi", "k1", "Tank Buster");

        Assert.NotNull(loaded);
        Assert.Equal(AudioContainerFormat.Wav, loaded.Format);
        Assert.Equal(payload.Data, loaded.Data);
        Assert.True(cache.GetTotalSizeBytes() > 0);

        cache.Clear();
        Assert.Equal(0, cache.GetTotalSizeBytes());
        Assert.Null(await cache.TryGetAsync("OpenAi", "k1", "Tank Buster"));
    }

    [Fact]
    public void EnforcesLruEvictionWhenExceedingSizeLimit()
    {
        var cache = new AudioDiskCache(tempDir);
        var halfPlus = new byte[600 * 1024]; // 600 KB each; 2 files > 1 MB cap

        cache.Store("OpenAi", "k1", "First", new AudioPayload(halfPlus, AudioContainerFormat.Wav), maxMegabytes: 1);
        var firstFile = Path.Combine(tempDir, AudioDiskCache.ComputeCacheFileName("OpenAi", "k1", "First", AudioContainerFormat.Wav));
        File.SetLastAccessTimeUtc(firstFile, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(firstFile, DateTime.UtcNow.AddHours(-2));

        cache.Store("OpenAi", "k1", "Second", new AudioPayload(halfPlus, AudioContainerFormat.Wav), maxMegabytes: 1);
        var secondFile = Path.Combine(tempDir, AudioDiskCache.ComputeCacheFileName("OpenAi", "k1", "Second", AudioContainerFormat.Wav));

        Assert.False(File.Exists(firstFile));
        Assert.True(File.Exists(secondFile));
    }

    [Fact]
    public async Task Adversarial_PathTraversalInputsStayContainedAndSymlinksAreRefused()
    {
        var cache = new AudioDiskCache(tempDir);
        var fileName = AudioDiskCache.ComputeCacheFileName("../../etc/passwd", "a/b\\c\0d", "../evil", AudioContainerFormat.Wav);

        Assert.DoesNotContain("/", fileName, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", fileName, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", fileName, StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{64}\\.wav$", fileName);

        var target = Path.Combine(tempDir, fileName);
        var outside = Path.Combine(Path.GetTempPath(), $"siren-outside-{Guid.NewGuid():N}.wav");
        try
        {
            await File.WriteAllBytesAsync(outside, [1, 2, 3, 4]);
            File.CreateSymbolicLink(target, outside);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                cache.TryGetAsync("../../etc/passwd", "a/b\\c\0d", "../evil"));
            Assert.Throws<UnauthorizedAccessException>(() =>
                cache.Store("../../etc/passwd", "a/b\\c\0d", "../evil", new AudioPayload([5, 6, 7], AudioContainerFormat.Wav), 10));
        }
        finally
        {
            if (File.Exists(outside))
            {
                File.Delete(outside);
            }
        }
    }
}
