using System.Net;
using System.Security.Cryptography;
using System.Text;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;
using Siren.Core.Tracking;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class SecurityHardeningTests : IDisposable
{
    private readonly string tempDir;

    public SecurityHardeningTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"siren-sec-{Guid.NewGuid():N}");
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
    public void SecretStore_RoundTripsSets0600PermissionsAndWithoutSecretsClearsAllFields()
    {
        var protector = new XorTestProtector();
        var store = new SecretStore(tempDir, protector);
        var settings = new SirenSettings
        {
            OpenAi = new OpenAiTtsConfig { ApiKey = "k-openai" },
            GoogleCloud = new GoogleCloudTtsConfig { ApiKey = "k-google", BearerToken = "t-google" },
            AmazonPolly = new AmazonPollyTtsConfig { AccessKeyId = "ak-polly", SecretAccessKey = "sk-polly", SessionToken = "st-polly" },
            AzureSpeech = new AzureSpeechTtsConfig { SubscriptionKey = "k-azure" },
            ElevenLabs = new ElevenLabsTtsConfig { ApiKey = "k-eleven" },
            CactbotBridge = new CactbotBridgeConfig { AuthToken = "tok-cactbot" },
        };

        store.Save(SirenSecrets.ExtractFrom(settings));

        var secretPath = Path.Combine(tempDir, "siren.secrets.json");
        Assert.True(File.Exists(secretPath));
        var rawContent = File.ReadAllText(secretPath);
        Assert.DoesNotContain("k-openai", rawContent, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-polly", rawContent, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-cactbot", rawContent, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(secretPath);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }

        var loaded = store.Load();
        Assert.Equal("k-openai", loaded.OpenAiApiKey);
        Assert.Equal("k-google", loaded.GoogleCloudApiKey);
        Assert.Equal("t-google", loaded.GoogleCloudBearerToken);
        Assert.Equal("ak-polly", loaded.AmazonPollyAccessKeyId);
        Assert.Equal("sk-polly", loaded.AmazonPollySecretAccessKey);
        Assert.Equal("st-polly", loaded.AmazonPollySessionToken);
        Assert.Equal("k-azure", loaded.AzureSpeechSubscriptionKey);
        Assert.Equal("k-eleven", loaded.ElevenLabsApiKey);
        Assert.Equal("tok-cactbot", loaded.CactbotBridgeAuthToken);

        var scrubbed = settings.WithoutSecrets();
        Assert.False(SirenSecrets.ExtractFrom(scrubbed).HasAnySecret());
        Assert.Equal(string.Empty, scrubbed.CactbotBridge.AuthToken);
        // Original settings remain intact in memory.
        Assert.Equal("k-openai", settings.OpenAi.ApiKey);
        Assert.Equal("tok-cactbot", settings.CactbotBridge.AuthToken);
    }

    [Fact]
    public void SecretStore_FailsClosedOnTamperedSchemeAndSymlinks()
    {
        var store = new SecretStore(tempDir, new XorTestProtector());
        var secretPath = Path.Combine(tempDir, "siren.secrets.json");

        // Wrong scheme fails closed.
        File.WriteAllText(secretPath, "{\"Version\":1,\"Scheme\":\"other\",\"Payload\":\"AAAA\"}");
        Assert.Throws<InvalidDataException>(() => store.Load());

        // Invalid base64 fails closed.
        File.WriteAllText(secretPath, "{\"Version\":1,\"Scheme\":\"test-xor-v1\",\"Payload\":\"%%%invalid%%%\"}");
        Assert.Throws<InvalidDataException>(() => store.Load());

        File.Delete(secretPath);

        // Dangling symlink refused on Save and Load.
        var missingTarget = Path.Combine(tempDir, "nonexistent-target");
        File.CreateSymbolicLink(secretPath, missingTarget);
        Assert.Throws<UnauthorizedAccessException>(() => store.Load());
        Assert.Throws<UnauthorizedAccessException>(() => store.Save(new SirenSecrets { OpenAiApiKey = "secret" }));
    }

    [Fact]
    public void SafeHttpClientFactory_DisablesRedirectsAndCookies()
    {
        using var handler = SafeHttpClientFactory.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
    }

    [Fact]
    public async Task HttpResponseHelper_RejectsRedirectsExplicitly()
    {
        using var redirect = new HttpResponseMessage(HttpStatusCode.Found);
        redirect.Headers.Location = new Uri("https://evil.example.com/steal");

        var exAudio = await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpResponseHelper.ReadAudioBytesAsync(redirect, "TestProvider", CancellationToken.None));
        Assert.Contains("redirect", exAudio.Message, StringComparison.OrdinalIgnoreCase);

        var exJson = await Assert.ThrowsAsync<HttpRequestException>(() =>
            HttpResponseHelper.ReadJsonStringAsync(redirect, "TestProvider", CancellationToken.None));
        Assert.Contains("redirect", exJson.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TokenBucketRateLimiter_AllowsBurstThrottlesAndRefills()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var limiter = new TokenBucketRateLimiter(capacity: 3, refillPerSecond: 1.0, clock: () => now);

        Assert.True(limiter.TryAcquire());
        Assert.True(limiter.TryAcquire());
        Assert.True(limiter.TryAcquire());
        Assert.False(limiter.TryAcquire());

        now = now.AddSeconds(1);
        Assert.True(limiter.TryAcquire());
        Assert.False(limiter.TryAcquire());
    }

    [Fact]
    public void SafeFileHelper_RejectsUncPathsAndDanglingSymlinks()
    {
        Assert.Throws<UnauthorizedAccessException>(() => SafeFileHelper.EnsureNotUncPath(@"\\evil-server\share\dict.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => SafeFileHelper.EnsureNotUncPath("//evil-server/share/dict.txt"));
        Assert.Throws<ArgumentException>(() => SafeFileHelper.EnsureNotUncPath("dir\0file.txt"));

        var dangling = Path.Combine(tempDir, "dangling-link");
        File.CreateSymbolicLink(dangling, Path.Combine(tempDir, "does-not-exist"));
        Assert.Throws<UnauthorizedAccessException>(() => SafeFileHelper.EnsureNotSymlink(dangling));
        Assert.Throws<UnauthorizedAccessException>(() => SafeFileHelper.EnsureDirectoryNotSymlink(dangling));
    }

    [Fact]
    public void TextSanitizer_ValidatesHeadersLengthsAndRedactsEncodedSecrets()
    {
        Assert.Throws<ArgumentException>(() => TextSanitizer.ValidateHeaderSecret("abc\r\nX-Evil: 1", "API Key"));
        Assert.Throws<ArgumentException>(() => TextSanitizer.ValidateHeaderSecret("abc\0def", "API Key"));
        Assert.Throws<ArgumentException>(() => TextSanitizer.ValidateSafeIdentifier(new string('a', 129), "Region"));

        var secret = "sk+abc/123=xyz";
        var encoded = Uri.EscapeDataString(secret);
        var sanitized = TextSanitizer.SanitizeError($"Failed with {secret} and {encoded}", $"  {secret}  ");

        Assert.DoesNotContain(secret, sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain(encoded, sanitized, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TtsOrchestrator_EnforcesLengthLimitConcurrencyAndCancelsOnDispose()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentConcurrent = 0;
        var maxConcurrent = 0;

        var provider = new ControlledProvider(async (text, ct) =>
        {
            if (text == "cancel-me")
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }
            }

            var active = Interlocked.Increment(ref currentConcurrent);
            int observed;
            do
            {
                observed = maxConcurrent;
                if (active <= observed)
                {
                    break;
                }
            }
            while (Interlocked.CompareExchange(ref maxConcurrent, active, observed) != observed);

            await Task.Delay(40, ct);
            Interlocked.Decrement(ref currentConcurrent);
            return new AudioPayload(WavParser.WrapPcmAsWav(new byte[32], 16000, 1, 16), AudioContainerFormat.Wav);
        });

        var cache = new AudioDiskCache(Path.Combine(tempDir, "cache"));
        using var orchestrator = new TtsOrchestrator([provider], cache, new NoOpAudioPlayer());
        var settings = new SirenSettings { EnableDiskCache = false };

        // Oversized text rejected.
        var tooLong = new string('a', TextSanitizer.MaxTtsTextLength + 1);
        await Assert.ThrowsAsync<ArgumentException>(() => orchestrator.SynthesizeOrGetCachedAsync(tooLong, settings));

        // Concurrency capped at MaxConcurrentSyntheses (8).
        var burstTasks = Enumerable.Range(0, 14)
            .Select(i => orchestrator.SynthesizeOrGetCachedAsync($"Cast {i}", settings))
            .ToArray();
        await Task.WhenAll(burstTasks);
        Assert.True(maxConcurrent <= TtsOrchestrator.MaxConcurrentSyntheses, $"Observed {maxConcurrent} concurrent syntheses");

        // Dispose cancels in-flight HTTP call immediately.
        var pending = orchestrator.SynthesizeOrGetCachedAsync("cancel-me", settings);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        orchestrator.Dispose();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public void DictionaryImporter_RejectsUncPathsAndExcessiveRuleCount()
    {
        Assert.Throws<UnauthorizedAccessException>(() => UltraScouterDictionaryImporter.ImportFromFile(@"\\attacker\share\TTSDictionary.txt"));

        var sb = new StringBuilder();
        for (var i = 0; i < UltraScouterDictionaryImporter.MaxImportedRules + 1; i++)
        {
            sb.Append("Skill").Append(i).Append('\t').Append("Out").Append(i).Append('\n');
        }

        Assert.Throws<InvalidDataException>(() => UltraScouterDictionaryImporter.ParseContent(sb.ToString()));
    }

    [Fact]
    public async Task AudioDiskCache_EvictsCorruptWavAndReturnsCacheMiss()
    {
        var cacheDir = Path.Combine(tempDir, "audio-cache");
        var cache = new AudioDiskCache(cacheDir);
        cache.Store("OpenAi", "voice1", "Flare", new AudioPayload([1, 2, 3, 4, 5], AudioContainerFormat.Wav), maxMegabytes: 10);

        var fileName = AudioDiskCache.ComputeCacheFileName("OpenAi", "voice1", "Flare", AudioContainerFormat.Wav);
        var fullPath = Path.Combine(cacheDir, fileName);
        Assert.True(File.Exists(fullPath));

        var result = await cache.TryGetAsync("OpenAi", "voice1", "Flare");
        Assert.Null(result);
        Assert.False(File.Exists(fullPath));
    }

    [Fact]
    public async Task AzureAndGoogleProviders_RejectInjectedFormatAndMalformedBase64()
    {
        using var client = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"audioContent\":\"!!!not-base64!!!\"}", Encoding.UTF8, "application/json"),
            })));

        var azure = new AzureSpeechTtsProvider(client);
        await Assert.ThrowsAsync<ArgumentException>(() => azure.SynthesizeAsync("Hi", new SirenSettings
        {
            AzureSpeech = new AzureSpeechTtsConfig
            {
                Region = "eastus",
                SubscriptionKey = "valid-key",
                OutputFormat = "riff-24khz\r\nX-Inject: evil",
            },
        }));

        var google = new GoogleCloudTtsProvider(client);
        await Assert.ThrowsAsync<InvalidDataException>(() => google.SynthesizeAsync("Hi", new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig { ApiKey = "valid-google-key" },
        }));
    }

    private sealed class XorTestProtector : ISecretProtector
    {
        public string SchemeId => "test-xor-v1";

        public byte[] Protect(ReadOnlySpan<byte> plaintext)
        {
            var output = plaintext.ToArray();
            for (var i = 0; i < output.Length; i++)
            {
                output[i] ^= 0x5A;
            }

            return output;
        }

        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => Protect(ciphertext);
    }

    private sealed class ControlledProvider(Func<string, CancellationToken, Task<AudioPayload>> handler) : ITtsProvider
    {
        public TtsProviderType Type => TtsProviderType.OpenAiCompatible;

        public string GetCacheKey(SirenSettings settings) => "controlled";

        public Task<AudioPayload> SynthesizeAsync(string text, SirenSettings settings, CancellationToken ct = default)
            => handler(text, ct);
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

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }
}
