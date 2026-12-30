using System.Collections.Concurrent;
using Siren.Core.Audio;
using Siren.Core.Config;

namespace Siren.Core.Tts;

public sealed class TtsOrchestrator
{
    private readonly IReadOnlyDictionary<TtsProviderType, ITtsProvider> providers;
    private readonly AudioDiskCache diskCache;
    private readonly IAudioPlayer audioPlayer;
    private readonly ConcurrentDictionary<string, Task<AudioPayload>> inFlight = new(StringComparer.Ordinal);

    public TtsOrchestrator(
        IEnumerable<ITtsProvider> providers,
        AudioDiskCache diskCache,
        IAudioPlayer audioPlayer)
    {
        ArgumentNullException.ThrowIfNull(providers);
        this.providers = providers.ToDictionary(p => p.Type);
        this.diskCache = diskCache ?? throw new ArgumentNullException(nameof(diskCache));
        this.audioPlayer = audioPlayer ?? throw new ArgumentNullException(nameof(audioPlayer));
    }

    public ITtsProvider GetActiveProvider(TtsProviderType providerType)
    {
        if (!providers.TryGetValue(providerType, out var provider))
        {
            throw new NotSupportedException($"TTS provider '{providerType}' is not registered.");
        }

        return provider;
    }

    public async Task<AudioPayload> SynthesizeOrGetCachedAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Text must not be empty.", nameof(text));
        }

        var provider = GetActiveProvider(settings.ActiveProvider);
        var providerId = provider.Type.ToString();
        var cacheKey = provider.GetCacheKey(settings);
        var dedupKey = $"{providerId}\0{cacheKey}\0{text}";

        if (settings.EnableDiskCache)
        {
            var cached = await diskCache.TryGetAsync(providerId, cacheKey, text, ct).ConfigureAwait(false);
            if (cached is not null)
            {
                return cached;
            }
        }

        var task = inFlight.GetOrAdd(dedupKey, _ => FetchAndCacheAsync(provider, providerId, cacheKey, text, settings, dedupKey));
        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task SpeakAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct = default)
    {
        var payload = await SynthesizeOrGetCachedAsync(text, settings, ct).ConfigureAwait(false);
        var options = new AudioPlaybackOptions(
            settings.OutputDeviceNumber,
            Math.Clamp(settings.Volume, 0.0f, 1.5f),
            settings.QueueSpeech);

        await audioPlayer.PlayAsync(payload, options, ct).ConfigureAwait(false);
    }

    public void StopAll() => audioPlayer.StopAll();

    public void ClearCache() => diskCache.Clear();

    public long GetCacheSizeBytes() => diskCache.GetTotalSizeBytes();

    private async Task<AudioPayload> FetchAndCacheAsync(
        ITtsProvider provider,
        string providerId,
        string cacheKey,
        string text,
        SirenSettings settings,
        string dedupKey)
    {
        try
        {
            var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.RequestTimeoutSeconds, 3, 60));
            using var timeoutCts = new CancellationTokenSource(timeout);
            var payload = await provider.SynthesizeAsync(text, settings, timeoutCts.Token).ConfigureAwait(false);

            if (settings.EnableDiskCache)
            {
                diskCache.Store(providerId, cacheKey, text, payload, settings.MaxDiskCacheMegabytes);
            }

            return payload;
        }
        finally
        {
            inFlight.TryRemove(dedupKey, out _);
        }
    }
}
