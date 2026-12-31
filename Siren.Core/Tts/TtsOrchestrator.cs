using System.Collections.Concurrent;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class TtsOrchestrator : IDisposable
{
    public const int MaxConcurrentSyntheses = 8;

    private readonly IReadOnlyDictionary<TtsProviderType, ITtsProvider> providers;
    private readonly AudioDiskCache diskCache;
    private readonly IAudioPlayer audioPlayer;
    private readonly ITtsUsageObserver? usageObserver;
    private readonly ConcurrentDictionary<string, Task<AudioPayload>> inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim synthesisGate = new(MaxConcurrentSyntheses, MaxConcurrentSyntheses);
    private readonly CancellationTokenSource shutdownCts = new();
    private volatile bool disposed;

    public TtsOrchestrator(
        IEnumerable<ITtsProvider> providers,
        AudioDiskCache diskCache,
        IAudioPlayer audioPlayer,
        ITtsUsageObserver? usageObserver = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        this.providers = providers.ToDictionary(p => p.Type);
        this.diskCache = diskCache ?? throw new ArgumentNullException(nameof(diskCache));
        this.audioPlayer = audioPlayer ?? throw new ArgumentNullException(nameof(audioPlayer));
        this.usageObserver = usageObserver;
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
        ObjectDisposedException.ThrowIf(disposed, this);

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Text must not be empty.", nameof(text));
        }

        if (text.Length > TextSanitizer.MaxTtsTextLength)
        {
            throw new ArgumentException($"Text exceeds maximum allowed length of {TextSanitizer.MaxTtsTextLength} characters.", nameof(text));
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
                NotifyCacheHit(provider.Type, text, settings);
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

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        shutdownCts.Cancel();
        shutdownCts.Dispose();
        synthesisGate.Dispose();
    }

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
            CancellationTokenSource linkedCts;
            try
            {
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
            }
            catch (ObjectDisposedException)
            {
                throw new OperationCanceledException();
            }

            using (linkedCts)
            {
                linkedCts.CancelAfter(timeout);

                await synthesisGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                try
                {
                    var payload = await provider.SynthesizeAsync(text, settings, linkedCts.Token).ConfigureAwait(false);
                    NotifySynthesisCompleted(provider.Type, text, settings, payload);

                    if (settings.EnableDiskCache)
                    {
                        diskCache.Store(providerId, cacheKey, text, payload, settings.MaxDiskCacheMegabytes);
                    }

                    return payload;
                }
                finally
                {
                    try
                    {
                        synthesisGate.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Orchestrator was disposed while synthesis was in flight.
                    }
                }
            }
        }
        finally
        {
            inFlight.TryRemove(dedupKey, out _);
        }
    }

    private void NotifySynthesisCompleted(TtsProviderType provider, string text, SirenSettings settings, AudioPayload payload)
    {
        if (usageObserver is null)
        {
            return;
        }

        try
        {
            usageObserver.OnSynthesisCompleted(provider, text, settings, payload);
        }
        catch
        {
            // Never let usage tracking disrupt TTS synthesis or playback.
        }
    }

    private void NotifyCacheHit(TtsProviderType provider, string text, SirenSettings settings)
    {
        if (usageObserver is null)
        {
            return;
        }

        try
        {
            usageObserver.OnCacheHit(provider, text, settings);
        }
        catch
        {
            // Never let usage tracking disrupt cached audio playback.
        }
    }
}
