using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class AudioDiskCacheVariantTests
{
    [Fact]
    public void SlotZeroMatchesLegacyHashAndExtraSlotsAreDistinct()
    {
        var legacy = AudioDiskCache.ComputeCacheFileName("GoogleCloud", "en-US|voice", "A-O-E", AudioContainerFormat.Wav);
        var slot0 = AudioDiskCache.ComputeCacheFileName("GoogleCloud", "en-US|voice", "A-O-E", AudioContainerFormat.Wav, 0, "ignored");
        var slot1 = AudioDiskCache.ComputeCacheFileName("GoogleCloud", "en-US|voice", "A-O-E", AudioContainerFormat.Wav, 1, "tag1");
        var slot2 = AudioDiskCache.ComputeCacheFileName("GoogleCloud", "en-US|voice", "A-O-E", AudioContainerFormat.Wav, 2, "tag1");

        Assert.Equal(legacy, slot0);
        Assert.NotEqual(slot0, slot1);
        Assert.NotEqual(slot1, slot2);
    }

    [Fact]
    public async Task OrchestratorDeduplicatesNormalizedPhrasesAndRotatesPunctuationVariants()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "siren-var-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var provider = new RecordingProvider();
            var cache = new AudioDiskCache(tempDir);
            using var orchestrator = new TtsOrchestrator([provider], cache, new NoOpAudioPlayer());

            var dedupSettings = new SirenSettings
            {
                ActiveProvider = TtsProviderType.OpenAiCompatible,
                EnableDiskCache = true,
                CacheVariantsPerPhrase = 1,
            };

            await orchestrator.SynthesizeOrGetCachedAsync("AOE", dedupSettings);
            await orchestrator.SynthesizeOrGetCachedAsync("aoe", dedupSettings);
            Assert.Single(provider.Calls);
            Assert.Equal("A-O-E", provider.Calls[0]);

            provider.Calls.Clear();
            var variantSettings = new SirenSettings
            {
                ActiveProvider = TtsProviderType.OpenAiCompatible,
                EnableDiskCache = true,
                CacheVariantsPerPhrase = 3,
                BackgroundWarmExtraVariants = false,
                UsePunctuationInflectionVariants = true,
                VariantPunctuationSuffixes = [".", "!", "..."],
            };

            var p1 = await orchestrator.SynthesizeOrGetCachedAsync("dodge KB!", variantSettings);
            var p2 = await orchestrator.SynthesizeOrGetCachedAsync("dodge KB!", variantSettings);
            var p3 = await orchestrator.SynthesizeOrGetCachedAsync("dodge KB!", variantSettings);
            var p4 = await orchestrator.SynthesizeOrGetCachedAsync("dodge KB!", variantSettings);

            Assert.Equal(3, provider.Calls.Count);
            Assert.Equal("dodge knockback!", provider.Calls[0]);
            Assert.Equal("dodge knockback.", provider.Calls[1]);
            Assert.Equal("dodge knockback!", provider.Calls[2]);
            Assert.Equal(p1.Data, p4.Data);
            Assert.NotEqual(p1.Data, p2.Data);
            Assert.NotEqual(p2.Data, p3.Data);

            // Re-roll deletes only the last spoken slot (slot 0 here after wrap) and re-synthesizes it.
            var rerolled = await orchestrator.RerollLastTakeAsync(variantSettings);
            Assert.NotNull(rerolled);
            Assert.Equal(4, provider.Calls.Count);
            Assert.NotEqual(p1.Data, rerolled!.Data);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class RecordingProvider : ITtsProvider
    {
        private int counter;
        public List<string> Calls { get; } = [];
        public TtsProviderType Type => TtsProviderType.OpenAiCompatible;
        public string DisplayName => "Recording";
        public string GetCacheKey(SirenSettings settings) => "test-voice";

        public Task<AudioPayload> SynthesizeAsync(string text, SirenSettings settings, CancellationToken ct)
        {
            Calls.Add(text);
            var id = Interlocked.Increment(ref counter);
            return Task.FromResult(new AudioPayload([(byte)id, 1, 2, 3], AudioContainerFormat.Mp3));
        }
    }

    private sealed class NoOpAudioPlayer : IAudioPlayer
    {
        public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices() => [];
        public Task PlayAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct) => Task.CompletedTask;
        public void StopAll() { }
        public void Dispose() { }
    }
}
