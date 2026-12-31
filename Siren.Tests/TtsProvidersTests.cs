using System.Net;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class TtsProvidersTests : IDisposable
{
    private readonly string cacheDir;

    public TtsProvidersTests()
    {
        cacheDir = Path.Combine(Path.GetTempPath(), $"siren-tts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheDir))
        {
            Directory.Delete(cacheDir, recursive: true);
        }
    }

    [Fact]
    public async Task OpenAiCompatibleProviderSendsExpectedRequestAndAuth()
    {
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);
        HttpRequestMessage? captured = null;
        string? capturedBody = null;

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            captured = req;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakeWav),
            };
        }));

        var provider = new OpenAiCompatibleTtsProvider(client);
        var settings = new SirenSettings
        {
            OpenAi = new OpenAiTtsConfig
            {
                BaseUrl = "http://127.0.0.1:8880/v1",
                ApiKey = "sk-test-secret",
                Model = "kokoro",
                Voice = "af_heart",
                Speed = 1.2f,
                ResponseFormat = "wav",
            },
        };

        var result = await provider.SynthesizeAsync("Tank buster", settings);
        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal("http://127.0.0.1:8880/v1/audio/speech", captured.RequestUri!.ToString());
        Assert.Equal("Bearer", captured.Headers.Authorization!.Scheme);
        Assert.Equal("sk-test-secret", captured.Headers.Authorization.Parameter);
        Assert.Contains("\"model\":\"kokoro\"", capturedBody);
        Assert.Contains("\"input\":\"Tank buster\"", capturedBody);
        Assert.Equal(AudioContainerFormat.Wav, result.Format);
        Assert.Equal(fakeWav, result.Data);
    }

    [Fact]
    public async Task VoicevoxProviderRunsQueryModifyAndSynthesis()
    {
        var calls = new List<string>();
        string? synthBody = null;
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            calls.Add($"{req.Method} {req.RequestUri!.PathAndQuery}");
            if (req.RequestUri.AbsolutePath.EndsWith("/audio_query", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"speedScale\":1.0,\"pitchScale\":0.0,\"intonationScale\":1.0,\"volumeScale\":1.0}", Encoding.UTF8, "application/json"),
                };
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/synthesis", StringComparison.Ordinal))
            {
                synthBody = await req.Content!.ReadAsStringAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(fakeWav),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"name\":\"Zundamon\",\"styles\":[{\"id\":3,\"name\":\"Normal\"}]}]", Encoding.UTF8, "application/json"),
            };
        }));

        var provider = new VoicevoxTtsProvider(client);
        var settings = new SirenSettings
        {
            Voicevox = new VoicevoxTtsConfig
            {
                BaseUrl = "http://127.0.0.1:50021",
                SpeakerId = 3,
                SpeedScale = 1.3f,
                PitchScale = 0.05f,
            },
        };

        var speakers = await provider.FetchSpeakersAsync(settings.Voicevox);
        Assert.Single(speakers);
        Assert.Equal(3, speakers[0].Styles[0].Id);

        var result = await provider.SynthesizeAsync("Flare", settings);
        Assert.Equal(AudioContainerFormat.Wav, result.Format);
        Assert.Contains("POST /audio_query?text=Flare&speaker=3", calls);
        Assert.Contains("POST /synthesis?speaker=3", calls);
        Assert.Contains("1.3", synthBody);
    }

    [Fact]
    public async Task GoogleCloudProviderPassesApiKeyViaHeaderNeverQuery()
    {
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);
        HttpRequestMessage? captured = null;

        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            captured = req;
            var json = JsonSerializer.Serialize(new { audioContent = Convert.ToBase64String(fakeWav) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }));

        var provider = new GoogleCloudTtsProvider(client);
        var settings = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig { ApiKey = "gcp-secret-key" },
        };

        var result = await provider.SynthesizeAsync("Spread", settings);
        Assert.NotNull(captured);
        Assert.Equal(string.Empty, captured.RequestUri!.Query);
        Assert.Equal("gcp-secret-key", captured.Headers.GetValues("X-Goog-Api-Key").Single());
        Assert.Equal(AudioContainerFormat.Wav, result.Format);
        Assert.Equal(fakeWav, result.Data);
    }

    [Fact]
    public async Task AmazonPollyProviderSignsRequestAndWrapsPcmAsWav()
    {
        HttpRequestMessage? captured = null;
        var rawPcm = new byte[64];

        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(rawPcm),
            });
        }));

        var provider = new AmazonPollyTtsProvider(client, () => new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var settings = new SirenSettings
        {
            AmazonPolly = new AmazonPollyTtsConfig
            {
                Region = "us-west-2",
                AccessKeyId = "AKIA1234",
                SecretAccessKey = "SECRET1234",
                VoiceId = "Matthew",
                OutputFormat = "pcm",
                SampleRate = 16000,
            },
        };

        var result = await provider.SynthesizeAsync("Stack", settings);
        Assert.NotNull(captured);
        Assert.Equal("https://polly.us-west-2.amazonaws.com/v1/speech", captured.RequestUri!.ToString());
        Assert.StartsWith("AWS4-HMAC-SHA256", captured.Headers.GetValues("Authorization").Single());
        Assert.Equal(AudioContainerFormat.Wav, result.Format);

        var parsed = WavParser.Parse(result.Data);
        Assert.Equal(16000, parsed.SampleRate);
        Assert.Equal(rawPcm.Length, parsed.DataLength);
    }

    [Fact]
    public async Task AzureSpeechProviderEscapesXmlInSsml()
    {
        string? capturedBody = null;
        HttpRequestMessage? captured = null;
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            captured = req;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakeWav),
            };
        }));

        var provider = new AzureSpeechTtsProvider(client);
        var settings = new SirenSettings
        {
            AzureSpeech = new AzureSpeechTtsConfig
            {
                Region = "eastus",
                SubscriptionKey = "azure-secret-123",
            },
        };

        var result = await provider.SynthesizeAsync("Fire <script>&\"test\"", settings);
        Assert.NotNull(captured);
        Assert.Equal("azure-secret-123", captured.Headers.GetValues("Ocp-Apim-Subscription-Key").Single());
        Assert.Contains("&lt;script&gt;&amp;&quot;test&quot;", capturedBody);
        Assert.DoesNotContain("<script>", capturedBody);
        Assert.Equal(AudioContainerFormat.Wav, result.Format);
    }

    [Fact]
    public async Task ElevenLabsProviderHandlesPcmWrappedAsWav()
    {
        HttpRequestMessage? captured = null;
        var rawPcm = new byte[48];

        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(rawPcm),
            });
        }));

        var provider = new ElevenLabsTtsProvider(client);
        var settings = new SirenSettings
        {
            ElevenLabs = new ElevenLabsTtsConfig
            {
                ApiKey = "xi-secret-key",
                VoiceId = "21m00Tcm4TlvDq8ikWAM",
                OutputFormat = "pcm_24000",
            },
        };

        var result = await provider.SynthesizeAsync("Raidwide", settings);
        Assert.NotNull(captured);
        Assert.Equal("xi-secret-key", captured.Headers.GetValues("xi-api-key").Single());
        Assert.Contains("output_format=pcm_24000", captured.RequestUri!.Query);
        Assert.Equal(AudioContainerFormat.Wav, result.Format);
        Assert.Equal(24000, WavParser.Parse(result.Data).SampleRate);
    }

    [Fact]
    public async Task OrchestratorDeduplicatesConcurrentInFlightRequestsAndCachesToDisk()
    {
        var callCount = 0;
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);

        using var client = new HttpClient(new StubHandler(async (_, ct) =>
        {
            Interlocked.Increment(ref callCount);
            await Task.Delay(50, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakeWav),
            };
        }));

        var cache = new AudioDiskCache(cacheDir);
        using var player = new FakeAudioPlayer();
        var orchestrator = new TtsOrchestrator([new OpenAiCompatibleTtsProvider(client)], cache, player);
        var settings = new SirenSettings();

        await Task.WhenAll(
            orchestrator.SpeakAsync("Shared Cast", settings),
            orchestrator.SpeakAsync("Shared Cast", settings),
            orchestrator.SpeakAsync("Shared Cast", settings));

        Assert.Equal(1, callCount);
        Assert.Equal(3, player.PlayCount);

        // Next call hits disk cache directly.
        await orchestrator.SpeakAsync("Shared Cast", settings);
        Assert.Equal(1, callCount);
        Assert.Equal(4, player.PlayCount);
    }

    [Fact]
    public async Task Adversarial_EnforcesHttpsBlocksFileUrlsOversizedBodiesAndRedactsSecrets()
    {
        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("big", StringComparison.Ordinal))
            {
                var huge = new byte[HttpResponseHelper.MaxAudioResponseBytes + 1];
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(huge),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("Invalid key: super-secret-value-999"),
            });
        }));

        var provider = new OpenAiCompatibleTtsProvider(client);

        // Remote plaintext HTTP blocked by default
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.SynthesizeAsync("hi", new SirenSettings
            {
                OpenAi = new OpenAiTtsConfig { BaseUrl = "http://evil.example.com/v1" },
            }));

        // file:// blocked
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.SynthesizeAsync("hi", new SirenSettings
            {
                OpenAi = new OpenAiTtsConfig { BaseUrl = "file:///etc/passwd" },
            }));

        // Oversized response rejected
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            provider.SynthesizeAsync("hi", new SirenSettings
            {
                OpenAi = new OpenAiTtsConfig { BaseUrl = "https://tts.example.com/big" },
            }));

        // Secret redacted from HTTP error message
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.SynthesizeAsync("hi", new SirenSettings
            {
                OpenAi = new OpenAiTtsConfig
                {
                    BaseUrl = "https://tts.example.com/v1",
                    ApiKey = "super-secret-value-999",
                },
            }));

        Assert.DoesNotContain("super-secret-value-999", ex.Message);
        Assert.Contains("[REDACTED]", ex.Message);
    }

    [Fact]
    public async Task ExtractReadableErrorDetail_ParsesProviderFormatsAndRedactsSecrets()
    {
        const string googleErrorJson = """
            {
              "error": {
                "code": 400,
                "message": "API key not valid. Please pass a valid API key. key=gcp-bad-key-123",
                "status": "INVALID_ARGUMENT"
              }
            }
            """;

        using var client = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(googleErrorJson, Encoding.UTF8, "application/json"),
            })));

        var googleProvider = new GoogleCloudTtsProvider(client);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            googleProvider.SynthesizeAsync("Test", new SirenSettings
            {
                GoogleCloud = new GoogleCloudTtsConfig { ApiKey = "gcp-bad-key-123" },
            }));

        Assert.Contains("API key not valid. Please pass a valid API key.", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("{", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("gcp-bad-key-123", ex.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", ex.Message, StringComparison.Ordinal);

        Assert.Equal("Quota exceeded", HttpResponseHelper.ExtractReadableErrorDetail("{\"detail\":{\"message\":\"Quota exceeded\"}}"));
        Assert.Equal("Voice missing", HttpResponseHelper.ExtractReadableErrorDetail("{\"detail\":\"Voice missing\"}"));
        Assert.Equal("Polly failed", HttpResponseHelper.ExtractReadableErrorDetail("{\"message\":\"Polly failed\"}"));
        Assert.Equal("Cap Polly failed", HttpResponseHelper.ExtractReadableErrorDetail("{\"Message\":\"Cap Polly failed\"}"));
        Assert.Equal("plain text error", HttpResponseHelper.ExtractReadableErrorDetail("plain text error"));
        Assert.Equal("{truncated", HttpResponseHelper.ExtractReadableErrorDetail("{truncated"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class FakeAudioPlayer : IAudioPlayer
    {
        public int PlayCount;

        public Task PlayAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct = default)
        {
            Interlocked.Increment(ref PlayCount);
            return Task.CompletedTask;
        }

        public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices() => [new(-1, "Fake")];

        public void StopAll()
        {
        }

        public void Dispose()
        {
        }
    }
}
