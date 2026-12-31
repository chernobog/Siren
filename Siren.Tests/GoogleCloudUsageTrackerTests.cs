using System.Net;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class GoogleCloudUsageTrackerTests : IDisposable
{
    private readonly string tempDir;

    public GoogleCloudUsageTrackerTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"siren-usage-{Guid.NewGuid():N}");
        SafeFileHelper.CreatePrivateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ClassifyTier_MapsAllVoiceFamiliesAndSharedBuckets()
    {
        Assert.Equal(GoogleCloudBillingTier.StandardWaveNet, GoogleCloudUsageTracker.ClassifyTier("en-US-Standard-A"));
        Assert.Equal(GoogleCloudBillingTier.StandardWaveNet, GoogleCloudUsageTracker.ClassifyTier("en-US-Wavenet-D"));
        Assert.Equal(GoogleCloudBillingTier.Neural2Polyglot, GoogleCloudUsageTracker.ClassifyTier("en-US-Neural2-F"));
        Assert.Equal(GoogleCloudBillingTier.Neural2Polyglot, GoogleCloudUsageTracker.ClassifyTier("en-US-Polyglot-1"));
        Assert.Equal(GoogleCloudBillingTier.Neural2Polyglot, GoogleCloudUsageTracker.ClassifyTier("en-US-News-N"));
        Assert.Equal(GoogleCloudBillingTier.ChirpHd, GoogleCloudUsageTracker.ClassifyTier("en-US-Chirp3-HD-Erinome"));
        Assert.Equal(GoogleCloudBillingTier.ChirpHd, GoogleCloudUsageTracker.ClassifyTier("en-US-Chirp-HD-F"));
        Assert.Equal(GoogleCloudBillingTier.ChirpHd, GoogleCloudUsageTracker.ClassifyTier("en-US-Journey-O"));
        Assert.Equal(GoogleCloudBillingTier.Studio, GoogleCloudUsageTracker.ClassifyTier("en-US-Studio-O"));
        Assert.Equal(GoogleCloudBillingTier.GeminiFlash, GoogleCloudUsageTracker.ClassifyTier("Erinome", "gemini-2.5-flash-tts"));
        Assert.Equal(GoogleCloudBillingTier.GeminiFlash, GoogleCloudUsageTracker.ClassifyTier("Erinome", "gemini-2.5-flash-lite-preview-tts"));
        Assert.Equal(GoogleCloudBillingTier.GeminiPro, GoogleCloudUsageTracker.ClassifyTier("Erinome", "gemini-2.5-pro-tts"));
        Assert.Equal(GoogleCloudBillingTier.GeminiPro, GoogleCloudUsageTracker.ClassifyTier("Erinome", "gemini-3.1-flash-tts-preview"));
        Assert.Equal(GoogleCloudBillingTier.Other, GoogleCloudUsageTracker.ClassifyTier("en-US-Casual-K"));
        Assert.Equal(GoogleCloudBillingTier.Other, GoogleCloudUsageTracker.ClassifyTier("en-US-Unknown-X"));
    }

    [Fact]
    public void FreeTierProgressOverageCostAndRuneCounting_AreAccurate()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new GoogleCloudUsageTracker(tempDir, () => now);
        var wav = new AudioPayload(WavParser.WrapPcmAsWav(new byte[4800], 24000, 1, 16), AudioContainerFormat.Wav);

        // Standard + WaveNet share the 4M free character bucket; Japanese runes count as 1 char each.
        var standardSettings = new SirenSettings
        {
            ActiveProvider = TtsProviderType.GoogleCloud,
            GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "ja-JP-Standard-A" },
        };
        var wavenetSettings = new SirenSettings
        {
            ActiveProvider = TtsProviderType.GoogleCloud,
            GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "en-US-Wavenet-D" },
        };

        // 5 Japanese runes (UTF-8 is 15 bytes, but Google bills 5 characters).
        tracker.OnSynthesisCompleted(TtsProviderType.GoogleCloud, "タンクバスタ"[..5], standardSettings, wav);
        tracker.OnSynthesisCompleted(TtsProviderType.GoogleCloud, new string('a', 1_000_000), wavenetSettings, wav);
        tracker.OnSynthesisCompleted(TtsProviderType.GoogleCloud, new string('b', 3_500_000), wavenetSettings, wav);

        var stdUsage = tracker.GetSnapshot().GetTier(GoogleCloudBillingTier.StandardWaveNet);
        Assert.Equal(3, stdUsage.Requests);
        Assert.Equal(4_500_005L, stdUsage.Characters);
        Assert.Equal(0L, stdUsage.RemainingFreeCharacters);
        Assert.Equal(500_005L, stdUsage.OverageCharacters);
        Assert.Equal(1.0f, stdUsage.FreeTierFraction);
        Assert.True(stdUsage.FreeTierPercent > 112.5);
        Assert.Equal(500_005m * 4m / 1_000_000m, stdUsage.EstimatedCostUsd);

        // Verify exact overage math for Neural2 ($16/1M), Chirp 3 HD ($30/1M), and Studio ($160/1M).
        tracker.OnSynthesisCompleted(
            TtsProviderType.GoogleCloud,
            new string('c', 1_250_000),
            new SirenSettings { GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "en-US-Neural2-F" } },
            wav);
        tracker.OnSynthesisCompleted(
            TtsProviderType.GoogleCloud,
            new string('d', 1_100_000),
            new SirenSettings { GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "en-US-Chirp3-HD-Erinome" } },
            wav);
        tracker.OnSynthesisCompleted(
            TtsProviderType.GoogleCloud,
            new string('e', 1_050_000),
            new SirenSettings { GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "en-US-Studio-O" } },
            wav);

        var snap = tracker.GetSnapshot();
        Assert.Equal(4.00m, snap.GetTier(GoogleCloudBillingTier.Neural2Polyglot).EstimatedCostUsd);
        Assert.Equal(3.00m, snap.GetTier(GoogleCloudBillingTier.ChirpHd).EstimatedCostUsd);
        Assert.Equal(8.00m, snap.GetTier(GoogleCloudBillingTier.Studio).EstimatedCostUsd);
        Assert.Equal(
            stdUsage.EstimatedCostUsd + 4.00m + 3.00m + 8.00m,
            snap.TotalEstimatedCostUsd);

        // Check remaining chars before hitting limit on a fresh tracker.
        using var fresh = new GoogleCloudUsageTracker(clock: () => now);
        fresh.OnSynthesisCompleted(
            TtsProviderType.GoogleCloud,
            new string('x', 250_000),
            new SirenSettings { GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "en-US-Chirp3-HD-Kore" } },
            wav);
        var chirpSnap = fresh.GetSnapshot().GetTier(GoogleCloudBillingTier.ChirpHd);
        Assert.Equal(750_000L, chirpSnap.RemainingFreeCharacters);
        Assert.Equal(0.25f, chirpSnap.FreeTierFraction, precision: 3);
        Assert.Equal(25.0, chirpSnap.FreeTierPercent, precision: 2);
        Assert.Equal(0m, chirpSnap.EstimatedCostUsd);
    }

    [Fact]
    public void GeminiTokenEstimation_UsesExactWavDurationAndMp3Fallback()
    {
        using var tracker = new GoogleCloudUsageTracker();
        // 24 kHz mono 16-bit PCM = 48,000 bytes/sec => 96,000 bytes = exactly 2.0 seconds => 50 audio tokens.
        var twoSecondWav = new AudioPayload(WavParser.WrapPcmAsWav(new byte[96_000], 24000, 1, 16), AudioContainerFormat.Wav);

        var flashSettings = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                VoiceName = "Erinome",
                ModelName = "gemini-2.5-flash-tts",
                StylePrompt = "Urgent!", // 7 chars
            },
        };
        // 13 text + 7 prompt = 20 chars => ceil(20 / 4.0) = 5 input tokens.
        tracker.OnSynthesisCompleted(TtsProviderType.GoogleCloud, "Tank buster!!", flashSettings, twoSecondWav);

        var flash = tracker.GetSnapshot().GetTier(GoogleCloudBillingTier.GeminiFlash);
        Assert.Equal(1, flash.Requests);
        Assert.Equal(5L, flash.EstimatedInputTokens);
        Assert.Equal(50L, flash.EstimatedOutputAudioTokens);
        Assert.Equal(((5m * 0.50m) + (50m * 10.00m)) / 1_000_000m, flash.EstimatedCostUsd);

        // MP3 fallback: 30 chars / 15.0 = 2.0 seconds => 50 audio tokens.
        var fakeMp3 = new AudioPayload([0xFF, 0xFB, 0x90, 0x00], AudioContainerFormat.Mp3);
        var proSettings = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                VoiceName = "Erinome",
                ModelName = "gemini-2.5-pro-tts",
            },
        };
        tracker.OnSynthesisCompleted(TtsProviderType.GoogleCloud, new string('z', 30), proSettings, fakeMp3);

        var pro = tracker.GetSnapshot().GetTier(GoogleCloudBillingTier.GeminiPro);
        Assert.Equal(8L, pro.EstimatedInputTokens);
        Assert.Equal(50L, pro.EstimatedOutputAudioTokens);
        Assert.Equal(((8m * 1.00m) + (50m * 20.00m)) / 1_000_000m, pro.EstimatedCostUsd);
    }

    [Fact]
    public async Task OrchestratorIntegration_CountsDedupedSynthesisOnceTracksCacheHitsAndIgnoresOtherProviders()
    {
        var googleCalls = 0;
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.Host.Contains("googleapis", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref googleCalls);
                await Task.Delay(35, ct);
                var json = JsonSerializer.Serialize(new { audioContent = Convert.ToBase64String(fakeWav) });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakeWav),
            };
        }));

        var cacheDir = Path.Combine(tempDir, "cache");
        var cache = new AudioDiskCache(cacheDir);
        using var player = new NoOpAudioPlayer();
        using var tracker = new GoogleCloudUsageTracker(tempDir);
        using var orchestrator = new TtsOrchestrator(
            [new GoogleCloudTtsProvider(client), new OpenAiCompatibleTtsProvider(client)],
            cache,
            player,
            tracker);

        var googleSettings = new SirenSettings
        {
            ActiveProvider = TtsProviderType.GoogleCloud,
            GoogleCloud = new GoogleCloudTtsConfig { ApiKey = "gcp-key", VoiceName = "en-US-Neural2-F" },
        };

        // 3 concurrent identical requests deduplicate to 1 synthesis call.
        await Task.WhenAll(
            orchestrator.SpeakAsync("Shared cast", googleSettings),
            orchestrator.SpeakAsync("Shared cast", googleSettings),
            orchestrator.SpeakAsync("Shared cast", googleSettings));

        Assert.Equal(1, googleCalls);

        // Next call hits disk cache: billable stays 1, cache-saved increments.
        await orchestrator.SpeakAsync("Shared cast", googleSettings);
        Assert.Equal(1, googleCalls);

        // Non-Google provider must be ignored.
        await orchestrator.SpeakAsync("OpenAI cast", new SirenSettings
        {
            ActiveProvider = TtsProviderType.OpenAiCompatible,
            OpenAi = new OpenAiTtsConfig { BaseUrl = "https://tts.example.com/v1" },
        });

        var snap = tracker.GetSnapshot();
        var neural2 = snap.GetTier(GoogleCloudBillingTier.Neural2Polyglot);
        Assert.Equal(1, neural2.Requests);
        Assert.Equal("Shared cast".Length, neural2.Characters);
        Assert.Equal(1, snap.CacheSavedRequests);
        Assert.Equal("Shared cast".Length, snap.CacheSavedCharacters);
    }

    [Fact]
    public void Persistence_MonthRolloverResetAndUnixPermissions()
    {
        var now = new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.Zero);
        var wav = new AudioPayload(WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16), AudioContainerFormat.Wav);
        var settings = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig { VoiceName = "en-US-Neural2-F" },
        };

        using (var writer = new GoogleCloudUsageTracker(tempDir, () => now))
        {
            writer.OnSynthesisCompleted(TtsProviderType.GoogleCloud, "Tank buster", settings, wav);
            writer.OnCacheHit(TtsProviderType.GoogleCloud, "Tank buster", settings);
        }

        var usagePath = Path.Combine(tempDir, "siren.usage.json");
        Assert.True(File.Exists(usagePath));
        var raw = File.ReadAllText(usagePath);
        // Ensure no spoken text or secrets are ever persisted.
        Assert.DoesNotContain("Tank buster", raw, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(usagePath);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }

        using (var reader = new GoogleCloudUsageTracker(tempDir, () => now))
        {
            var snap = reader.GetSnapshot();
            Assert.Equal("2026-12", snap.MonthKey);
            Assert.Equal(11L, snap.GetTier(GoogleCloudBillingTier.Neural2Polyglot).Characters);
            Assert.Equal(1L, snap.CacheSavedRequests);
            Assert.Equal(11L, snap.CacheSavedCharacters);

            // Manual reset clears current month immediately.
            reader.ResetCurrentMonth();
            var resetSnap = reader.GetSnapshot();
            Assert.Equal(0L, resetSnap.GetTier(GoogleCloudBillingTier.Neural2Polyglot).Characters);
            Assert.Equal(0L, resetSnap.CacheSavedRequests);

            reader.OnSynthesisCompleted(TtsProviderType.GoogleCloud, "Raidwide", settings, wav);
            Assert.Equal(8L, reader.GetSnapshot().GetTier(GoogleCloudBillingTier.Neural2Polyglot).Characters);

            // Crossing UTC month boundary resets counters automatically.
            now = new DateTimeOffset(2027, 1, 1, 0, 1, 0, TimeSpan.Zero);
            var rolled = reader.GetSnapshot();
            Assert.Equal("2027-01", rolled.MonthKey);
            Assert.Equal(0L, rolled.GetTier(GoogleCloudBillingTier.Neural2Polyglot).Characters);
        }
    }

    [Fact]
    public void Adversarial_RejectsSymlinksRecoversFromCorruptionOversizeAndClampsNegatives()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var usagePath = Path.Combine(tempDir, "siren.usage.json");

        // Dangling symlink rejected explicitly.
        File.CreateSymbolicLink(usagePath, Path.Combine(tempDir, "missing-target"));
        Assert.Throws<UnauthorizedAccessException>(() => new GoogleCloudUsageTracker(tempDir, () => now));
        File.Delete(usagePath);

        // Corrupt JSON recovers cleanly.
        File.WriteAllText(usagePath, "{not-valid-json");
        using (var recovered = new GoogleCloudUsageTracker(tempDir, () => now))
        {
            Assert.Equal(0L, recovered.GetSnapshot().GetTier(GoogleCloudBillingTier.Neural2Polyglot).Characters);
        }

        // Oversized file recovers cleanly.
        File.WriteAllText(usagePath, new string('x', GoogleCloudUsageTracker.MaxUsageFileBytes + 10));
        using (var recoveredOversize = new GoogleCloudUsageTracker(tempDir, () => now))
        {
            Assert.Equal(0L, recoveredOversize.GetSnapshot().GetTier(GoogleCloudBillingTier.Neural2Polyglot).Characters);
        }

        // Negative persisted counters are clamped to 0.
        File.WriteAllText(
            usagePath,
            """
            {"Version":1,"MonthKey":"2026-12","CacheSavedRequests":-5,"CacheSavedCharacters":-100,"Tiers":{"Neural2Polyglot":{"Requests":-2,"Characters":-500,"EstimatedInputTokens":-10,"EstimatedOutputAudioTokens":-20}}}
            """);
        using (var clamped = new GoogleCloudUsageTracker(tempDir, () => now))
        {
            var snap = clamped.GetSnapshot();
            Assert.Equal(0L, snap.CacheSavedRequests);
            Assert.Equal(0L, snap.CacheSavedCharacters);
            var neural2 = snap.GetTier(GoogleCloudBillingTier.Neural2Polyglot);
            Assert.Equal(0L, neural2.Requests);
            Assert.Equal(0L, neural2.Characters);
            Assert.Equal(0L, neural2.EstimatedInputTokens);
            Assert.Equal(0L, neural2.EstimatedOutputAudioTokens);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class NoOpAudioPlayer : IAudioPlayer
    {
        public Task PlayAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct = default) => Task.CompletedTask;

        public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices() => [];

        public void StopAll()
        {
        }

        public void Dispose()
        {
        }
    }
}
