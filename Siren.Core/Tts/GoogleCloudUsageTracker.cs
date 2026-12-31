using System.Globalization;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public interface ITtsUsageObserver
{
    void OnSynthesisCompleted(TtsProviderType provider, string text, SirenSettings settings, AudioPayload payload);

    void OnCacheHit(TtsProviderType provider, string text, SirenSettings settings);
}

public enum GoogleCloudBillingTier
{
    StandardWaveNet = 0,
    Neural2Polyglot = 1,
    ChirpHd = 2,
    Studio = 3,
    GeminiFlash = 4,
    GeminiPro = 5,
    Other = 6,
}

public sealed record GoogleCloudTierUsageSnapshot(
    GoogleCloudBillingTier Tier,
    string DisplayName,
    long Requests,
    long Characters,
    long FreeLimitCharacters,
    long EstimatedInputTokens,
    long EstimatedOutputAudioTokens,
    decimal EstimatedCostUsd)
{
    public bool HasFreeTier => FreeLimitCharacters > 0;

    public long RemainingFreeCharacters => Math.Max(0, FreeLimitCharacters - Characters);

    public long OverageCharacters => HasFreeTier ? Math.Max(0, Characters - FreeLimitCharacters) : 0;

    public float FreeTierFraction => FreeLimitCharacters > 0
        ? Math.Clamp((float)Characters / FreeLimitCharacters, 0f, 1f)
        : 1f;

    public double FreeTierPercent => FreeLimitCharacters > 0
        ? (Characters * 100.0) / FreeLimitCharacters
        : 100.0;
}

public sealed record GoogleCloudUsageSnapshot(
    string MonthKey,
    long CacheSavedRequests,
    long CacheSavedCharacters,
    IReadOnlyDictionary<GoogleCloudBillingTier, GoogleCloudTierUsageSnapshot> Tiers,
    decimal TotalEstimatedCostUsd)
{
    public GoogleCloudTierUsageSnapshot GetTier(GoogleCloudBillingTier tier)
    {
        return Tiers.TryGetValue(tier, out var snapshot)
            ? snapshot
            : new GoogleCloudTierUsageSnapshot(
                tier,
                GoogleCloudUsageTracker.GetTierDisplayName(tier),
                0,
                0,
                GoogleCloudUsageTracker.GetFreeTierCharacterLimit(tier),
                0,
                0,
                0m);
    }
}

public sealed class GoogleCloudUsageTracker : ITtsUsageObserver, IDisposable
{
    public const int MaxUsageFileBytes = 256 * 1024;
    private const int StateVersion = 1;
    private const int CacheHitPersistInterval = 10;
    private const double AudioTokensPerSecond = 25.0;

    private static readonly GoogleCloudBillingTier[] AllTiers = Enum.GetValues<GoogleCloudBillingTier>();
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false };

    private readonly object sync = new();
    private readonly string? filePath;
    private readonly Func<DateTimeOffset> clock;
    private PersistedUsageState state;
    private volatile GoogleCloudUsageSnapshot cachedSnapshot;
    private bool dirty;
    private int cacheHitsSincePersist;
    private bool disposed;

    public GoogleCloudUsageTracker(
        string? directoryPath = null,
        Func<DateTimeOffset>? clock = null,
        string fileName = "siren.usage.json")
    {
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (!string.IsNullOrWhiteSpace(directoryPath))
        {
            SafeFileHelper.ValidateSinglePathSegment(fileName);
            var fullDir = Path.GetFullPath(directoryPath);
            SafeFileHelper.EnsureDirectoryNotSymlink(fullDir);
            filePath = SafeFileHelper.ResolveContainedPath(fullDir, fileName);
            SafeFileHelper.EnsureNotSymlink(filePath);
        }

        state = LoadOrCreateState(CurrentMonthKey());
        cachedSnapshot = BuildSnapshot(state);
    }

    public static GoogleCloudBillingTier ClassifyTier(string? voiceName, string? geminiModelName = null)
    {
        if (GoogleCloudTtsProvider.RequiresModelName(voiceName))
        {
            var effectiveModel = string.IsNullOrWhiteSpace(geminiModelName)
                ? GoogleCloudTtsProvider.DefaultGeminiModelName
                : geminiModelName.Trim();

            return effectiveModel.Equals("gemini-2.5-pro-tts", StringComparison.OrdinalIgnoreCase)
                   || effectiveModel.Equals("gemini-3.1-flash-tts-preview", StringComparison.OrdinalIgnoreCase)
                ? GoogleCloudBillingTier.GeminiPro
                : GoogleCloudBillingTier.GeminiFlash;
        }

        var name = voiceName?.Trim() ?? string.Empty;
        if (name.Contains("-Standard-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-Wavenet-", StringComparison.OrdinalIgnoreCase))
        {
            return GoogleCloudBillingTier.StandardWaveNet;
        }

        if (name.Contains("-Neural2-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-Polyglot-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-News-", StringComparison.OrdinalIgnoreCase))
        {
            return GoogleCloudBillingTier.Neural2Polyglot;
        }

        if (name.Contains("-Chirp3-HD-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-Chirp-HD-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-Journey-", StringComparison.OrdinalIgnoreCase))
        {
            return GoogleCloudBillingTier.ChirpHd;
        }

        if (name.Contains("-Studio-", StringComparison.OrdinalIgnoreCase))
        {
            return GoogleCloudBillingTier.Studio;
        }

        return GoogleCloudBillingTier.Other;
    }

    public static string GetTierDisplayName(GoogleCloudBillingTier tier) => tier switch
    {
        GoogleCloudBillingTier.StandardWaveNet => "Standard / WaveNet",
        GoogleCloudBillingTier.Neural2Polyglot => "Neural2 / Polyglot / News",
        GoogleCloudBillingTier.ChirpHd => "Chirp 3: HD / Chirp HD / Journey",
        GoogleCloudBillingTier.Studio => "Studio",
        GoogleCloudBillingTier.GeminiFlash => "Gemini-TTS (Flash)",
        GoogleCloudBillingTier.GeminiPro => "Gemini-TTS (Pro / 3.1 Flash)",
        _ => "Other / Casual",
    };

    public static long GetFreeTierCharacterLimit(GoogleCloudBillingTier tier) => tier switch
    {
        GoogleCloudBillingTier.StandardWaveNet => 4_000_000L,
        GoogleCloudBillingTier.Neural2Polyglot => 1_000_000L,
        GoogleCloudBillingTier.ChirpHd => 1_000_000L,
        GoogleCloudBillingTier.Studio => 1_000_000L,
        _ => 0L,
    };

    public static decimal GetPricePerMillionChars(GoogleCloudBillingTier tier) => tier switch
    {
        GoogleCloudBillingTier.StandardWaveNet => 4m,
        GoogleCloudBillingTier.Neural2Polyglot => 16m,
        GoogleCloudBillingTier.ChirpHd => 30m,
        GoogleCloudBillingTier.Studio => 160m,
        _ => 0m,
    };

    public static int CountBillableCharacters(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    public static double EstimateAudioDurationSeconds(AudioPayload payload, int charCount)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (payload.Format == AudioContainerFormat.Wav)
        {
            try
            {
                var parsed = WavParser.Parse(payload.Data);
                var bytesPerSecond = parsed.SampleRate * parsed.Channels * (parsed.BitsPerSample / 8.0);
                if (bytesPerSecond > 0)
                {
                    return Math.Max(0.0, parsed.DataLength / bytesPerSecond);
                }
            }
            catch (InvalidDataException)
            {
                // Fall back to character-rate estimate for non-standard/malformed WAV payloads.
            }
        }

        return Math.Max(0.5, charCount / 15.0);
    }

    public void OnSynthesisCompleted(TtsProviderType provider, string text, SirenSettings settings, AudioPayload payload)
    {
        if (provider != TtsProviderType.GoogleCloud || disposed)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(payload);

        var cfg = settings.GoogleCloud;
        var tier = ClassifyTier(cfg.VoiceName, cfg.ModelName);
        var textChars = CountBillableCharacters(text);

        long inputTokens = 0;
        long outputAudioTokens = 0;
        if (tier is GoogleCloudBillingTier.GeminiFlash or GoogleCloudBillingTier.GeminiPro)
        {
            var promptSanitized = TextSanitizer.SanitizeText(cfg.StylePrompt).Trim();
            if (promptSanitized.Length > GoogleCloudTtsProvider.MaxStylePromptLength)
            {
                promptSanitized = promptSanitized[..GoogleCloudTtsProvider.MaxStylePromptLength];
            }

            var promptChars = CountBillableCharacters(promptSanitized);
            inputTokens = (long)Math.Ceiling((textChars + promptChars) / 4.0);
            var durationSeconds = EstimateAudioDurationSeconds(payload, textChars);
            outputAudioTokens = (long)Math.Ceiling(durationSeconds * AudioTokensPerSecond);
        }

        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            EnsureCurrentMonthLocked();
            var bucket = GetOrCreateBucketLocked(tier);
            bucket.Requests++;
            bucket.Characters += textChars;
            bucket.EstimatedInputTokens += inputTokens;
            bucket.EstimatedOutputAudioTokens += outputAudioTokens;

            cachedSnapshot = BuildSnapshot(state);
            dirty = true;
            cacheHitsSincePersist = 0;
            TryPersistLocked();
        }
    }

    public void OnCacheHit(TtsProviderType provider, string text, SirenSettings settings)
    {
        if (provider != TtsProviderType.GoogleCloud || disposed)
        {
            return;
        }

        var charCount = CountBillableCharacters(text);

        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            EnsureCurrentMonthLocked();
            state.CacheSavedRequests++;
            state.CacheSavedCharacters += charCount;

            cachedSnapshot = BuildSnapshot(state);
            dirty = true;
            cacheHitsSincePersist++;

            if (cacheHitsSincePersist >= CacheHitPersistInterval)
            {
                cacheHitsSincePersist = 0;
                TryPersistLocked();
            }
        }
    }

    public GoogleCloudUsageSnapshot GetSnapshot()
    {
        var currentMonth = CurrentMonthKey();
        var current = cachedSnapshot;
        if (string.Equals(current.MonthKey, currentMonth, StringComparison.Ordinal))
        {
            return current;
        }

        lock (sync)
        {
            if (EnsureCurrentMonthLocked())
            {
                cachedSnapshot = BuildSnapshot(state);
                dirty = true;
                cacheHitsSincePersist = 0;
                TryPersistLocked();
            }

            return cachedSnapshot;
        }
    }

    public void ResetCurrentMonth()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            state = new PersistedUsageState
            {
                Version = StateVersion,
                MonthKey = CurrentMonthKey(),
            };
            cachedSnapshot = BuildSnapshot(state);
            dirty = true;
            cacheHitsSincePersist = 0;
            TryPersistLocked();
        }
    }

    public void Flush()
    {
        lock (sync)
        {
            if (dirty && !disposed)
            {
                cacheHitsSincePersist = 0;
                TryPersistLocked();
            }
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            if (dirty)
            {
                cacheHitsSincePersist = 0;
                TryPersistLocked();
            }

            disposed = true;
        }
    }

    private string CurrentMonthKey() => clock().UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private bool EnsureCurrentMonthLocked()
    {
        var currentMonth = CurrentMonthKey();
        if (string.Equals(state.MonthKey, currentMonth, StringComparison.Ordinal))
        {
            return false;
        }

        state = new PersistedUsageState
        {
            Version = StateVersion,
            MonthKey = currentMonth,
        };
        return true;
    }

    private TierBucket GetOrCreateBucketLocked(GoogleCloudBillingTier tier)
    {
        var key = tier.ToString();
        if (!state.Tiers.TryGetValue(key, out var bucket))
        {
            bucket = new TierBucket();
            state.Tiers[key] = bucket;
        }

        return bucket;
    }

    private PersistedUsageState LoadOrCreateState(string currentMonth)
    {
        if (filePath is null || !File.Exists(filePath))
        {
            return new PersistedUsageState
            {
                Version = StateVersion,
                MonthKey = currentMonth,
            };
        }

        try
        {
            var bytes = SafeFileHelper.ReadBytesBounded(filePath, MaxUsageFileBytes);
            var loaded = JsonSerializer.Deserialize<PersistedUsageState>(bytes);
            if (loaded is null
                || loaded.Version != StateVersion
                || string.IsNullOrWhiteSpace(loaded.MonthKey)
                || !string.Equals(loaded.MonthKey, currentMonth, StringComparison.Ordinal))
            {
                return new PersistedUsageState
                {
                    Version = StateVersion,
                    MonthKey = currentMonth,
                };
            }

            loaded.CacheSavedRequests = Math.Max(0, loaded.CacheSavedRequests);
            loaded.CacheSavedCharacters = Math.Max(0, loaded.CacheSavedCharacters);
            loaded.Tiers ??= new Dictionary<string, TierBucket>(StringComparer.Ordinal);

            var sanitizedTiers = new Dictionary<string, TierBucket>(StringComparer.Ordinal);
            foreach (var (key, bucket) in loaded.Tiers)
            {
                if (bucket is null || !Enum.TryParse<GoogleCloudBillingTier>(key, ignoreCase: false, out _))
                {
                    continue;
                }

                sanitizedTiers[key] = new TierBucket
                {
                    Requests = Math.Max(0, bucket.Requests),
                    Characters = Math.Max(0, bucket.Characters),
                    EstimatedInputTokens = Math.Max(0, bucket.EstimatedInputTokens),
                    EstimatedOutputAudioTokens = Math.Max(0, bucket.EstimatedOutputAudioTokens),
                };
            }

            loaded.Tiers = sanitizedTiers;
            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            return new PersistedUsageState
            {
                Version = StateVersion,
                MonthKey = currentMonth,
            };
        }
    }

    private void TryPersistLocked()
    {
        if (filePath is null)
        {
            dirty = false;
            return;
        }

        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, SerializerOptions);
            SafeFileHelper.AtomicWriteBytes(filePath, bytes);
            dirty = false;
        }
        catch
        {
            // Keep dirty=true and avoid disrupting TTS playback on transient I/O errors.
        }
    }

    private static GoogleCloudUsageSnapshot BuildSnapshot(PersistedUsageState current)
    {
        var map = new Dictionary<GoogleCloudBillingTier, GoogleCloudTierUsageSnapshot>(AllTiers.Length);
        var totalCost = 0m;

        foreach (var tier in AllTiers)
        {
            var key = tier.ToString();
            current.Tiers.TryGetValue(key, out var bucket);

            var requests = bucket?.Requests ?? 0L;
            var characters = bucket?.Characters ?? 0L;
            var inputTokens = bucket?.EstimatedInputTokens ?? 0L;
            var outputTokens = bucket?.EstimatedOutputAudioTokens ?? 0L;
            var freeLimit = GetFreeTierCharacterLimit(tier);
            var cost = ComputeTierCostUsd(tier, characters, freeLimit, inputTokens, outputTokens);

            map[tier] = new GoogleCloudTierUsageSnapshot(
                tier,
                GetTierDisplayName(tier),
                requests,
                characters,
                freeLimit,
                inputTokens,
                outputTokens,
                cost);

            totalCost += cost;
        }

        return new GoogleCloudUsageSnapshot(
            current.MonthKey,
            current.CacheSavedRequests,
            current.CacheSavedCharacters,
            map,
            totalCost);
    }

    private static decimal ComputeTierCostUsd(
        GoogleCloudBillingTier tier,
        long characters,
        long freeLimit,
        long inputTokens,
        long outputAudioTokens)
    {
        return tier switch
        {
            GoogleCloudBillingTier.GeminiFlash =>
                ((inputTokens * 0.50m) + (outputAudioTokens * 10.00m)) / 1_000_000m,
            GoogleCloudBillingTier.GeminiPro =>
                ((inputTokens * 1.00m) + (outputAudioTokens * 20.00m)) / 1_000_000m,
            GoogleCloudBillingTier.Other => 0m,
            _ => Math.Max(0, characters - freeLimit) * GetPricePerMillionChars(tier) / 1_000_000m,
        };
    }

    private sealed class PersistedUsageState
    {
        public int Version { get; set; } = StateVersion;
        public string MonthKey { get; set; } = string.Empty;
        public long CacheSavedRequests { get; set; }
        public long CacheSavedCharacters { get; set; }
        public Dictionary<string, TierBucket> Tiers { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class TierBucket
    {
        public long Requests { get; set; }
        public long Characters { get; set; }
        public long EstimatedInputTokens { get; set; }
        public long EstimatedOutputAudioTokens { get; set; }
    }
}
