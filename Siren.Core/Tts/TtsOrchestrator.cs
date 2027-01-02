using System.Collections.Concurrent;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public enum SpeechPriority
{
    Normal = 0, // Cast-bar callouts
    High = 1,   // Cactbot bridge, manual Test Speak, /siren speak, IPC
}

public enum SpeakOutcome
{
    Played = 0,
    Preempted = 1,
    DroppedStale = 2,
    Cancelled = 3,
}

public sealed record SpeakRequest(
    string Text,
    SpeechPriority Priority = SpeechPriority.High,
    TimeSpan LeadDelay = default,
    DateTimeOffset? ExpiresAtUtc = null,
    Func<bool>? IsStillRelevant = null,
    bool FromCactbot = false)
{
    public bool IsExpired(DateTimeOffset nowUtc)
    {
        if (ExpiresAtUtc is DateTimeOffset exp && nowUtc >= exp)
        {
            return true;
        }

        return IsStillRelevant is not null && !IsStillRelevant();
    }
}

public sealed record SpokenTakeKey(
    string ProviderId,
    string CacheKey,
    string NormalizedText,
    int VariantIndex,
    string? VariantTag);

public sealed class TtsOrchestrator : IDisposable
{
    public const int MaxConcurrentSyntheses = 8;
    private const int MaxTrackedPhraseVariants = 1024;

    private readonly IReadOnlyDictionary<TtsProviderType, ITtsProvider> providers;
    private readonly AudioDiskCache diskCache;
    private readonly IAudioPlayer audioPlayer;
    private readonly ITtsUsageObserver? usageObserver;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<TimeSpan, CancellationToken, Task> delayAsync;
    private readonly TextNormalizer textNormalizer;
    private readonly CactbotTermObserver? termObserver;
    private readonly ConcurrentDictionary<string, Task<AudioPayload>> inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim synthesisGate = new(MaxConcurrentSyntheses, MaxConcurrentSyntheses);
    private readonly SemaphoreSlim warmUpGate = new(1, 1);
    private readonly CancellationTokenSource shutdownCts = new();
    private readonly object playbackLock = new();
    private readonly object variantLock = new();
    private readonly Dictionary<string, int> lastPlayedVariantByPhrase = new(StringComparer.Ordinal);
    private readonly List<QueuedTurn> waitQueue = [];
    private readonly List<TaskCompletionSource> highIdleWaiters = [];
    private readonly HashSet<NormalTurnState> activeNormalOverlaps = [];

    private SpokenTakeKey? lastSpokenTake;
    private int pendingHighCount;
    private PlaybackSlot? activeSlot;
    private DateTimeOffset nextAllowedStartUtc = DateTimeOffset.MinValue;
    private long nextSequence;
    private volatile bool disposed;

    public TtsOrchestrator(
        IEnumerable<ITtsProvider> providers,
        AudioDiskCache diskCache,
        IAudioPlayer audioPlayer,
        ITtsUsageObserver? usageObserver = null,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        TextNormalizer? textNormalizer = null,
        CactbotTermObserver? termObserver = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        this.providers = providers.ToDictionary(p => p.Type);
        this.diskCache = diskCache ?? throw new ArgumentNullException(nameof(diskCache));
        this.audioPlayer = audioPlayer ?? throw new ArgumentNullException(nameof(audioPlayer));
        this.usageObserver = usageObserver;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.delayAsync = delayAsync ?? Task.Delay;
        this.textNormalizer = textNormalizer ?? new TextNormalizer();
        this.termObserver = termObserver;
    }

    public TextNormalizer Normalizer => textNormalizer;

    public CactbotTermObserver? TermObserver => termObserver;

    public SpokenTakeKey? LastSpokenTake
    {
        get
        {
            lock (variantLock)
            {
                return lastSpokenTake;
            }
        }
    }

    public ITtsProvider GetActiveProvider(TtsProviderType providerType)
    {
        if (!providers.TryGetValue(providerType, out var provider))
        {
            throw new NotSupportedException($"TTS provider '{providerType}' is not registered.");
        }

        return provider;
    }

    public Task<AudioPayload> SynthesizeOrGetCachedAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct = default) =>
        SynthesizeOrGetCachedAsync(text, settings, ct, fromCactbot: false);

    public async Task<AudioPayload> SynthesizeOrGetCachedAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct,
        bool fromCactbot)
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

        if (fromCactbot)
        {
            termObserver?.Observe(text, settings.Normalization, clock());
        }

        var normalizedText = textNormalizer.Normalize(text, settings.Normalization);
        if (string.IsNullOrWhiteSpace(normalizedText))
        {
            throw new ArgumentException("Text must not be empty after normalization.", nameof(text));
        }

        var provider = GetActiveProvider(settings.ActiveProvider);
        var providerId = provider.Type.ToString();
        var cacheKey = provider.GetCacheKey(settings);
        var maxVariants = settings.EnableDiskCache
            ? Math.Clamp(settings.CacheVariantsPerPhrase, 1, AudioDiskCache.MaxVariants)
            : 1;
        var variantTag = ComputeVariantTag(settings);
        var phraseKey = $"{providerId}\0{cacheKey}\0{normalizedText}";

        if (maxVariants == 1)
        {
            return await FetchOrCacheVariantAsync(
                provider,
                providerId,
                cacheKey,
                normalizedText,
                variantIndex: 0,
                variantTag: null,
                settings,
                ct).ConfigureAwait(false);
        }

        var cachedSlots = new List<int>(maxVariants);
        var missingSlots = new List<int>(maxVariants);
        for (var i = 0; i < maxVariants; i++)
        {
            var tag = i == 0 ? null : variantTag;
            if (diskCache.Exists(providerId, cacheKey, normalizedText, i, tag))
            {
                cachedSlots.Add(i);
            }
            else
            {
                missingSlots.Add(i);
            }
        }

        int chosenSlot;
        int? backgroundWarmSlot = null;
        var shouldFetchChosenOnDemand = false;

        lock (variantLock)
        {
            var hasLast = lastPlayedVariantByPhrase.TryGetValue(phraseKey, out var lastSlot);
            if (cachedSlots.Count == 0)
            {
                chosenSlot = 0;
                shouldFetchChosenOnDemand = true;
            }
            else if (!settings.BackgroundWarmExtraVariants && missingSlots.Count > 0 && hasLast && lastSlot == cachedSlots[^1])
            {
                chosenSlot = missingSlots[0];
                shouldFetchChosenOnDemand = true;
            }
            else
            {
                chosenSlot = SelectNextSlot(cachedSlots, hasLast ? lastSlot : -1);
                if (settings.BackgroundWarmExtraVariants && missingSlots.Count > 0)
                {
                    backgroundWarmSlot = missingSlots[0];
                }
            }

            RecordVariantLocked(phraseKey, chosenSlot);
            lastSpokenTake = new SpokenTakeKey(providerId, cacheKey, normalizedText, chosenSlot, chosenSlot == 0 ? null : variantTag);
        }

        var chosenTag = chosenSlot == 0 ? null : variantTag;
        AudioPayload payload;
        if (shouldFetchChosenOnDemand)
        {
            payload = await FetchOrCacheVariantAsync(
                provider,
                providerId,
                cacheKey,
                normalizedText,
                chosenSlot,
                chosenTag,
                settings,
                ct).ConfigureAwait(false);
        }
        else
        {
            var cached = await diskCache.TryGetAsync(providerId, cacheKey, normalizedText, ct, chosenSlot, chosenTag).ConfigureAwait(false);
            if (cached is not null)
            {
                var spokenText = RenderTextForVariant(normalizedText, chosenSlot, settings);
                NotifyCacheHit(provider.Type, spokenText, settings);
                payload = cached;
            }
            else
            {
                payload = await FetchOrCacheVariantAsync(
                    provider,
                    providerId,
                    cacheKey,
                    normalizedText,
                    chosenSlot,
                    chosenTag,
                    settings,
                    ct).ConfigureAwait(false);
            }
        }

        if (backgroundWarmSlot is int warmSlot && !disposed && !shutdownCts.IsCancellationRequested)
        {
            ScheduleBackgroundWarmUp(provider, providerId, cacheKey, normalizedText, warmSlot, warmSlot == 0 ? null : variantTag, settings.Clone());
        }

        return payload;
    }

    public async Task<AudioPayload> SynthesizeSpecificVariantAsync(
        string text,
        SirenSettings settings,
        int variantIndex,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(disposed, this);

        var normalizedText = textNormalizer.Normalize(text, settings.Normalization);
        if (string.IsNullOrWhiteSpace(normalizedText))
        {
            throw new ArgumentException("Text must not be empty after normalization.", nameof(text));
        }

        var clamped = Math.Clamp(variantIndex, 0, AudioDiskCache.MaxVariants - 1);
        var provider = GetActiveProvider(settings.ActiveProvider);
        var providerId = provider.Type.ToString();
        var cacheKey = provider.GetCacheKey(settings);
        var variantTag = clamped == 0 ? null : ComputeVariantTag(settings);
        var phraseKey = $"{providerId}\0{cacheKey}\0{normalizedText}";

        lock (variantLock)
        {
            RecordVariantLocked(phraseKey, clamped);
            lastSpokenTake = new SpokenTakeKey(providerId, cacheKey, normalizedText, clamped, variantTag);
        }

        return await FetchOrCacheVariantAsync(provider, providerId, cacheKey, normalizedText, clamped, variantTag, settings, ct).ConfigureAwait(false);
    }

    public async Task<AudioPayload?> RerollLastTakeAsync(SirenSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(disposed, this);

        var last = LastSpokenTake;
        if (last is null)
        {
            return null;
        }

        var provider = GetActiveProvider(settings.ActiveProvider);
        var providerId = provider.Type.ToString();
        var cacheKey = provider.GetCacheKey(settings);
        var slotTag = last.VariantIndex == 0 ? null : last.VariantTag;

        diskCache.DeleteVariant(last.ProviderId, last.CacheKey, last.NormalizedText, last.VariantIndex, slotTag);
        if (!string.Equals(providerId, last.ProviderId, StringComparison.Ordinal)
            || !string.Equals(cacheKey, last.CacheKey, StringComparison.Ordinal))
        {
            diskCache.DeleteVariant(providerId, cacheKey, last.NormalizedText, last.VariantIndex, slotTag);
        }

        return await FetchOrCacheVariantAsync(
            provider,
            providerId,
            cacheKey,
            last.NormalizedText,
            last.VariantIndex,
            last.VariantIndex == 0 ? null : ComputeVariantTag(settings),
            settings,
            ct,
            bypassCacheRead: true).ConfigureAwait(false);
    }

    public Task SpeakAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct = default) =>
        SpeakAsync(new SpeakRequest(text, SpeechPriority.High), settings, ct);

    public Task<SpeakOutcome> SpeakAsync(
        SpeakRequest request,
        SirenSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(disposed, this);

        var serialize = settings.QueueSpeech || settings.CactbotBridge.Enabled;
        var separation = TimeSpan.FromMilliseconds(Math.Clamp(settings.CalloutSeparationMilliseconds, 0, 1500));
        var allowPreempt = settings.CactbotBridge.PreemptCastCallouts;
        var playbackOptions = new AudioPlaybackOptions(
            settings.OutputDeviceNumber,
            Math.Clamp(settings.Volume, 0.0f, 1.5f),
            QueueSpeech: false);

        return request.Priority == SpeechPriority.High
            ? SpeakHighAsync(request, settings, playbackOptions, serialize, separation, allowPreempt, ct)
            : SpeakNormalAsync(request, settings, playbackOptions, serialize, separation, ct);
    }

    public void StopAll()
    {
        List<CancellationTokenSource> toCancel = [];
        lock (playbackLock)
        {
            if (activeSlot is not null)
            {
                toCancel.Add(activeSlot.State.TurnCts);
            }

            foreach (var overlap in activeNormalOverlaps)
            {
                toCancel.Add(overlap.TurnCts);
            }

            foreach (var waiter in waitQueue)
            {
                toCancel.Add(waiter.State.TurnCts);
            }

            nextAllowedStartUtc = DateTimeOffset.MinValue;
        }

        foreach (var cts in toCancel)
        {
            TryCancel(cts);
        }

        audioPlayer.StopAll();
    }

    public void ClearCache() => diskCache.Clear();

    public long GetCacheSizeBytes() => diskCache.GetTotalSizeBytes();

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        List<CancellationTokenSource> toCancel = [];
        List<TaskCompletionSource> idleToWake;

        lock (playbackLock)
        {
            if (activeSlot is not null)
            {
                toCancel.Add(activeSlot.State.TurnCts);
            }

            foreach (var overlap in activeNormalOverlaps)
            {
                toCancel.Add(overlap.TurnCts);
            }

            foreach (var waiter in waitQueue)
            {
                toCancel.Add(waiter.State.TurnCts);
                waiter.Ready.TrySetCanceled();
            }

            waitQueue.Clear();
            idleToWake = [.. highIdleWaiters];
            highIdleWaiters.Clear();
        }

        foreach (var cts in toCancel)
        {
            TryCancel(cts);
        }

        foreach (var tcs in idleToWake)
        {
            tcs.TrySetCanceled();
        }

        shutdownCts.Cancel();
        shutdownCts.Dispose();
        synthesisGate.Dispose();
        warmUpGate.Dispose();
    }

    private async Task<SpeakOutcome> SpeakHighAsync(
        SpeakRequest request,
        SirenSettings settings,
        AudioPlaybackOptions playbackOptions,
        bool serialize,
        TimeSpan separation,
        bool allowPreempt,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested || shutdownCts.IsCancellationRequested)
        {
            return SpeakOutcome.Cancelled;
        }

        List<CancellationTokenSource>? toPreempt = null;
        lock (playbackLock)
        {
            pendingHighCount++;
            if (allowPreempt)
            {
                if (activeSlot is { Priority: SpeechPriority.Normal } normalSlot)
                {
                    normalSlot.State.PreemptedByHigh = true;
                    if (normalSlot.IsPlaying)
                    {
                        nextAllowedStartUtc = DateTimeOffset.MinValue;
                    }

                    toPreempt ??= [];
                    toPreempt.Add(normalSlot.State.TurnCts);
                }

                if (activeNormalOverlaps.Count > 0)
                {
                    nextAllowedStartUtc = DateTimeOffset.MinValue;
                    toPreempt ??= [];
                    foreach (var overlap in activeNormalOverlaps)
                    {
                        overlap.PreemptedByHigh = true;
                        toPreempt.Add(overlap.TurnCts);
                    }
                }
            }
        }

        if (toPreempt is not null)
        {
            foreach (var cts in toPreempt)
            {
                TryCancel(cts);
            }
        }

        try
        {
            var payload = await SynthesizeOrGetCachedAsync(request.Text, settings, ct, request.FromCactbot).ConfigureAwait(false);

            if (!serialize)
            {
                using var linked = CreateLinkedCts(ct);
                if (linked is null)
                {
                    return SpeakOutcome.Cancelled;
                }

                await audioPlayer.PlayAsync(payload, playbackOptions, linked.Token).ConfigureAwait(false);
                if (separation > TimeSpan.Zero)
                {
                    lock (playbackLock)
                    {
                        var candidate = clock() + separation;
                        if (candidate > nextAllowedStartUtc)
                        {
                            nextAllowedStartUtc = candidate;
                        }
                    }
                }

                return SpeakOutcome.Played;
            }

            var slot = await AcquireSlotAsync(SpeechPriority.High, ct).ConfigureAwait(false);
            if (slot is null)
            {
                return SpeakOutcome.Cancelled;
            }

            try
            {
                var gap = GetRemainingSeparationGap();
                if (gap > TimeSpan.Zero)
                {
                    await delayAsync(gap, slot.State.TurnCts.Token).ConfigureAwait(false);
                }

                slot.IsPlaying = true;
                await audioPlayer.PlayAsync(payload, playbackOptions, slot.State.TurnCts.Token).ConfigureAwait(false);

                lock (playbackLock)
                {
                    nextAllowedStartUtc = separation > TimeSpan.Zero ? clock() + separation : DateTimeOffset.MinValue;
                }

                return SpeakOutcome.Played;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || shutdownCts.IsCancellationRequested || slot.State.TurnCts.IsCancellationRequested)
            {
                return SpeakOutcome.Cancelled;
            }
            finally
            {
                ReleaseSlot(slot);
                slot.State.TurnCts.Dispose();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || shutdownCts.IsCancellationRequested)
        {
            return SpeakOutcome.Cancelled;
        }
        finally
        {
            List<TaskCompletionSource>? idleToWake = null;
            lock (playbackLock)
            {
                pendingHighCount = Math.Max(0, pendingHighCount - 1);
                if (pendingHighCount == 0)
                {
                    if (highIdleWaiters.Count > 0)
                    {
                        idleToWake = [.. highIdleWaiters];
                        highIdleWaiters.Clear();
                    }

                    TryGrantNextSlotLocked();
                }
            }

            if (idleToWake is not null)
            {
                foreach (var waiter in idleToWake)
                {
                    waiter.TrySetResult();
                }
            }
        }
    }

    private async Task<SpeakOutcome> SpeakNormalAsync(
        SpeakRequest request,
        SirenSettings settings,
        AudioPlaybackOptions playbackOptions,
        bool serialize,
        TimeSpan separation,
        CancellationToken ct)
    {
        if (request.LeadDelay > TimeSpan.Zero)
        {
            using var leadCts = CreateLinkedCts(ct);
            if (leadCts is null)
            {
                return SpeakOutcome.Cancelled;
            }

            try
            {
                await delayAsync(request.LeadDelay, leadCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return SpeakOutcome.Cancelled;
            }
        }

        while (true)
        {
            if (ct.IsCancellationRequested || shutdownCts.IsCancellationRequested)
            {
                return SpeakOutcome.Cancelled;
            }

            if (request.IsExpired(clock()))
            {
                return SpeakOutcome.DroppedStale;
            }

            PlaybackSlot? slot = null;
            NormalTurnState turnState;

            if (serialize)
            {
                slot = await AcquireSlotAsync(SpeechPriority.Normal, ct).ConfigureAwait(false);
                if (slot is null)
                {
                    return SpeakOutcome.Cancelled;
                }

                turnState = slot.State;
            }
            else
            {
                if (!await WaitUntilHighIdleAsync(ct).ConfigureAwait(false))
                {
                    return SpeakOutcome.Cancelled;
                }

                var linked = CreateLinkedCts(ct);
                if (linked is null)
                {
                    return SpeakOutcome.Cancelled;
                }

                turnState = new NormalTurnState(linked);
            }

            var registeredOverlap = false;
            var retryBehindHigh = false;
            try
            {
                if (request.IsExpired(clock()))
                {
                    return SpeakOutcome.DroppedStale;
                }

                var gap = GetRemainingSeparationGap();
                if (gap > TimeSpan.Zero)
                {
                    await delayAsync(gap, turnState.TurnCts.Token).ConfigureAwait(false);
                }

                if (request.IsExpired(clock()))
                {
                    return SpeakOutcome.DroppedStale;
                }

                var effectiveSettings = GoogleCloudTtsProvider.ApplyCastBarProfile(settings);
                var payload = await SynthesizeOrGetCachedAsync(request.Text, effectiveSettings, turnState.TurnCts.Token).ConfigureAwait(false);

                if (request.IsExpired(clock()))
                {
                    return SpeakOutcome.DroppedStale;
                }

                if (serialize)
                {
                    lock (playbackLock)
                    {
                        if (turnState.PreemptedByHigh)
                        {
                            retryBehindHigh = true;
                        }
                        else
                        {
                            slot!.IsPlaying = true;
                        }
                    }
                }
                else
                {
                    lock (playbackLock)
                    {
                        if (pendingHighCount > 0 || clock() < nextAllowedStartUtc || turnState.PreemptedByHigh)
                        {
                            retryBehindHigh = true;
                        }
                        else
                        {
                            activeNormalOverlaps.Add(turnState);
                            registeredOverlap = true;
                        }
                    }
                }

                if (retryBehindHigh)
                {
                    continue;
                }

                await audioPlayer.PlayAsync(payload, playbackOptions, turnState.TurnCts.Token).ConfigureAwait(false);

                lock (playbackLock)
                {
                    if (separation > TimeSpan.Zero)
                    {
                        var candidate = clock() + separation;
                        if (candidate > nextAllowedStartUtc)
                        {
                            nextAllowedStartUtc = candidate;
                        }
                    }
                }

                return SpeakOutcome.Played;
            }
            catch (OperationCanceledException) when (turnState.PreemptedByHigh && !ct.IsCancellationRequested && !shutdownCts.IsCancellationRequested)
            {
                var wasPlaying = slot?.IsPlaying == true || registeredOverlap;
                if (wasPlaying)
                {
                    return SpeakOutcome.Preempted;
                }

                retryBehindHigh = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || shutdownCts.IsCancellationRequested || turnState.TurnCts.IsCancellationRequested)
            {
                return SpeakOutcome.Cancelled;
            }
            finally
            {
                if (registeredOverlap)
                {
                    lock (playbackLock)
                    {
                        activeNormalOverlaps.Remove(turnState);
                    }
                }

                if (slot is not null)
                {
                    ReleaseSlot(slot);
                }

                turnState.TurnCts.Dispose();
            }

            if (!retryBehindHigh)
            {
                return SpeakOutcome.Cancelled;
            }
        }
    }

    private TimeSpan GetRemainingSeparationGap()
    {
        lock (playbackLock)
        {
            var gap = nextAllowedStartUtc - clock();
            return gap > TimeSpan.Zero ? gap : TimeSpan.Zero;
        }
    }

    private async Task<bool> WaitUntilHighIdleAsync(CancellationToken ct)
    {
        TaskCompletionSource tcs;
        lock (playbackLock)
        {
            if (disposed || shutdownCts.IsCancellationRequested || ct.IsCancellationRequested)
            {
                return false;
            }

            if (pendingHighCount == 0)
            {
                return true;
            }

            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            highIdleWaiters.Add(tcs);
        }

        using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), tcs);
        try
        {
            await tcs.Task.ConfigureAwait(false);
            return !disposed && !shutdownCts.IsCancellationRequested && !ct.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            lock (playbackLock)
            {
                highIdleWaiters.Remove(tcs);
            }

            return false;
        }
    }

    private async Task<PlaybackSlot?> AcquireSlotAsync(SpeechPriority priority, CancellationToken ct)
    {
        var linked = CreateLinkedCts(ct);
        if (linked is null)
        {
            return null;
        }

        var state = new NormalTurnState(linked);
        QueuedTurn turn;

        lock (playbackLock)
        {
            if (disposed || shutdownCts.IsCancellationRequested || ct.IsCancellationRequested)
            {
                linked.Dispose();
                return null;
            }

            var canGrantNow = activeSlot is null
                              && (priority == SpeechPriority.High || pendingHighCount == 0)
                              && (waitQueue.Count == 0 || (priority == SpeechPriority.High && waitQueue[0].Priority == SpeechPriority.Normal));
            if (canGrantNow)
            {
                var immediate = new PlaybackSlot(priority, state);
                activeSlot = immediate;
                return immediate;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            turn = new QueuedTurn(priority, ++nextSequence, tcs, state);
            InsertQueuedTurnLocked(turn);
        }

        using var reg = linked.Token.Register(static s =>
        {
            var (orchestrator, queued) = ((TtsOrchestrator, QueuedTurn))s!;
            lock (orchestrator.playbackLock)
            {
                orchestrator.waitQueue.Remove(queued);
            }

            queued.Ready.TrySetCanceled();
        }, (this, turn));

        try
        {
            await turn.Ready.Task.ConfigureAwait(false);
            if (turn.GrantedSlot is null || linked.IsCancellationRequested)
            {
                if (turn.GrantedSlot is not null)
                {
                    ReleaseSlot(turn.GrantedSlot);
                }

                linked.Dispose();
                return null;
            }

            return turn.GrantedSlot;
        }
        catch (OperationCanceledException)
        {
            if (turn.GrantedSlot is not null)
            {
                ReleaseSlot(turn.GrantedSlot);
            }

            linked.Dispose();
            return null;
        }
    }

    private void InsertQueuedTurnLocked(QueuedTurn turn)
    {
        var insertAt = waitQueue.Count;
        for (var i = 0; i < waitQueue.Count; i++)
        {
            var existing = waitQueue[i];
            if (turn.Priority > existing.Priority
                || (turn.Priority == existing.Priority && turn.Sequence < existing.Sequence))
            {
                insertAt = i;
                break;
            }
        }

        waitQueue.Insert(insertAt, turn);
    }

    private void ReleaseSlot(PlaybackSlot slot)
    {
        lock (playbackLock)
        {
            if (ReferenceEquals(activeSlot, slot))
            {
                activeSlot = null;
                TryGrantNextSlotLocked();
            }
        }
    }

    private void TryGrantNextSlotLocked()
    {
        while (activeSlot is null && waitQueue.Count > 0)
        {
            var next = waitQueue[0];
            if (next.Priority == SpeechPriority.Normal && pendingHighCount > 0)
            {
                break;
            }

            waitQueue.RemoveAt(0);
            if (next.State.TurnCts.IsCancellationRequested)
            {
                next.Ready.TrySetCanceled();
                continue;
            }

            var slot = new PlaybackSlot(next.Priority, next.State);
            next.GrantedSlot = slot;
            activeSlot = slot;
            if (!next.Ready.TrySetResult(true))
            {
                activeSlot = null;
                next.GrantedSlot = null;
            }
        }
    }

    private CancellationTokenSource? CreateLinkedCts(CancellationToken ct)
    {
        if (disposed || shutdownCts.IsCancellationRequested || ct.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            return CancellationTokenSource.CreateLinkedTokenSource(ct, shutdownCts.Token);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
    }

    private async Task<AudioPayload> FetchOrCacheVariantAsync(
        ITtsProvider provider,
        string providerId,
        string cacheKey,
        string normalizedText,
        int variantIndex,
        string? variantTag,
        SirenSettings settings,
        CancellationToken ct,
        bool bypassCacheRead = false)
    {
        var slotTag = variantIndex == 0 ? null : variantTag;
        var spokenText = RenderTextForVariant(normalizedText, variantIndex, settings);
        var dedupKey = variantIndex == 0
            ? $"{providerId}\0{cacheKey}\0{normalizedText}"
            : $"{providerId}\0{cacheKey}\0{normalizedText}\0v{variantIndex}\0{slotTag}";

        if (!bypassCacheRead && settings.EnableDiskCache)
        {
            var cached = await diskCache.TryGetAsync(providerId, cacheKey, normalizedText, ct, variantIndex, slotTag).ConfigureAwait(false);
            if (cached is not null)
            {
                NotifyCacheHit(provider.Type, spokenText, settings);
                lock (variantLock)
                {
                    lastSpokenTake = new SpokenTakeKey(providerId, cacheKey, normalizedText, variantIndex, slotTag);
                }

                return cached;
            }
        }

        Task<AudioPayload> task;
        if (bypassCacheRead)
        {
            task = FetchAndCacheAsync(provider, providerId, cacheKey, normalizedText, spokenText, variantIndex, slotTag, settings, dedupKey);
        }
        else
        {
            task = inFlight.GetOrAdd(
                dedupKey,
                _ => FetchAndCacheAsync(provider, providerId, cacheKey, normalizedText, spokenText, variantIndex, slotTag, settings, dedupKey));
        }

        AudioPayload payload;
        try
        {
            payload = await task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (task.IsCompleted)
            {
                inFlight.TryRemove(new KeyValuePair<string, Task<AudioPayload>>(dedupKey, task));
            }
        }

        lock (variantLock)
        {
            lastSpokenTake = new SpokenTakeKey(providerId, cacheKey, normalizedText, variantIndex, slotTag);
        }

        return payload;
    }

    private void ScheduleBackgroundWarmUp(
        ITtsProvider provider,
        string providerId,
        string cacheKey,
        string normalizedText,
        int variantIndex,
        string? variantTag,
        SirenSettings settingsSnapshot)
    {
        var slotTag = variantIndex == 0 ? null : variantTag;
        var dedupKey = $"{providerId}\0{cacheKey}\0{normalizedText}\0v{variantIndex}\0{slotTag}";
        if (inFlight.ContainsKey(dedupKey))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (!await warmUpGate.WaitAsync(0, shutdownCts.Token).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            try
            {
                if (disposed || shutdownCts.IsCancellationRequested)
                {
                    return;
                }

                if (diskCache.Exists(providerId, cacheKey, normalizedText, variantIndex, slotTag))
                {
                    return;
                }

                var spokenText = RenderTextForVariant(normalizedText, variantIndex, settingsSnapshot);
                var task = inFlight.GetOrAdd(
                    dedupKey,
                    _ => FetchAndCacheAsync(provider, providerId, cacheKey, normalizedText, spokenText, variantIndex, slotTag, settingsSnapshot, dedupKey));
                try
                {
                    await task.ConfigureAwait(false);
                }
                finally
                {
                    if (task.IsCompleted)
                    {
                        inFlight.TryRemove(new KeyValuePair<string, Task<AudioPayload>>(dedupKey, task));
                    }
                }
            }
            catch
            {
                // Background warm-up is strictly best-effort and must never crash the plugin.
            }
            finally
            {
                try
                {
                    warmUpGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Orchestrator disposed during warm-up.
                }
            }
        });
    }

    private static int SelectNextSlot(List<int> cachedSlots, int lastSlot)
    {
        if (cachedSlots.Count == 1)
        {
            return cachedSlots[0];
        }

        foreach (var slot in cachedSlots)
        {
            if (slot > lastSlot)
            {
                return slot;
            }
        }

        return cachedSlots[0];
    }

    private void RecordVariantLocked(string phraseKey, int slot)
    {
        if (lastPlayedVariantByPhrase.Count >= MaxTrackedPhraseVariants && !lastPlayedVariantByPhrase.ContainsKey(phraseKey))
        {
            lastPlayedVariantByPhrase.Clear();
        }

        lastPlayedVariantByPhrase[phraseKey] = slot;
    }

    public static string RenderTextForVariant(string normalizedText, int variantIndex, SirenSettings settings)
    {
        if (variantIndex <= 0 || !settings.UsePunctuationInflectionVariants)
        {
            return normalizedText;
        }

        var suffixes = TextNormalizer.SanitizeSuffixList(settings.VariantPunctuationSuffixes);
        var suffix = suffixes[(variantIndex - 1) % suffixes.Count];
        return TextNormalizer.ApplyVariantPunctuation(normalizedText, suffix);
    }

    public static string? ComputeVariantTag(SirenSettings settings)
    {
        if (!settings.UsePunctuationInflectionVariants)
        {
            return null;
        }

        var suffixes = TextNormalizer.SanitizeSuffixList(settings.VariantPunctuationSuffixes);
        var raw = "p:" + string.Join("|", suffixes);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexStringLower(hash)[..8];
    }

    private async Task<AudioPayload> FetchAndCacheAsync(
        ITtsProvider provider,
        string providerId,
        string cacheKey,
        string normalizedText,
        string spokenText,
        int variantIndex,
        string? variantTag,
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
                    var payload = await provider.SynthesizeAsync(spokenText, settings, linkedCts.Token).ConfigureAwait(false);
                    NotifySynthesisCompleted(provider.Type, spokenText, settings, payload);

                    if (settings.EnableDiskCache)
                    {
                        diskCache.Store(
                            providerId,
                            cacheKey,
                            normalizedText,
                            payload,
                            settings.MaxDiskCacheMegabytes,
                            variantIndex,
                            variantTag);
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

    private sealed class NormalTurnState(CancellationTokenSource turnCts)
    {
        public CancellationTokenSource TurnCts { get; } = turnCts;
        public volatile bool PreemptedByHigh;
    }

    private sealed class PlaybackSlot(SpeechPriority priority, NormalTurnState state)
    {
        public SpeechPriority Priority { get; } = priority;
        public NormalTurnState State { get; } = state;
        public bool IsPlaying { get; set; }
    }

    private sealed class QueuedTurn(
        SpeechPriority priority,
        long sequence,
        TaskCompletionSource<bool> ready,
        NormalTurnState state)
    {
        public SpeechPriority Priority { get; } = priority;
        public long Sequence { get; } = sequence;
        public TaskCompletionSource<bool> Ready { get; } = ready;
        public NormalTurnState State { get; } = state;
        public PlaybackSlot? GrantedSlot { get; set; }
    }
}
