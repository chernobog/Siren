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
        string? capturedBody = null;
        var rawPcm = new byte[48];

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            captured = req;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(rawPcm),
            };
        }));

        var provider = new ElevenLabsTtsProvider(client);
        var settings = new SirenSettings
        {
            ElevenLabs = new ElevenLabsTtsConfig
            {
                ApiKey = "xi-secret-key",
                VoiceId = "testVoiceId1234567890",
                OutputFormat = "pcm_24000",
            },
        };

        var result = await provider.SynthesizeAsync("Raidwide", settings);
        Assert.NotNull(captured);
        Assert.Equal("xi-secret-key", captured.Headers.GetValues("xi-api-key").Single());
        Assert.Contains("output_format=pcm_24000", captured.RequestUri!.Query);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"model_id\":\"eleven_flash_v2_5\"", capturedBody);
        Assert.Equal(AudioContainerFormat.Wav, result.Format);
        Assert.Equal(24000, WavParser.Parse(result.Data).SampleRate);
    }

    [Fact]
    public async Task ElevenLabsDefaultsUseFlashV25AndRequireExplicitVoiceId()
    {
        var cfg = new ElevenLabsTtsConfig();
        Assert.Equal("eleven_flash_v2_5", cfg.ModelId);
        Assert.Equal(string.Empty, cfg.VoiceId);

        using var client = new HttpClient(new StubHandler((_, _) =>
            throw new InvalidOperationException("HTTP call must not be made without a Voice ID.")));

        var provider = new ElevenLabsTtsProvider(client);
        var settings = new SirenSettings
        {
            ElevenLabs = new ElevenLabsTtsConfig
            {
                ApiKey = "xi-secret-key",
                VoiceId = "   ",
            },
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.SynthesizeAsync("Raidwide", settings));
        Assert.Contains("Voice ID", ex.Message);
    }

    [Fact]
    public async Task ElevenLabsBlankModelIdFallsBackToFlashV25()
    {
        string? capturedBody = null;
        var rawPcm = new byte[48];

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(rawPcm),
            };
        }));

        var provider = new ElevenLabsTtsProvider(client);
        var settings = new SirenSettings
        {
            ElevenLabs = new ElevenLabsTtsConfig
            {
                ApiKey = "xi-secret-key",
                VoiceId = "testVoiceId1234567890",
                ModelId = "   ",
                OutputFormat = "pcm_24000",
            },
        };

        await provider.SynthesizeAsync("Tankbuster", settings);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"model_id\":\"eleven_flash_v2_5\"", capturedBody);
        Assert.Contains("eleven_flash_v2_5", provider.GetCacheKey(settings));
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

    [Fact]
    public async Task GoogleCloudProviderFetchVoices_UsesApiKeyHeaderAndParsesLanguagesAndVoices()
    {
        const string voicesJson = """
            {
              "voices": [
                { "languageCodes": ["en-US"], "name": "Erinome", "ssmlGender": "FEMALE", "naturalSampleRateHertz": 24000 },
                { "languageCodes": ["ja-JP", "ja-jp"], "name": "ja-JP-Wavenet-A", "ssmlGender": "FEMALE", "naturalSampleRateHertz": 24000 },
                { "languageCodes": ["en-US", "en-GB"], "name": "en-US-Standard-B", "ssmlGender": "MALE", "naturalSampleRateHertz": 24000 },
                { "languageCodes": ["en-US"], "name": "en-US-Neural2-F", "ssmlGender": "FEMALE", "naturalSampleRateHertz": 24000 },
                { "languageCodes": ["en-US"], "name": "en-us-neural2-f", "ssmlGender": "FEMALE", "naturalSampleRateHertz": 24000 },
                { "languageCodes": ["fr-FR"], "name": "fr-FR-Chirp3-HD-Aoede", "ssmlGender": "NEUTRAL", "naturalSampleRateHertz": 24000 },
                { "languageCodes": ["de-DE"], "name": "de-DE-Standard-A", "ssmlGender": "SSML_VOICE_GENDER_UNSPECIFIED", "naturalSampleRateHertz": 24000 },
                { "languageCodes": [], "name": "ignored-no-lang", "ssmlGender": "FEMALE", "naturalSampleRateHertz": 24000 },
                "not-an-object"
              ]
            }
            """;

        HttpRequestMessage? captured = null;
        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(voicesJson, Encoding.UTF8, "application/json"),
            });
        }));

        var provider = new GoogleCloudTtsProvider(client);
        var voices = await provider.FetchVoicesAsync(new GoogleCloudTtsConfig { ApiKey = "gcp-voices-key" });

        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Get, captured.Method);
        Assert.Equal("https://texttospeech.googleapis.com/v1/voices", captured.RequestUri!.ToString());
        Assert.Equal(string.Empty, captured.RequestUri.Query);
        Assert.Equal("gcp-voices-key", captured.Headers.GetValues("X-Goog-Api-Key").Single());

        Assert.Equal(6, voices.Count);
        Assert.Equal("de-DE-Standard-A", voices[0].Name);
        Assert.Equal("en-US-Neural2-F", voices[1].Name);
        Assert.Equal("en-US-Standard-B", voices[2].Name);
        Assert.Equal("fr-FR-Chirp3-HD-Aoede", voices[3].Name);
        Assert.Equal("ja-JP-Wavenet-A", voices[4].Name);
        Assert.Equal("Erinome", voices[5].Name);
        Assert.Single(voices[4].LanguageCodes);

        var languages = GoogleCloudTtsProvider.ExtractLanguageCodes(voices);
        Assert.Equal(["de-DE", "en-GB", "en-US", "fr-FR", "ja-JP"], languages);

        var enUsVoices = GoogleCloudTtsProvider.FilterVoicesByLanguage(voices, "en-US");
        Assert.Equal(3, enUsVoices.Count);

        var enUsFreeOnly = GoogleCloudTtsProvider.FilterVoicesByLanguage(voices, "en-US", freeTierOnly: true);
        Assert.Equal(2, enUsFreeOnly.Count);
        Assert.DoesNotContain(enUsFreeOnly, v => v.Name == "Erinome");

        var filteredFemale = GoogleCloudTtsProvider.FilterVoicesByLanguage(voices, "en-US", "neural2");
        Assert.Single(filteredFemale);
        Assert.Equal("en-US-Neural2-F", filteredFemale[0].Name);

        Assert.Equal("en-US-Neural2-F", GoogleCloudTtsProvider.SelectDefaultVoiceForLanguage(voices, "en-US")?.Name);
        Assert.Equal("fr-FR-Chirp3-HD-Aoede", GoogleCloudTtsProvider.SelectDefaultVoiceForLanguage(voices, "fr-FR")?.Name);
        Assert.Equal("ja-JP-Wavenet-A", GoogleCloudTtsProvider.SelectDefaultVoiceForLanguage(voices, "ja-JP")?.Name);
        Assert.Equal("de-DE-Standard-A", GoogleCloudTtsProvider.SelectDefaultVoiceForLanguage(voices, "de-DE")?.Name);
        Assert.Null(GoogleCloudTtsProvider.SelectDefaultVoiceForLanguage(voices, "es-ES"));

        Assert.Equal("en-US-Neural2-F (Female) - Neural2 | $16/1M (1M free)", GoogleCloudTtsProvider.FormatVoiceDisplayLabel(voices[1]));
        Assert.Equal("en-US-Standard-B (Male) - Standard | $4/1M (4M free)", GoogleCloudTtsProvider.FormatVoiceDisplayLabel(voices[2]));
        Assert.Equal("fr-FR-Chirp3-HD-Aoede (Neutral) - Chirp 3 HD | $30/1M (1M free)", GoogleCloudTtsProvider.FormatVoiceDisplayLabel(voices[3]));
        Assert.Equal("de-DE-Standard-A - Standard | $4/1M (4M free)", GoogleCloudTtsProvider.FormatVoiceDisplayLabel(voices[0]));
        Assert.Equal("Erinome (Female) - Gemini-TTS | Paid/token (no free tier)", GoogleCloudTtsProvider.FormatVoiceDisplayLabel(voices[5]));
    }

    [Fact]
    public void GoogleCloudProviderPricing_ClassifiesAllTiersAndFindsChirpEquivalent()
    {
        Assert.Equal("Standard", GoogleCloudTtsProvider.GetPricingInfo("en-US-Standard-A").Family);
        Assert.True(GoogleCloudTtsProvider.GetPricingInfo("en-US-Standard-A").HasFreeTier);
        Assert.Equal("WaveNet", GoogleCloudTtsProvider.GetPricingInfo("en-US-Wavenet-D").Family);
        Assert.Equal("Neural2", GoogleCloudTtsProvider.GetPricingInfo("en-US-Neural2-F").Family);
        Assert.Equal("Polyglot", GoogleCloudTtsProvider.GetPricingInfo("en-US-Polyglot-1").Family);
        Assert.Equal("Chirp 3: HD", GoogleCloudTtsProvider.GetPricingInfo("en-US-Chirp3-HD-Erinome").Family);
        Assert.Equal("Chirp HD", GoogleCloudTtsProvider.GetPricingInfo("en-US-Chirp-HD-F").Family);
        Assert.Equal("Chirp HD", GoogleCloudTtsProvider.GetPricingInfo("en-US-Journey-O").Family);
        Assert.Equal("Studio", GoogleCloudTtsProvider.GetPricingInfo("en-US-Studio-O").Family);
        Assert.Contains("$160", GoogleCloudTtsProvider.GetPricingInfo("en-US-Studio-O").ShortBadge, StringComparison.Ordinal);
        Assert.Equal("News", GoogleCloudTtsProvider.GetPricingInfo("en-US-News-N").Family);
        Assert.Equal("Casual", GoogleCloudTtsProvider.GetPricingInfo("en-US-Casual-K").Family);
        Assert.Equal("Other", GoogleCloudTtsProvider.GetPricingInfo("en-US-Mystery-Z").Family);
        Assert.False(GoogleCloudTtsProvider.GetPricingInfo("en-US-Mystery-Z").HasFreeTier);

        var flash = GoogleCloudTtsProvider.GetPricingInfo("Erinome", "gemini-2.5-flash-tts");
        Assert.Equal("Gemini-TTS", flash.Family);
        Assert.False(flash.HasFreeTier);
        Assert.Contains("$0.50", flash.Summary, StringComparison.Ordinal);
        Assert.Contains("$10.00", flash.Summary, StringComparison.Ordinal);

        var flashLite = GoogleCloudTtsProvider.GetPricingInfo("Erinome", "gemini-2.5-flash-lite-preview-tts");
        Assert.Contains("$0.50", flashLite.Summary, StringComparison.Ordinal);

        var pro = GoogleCloudTtsProvider.GetPricingInfo("Erinome", "gemini-2.5-pro-tts");
        Assert.Contains("$1.00", pro.Summary, StringComparison.Ordinal);
        Assert.Contains("$20.00", pro.Summary, StringComparison.Ordinal);

        var flash31 = GoogleCloudTtsProvider.GetPricingInfo("Erinome", "gemini-3.1-flash-tts-preview");
        Assert.Contains("$20.00", flash31.Summary, StringComparison.Ordinal);

        var custom = GoogleCloudTtsProvider.GetPricingInfo("Erinome", "gemini-custom-tts");
        Assert.Contains("Token-billed", custom.Summary, StringComparison.Ordinal);

        IReadOnlyList<GoogleCloudVoiceInfo> voices =
        [
            new("en-US-Chirp3-HD-Erinome", ["en-US"], "FEMALE", 24000),
            new("fr-FR-Chirp3-HD-Aoede", ["fr-FR"], "FEMALE", 24000),
            new("Erinome", ["en-US"], "FEMALE", 24000),
        ];

        Assert.Equal("en-US-Chirp3-HD-Erinome", GoogleCloudTtsProvider.FindFreeTierEquivalentVoice(voices, "en-US", "Erinome"));
        Assert.Null(GoogleCloudTtsProvider.FindFreeTierEquivalentVoice(voices, "de-DE", "Erinome"));
        Assert.Null(GoogleCloudTtsProvider.FindFreeTierEquivalentVoice(voices, "en-US", "en-US-Neural2-F"));
    }

    [Fact]
    public async Task GoogleCloudProviderSynthesize_SendsModelNameAndPromptOnlyForGeminiVoices()
    {
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);
        var capturedBodies = new List<string>();

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            capturedBodies.Add(await req.Content!.ReadAsStringAsync(ct));
            var json = JsonSerializer.Serialize(new { audioContent = Convert.ToBase64String(fakeWav) });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var provider = new GoogleCloudTtsProvider(client);

        var geminiDefault = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-key",
                LanguageCode = "en-US",
                VoiceName = "Erinome",
                ModelName = "   ",
                StylePrompt = "   ",
            },
        };
        await provider.SynthesizeAsync("Tank buster", geminiDefault);

        var geminiCustom = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-key",
                LanguageCode = "en-US",
                VoiceName = "Erinome",
                ModelName = "gemini-2.5-pro-tts",
                StylePrompt = "Urgent callout",
            },
        };
        await provider.SynthesizeAsync("Raidwide", geminiCustom);

        var neural2 = new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-key",
                LanguageCode = "en-US",
                VoiceName = "en-US-Neural2-F",
                ModelName = "gemini-2.5-pro-tts",
                StylePrompt = "Should not be sent",
            },
        };
        await provider.SynthesizeAsync("Spread", neural2);

        using var defaultDoc = JsonDocument.Parse(capturedBodies[0]);
        Assert.Equal("gemini-2.5-flash-tts", defaultDoc.RootElement.GetProperty("voice").GetProperty("modelName").GetString());
        Assert.False(defaultDoc.RootElement.GetProperty("input").TryGetProperty("prompt", out _));

        using var customDoc = JsonDocument.Parse(capturedBodies[1]);
        Assert.Equal("gemini-2.5-pro-tts", customDoc.RootElement.GetProperty("voice").GetProperty("modelName").GetString());
        Assert.Equal("Urgent callout", customDoc.RootElement.GetProperty("input").GetProperty("prompt").GetString());

        using var neuralDoc = JsonDocument.Parse(capturedBodies[2]);
        Assert.False(neuralDoc.RootElement.GetProperty("voice").TryGetProperty("modelName", out _));
        Assert.False(neuralDoc.RootElement.GetProperty("input").TryGetProperty("prompt", out _));

        Assert.NotEqual(provider.GetCacheKey(geminiDefault), provider.GetCacheKey(geminiCustom));
        Assert.Contains("gemini-2.5-pro-tts", provider.GetCacheKey(geminiCustom), StringComparison.Ordinal);
        Assert.Contains("Urgent callout", provider.GetCacheKey(geminiCustom), StringComparison.Ordinal);
        Assert.DoesNotContain("gemini-2.5-pro-tts", provider.GetCacheKey(neural2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adversarial_GoogleCloudGemini_ValidatesModelNameAndSanitizesStylePrompt()
    {
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);
        string? capturedBody = null;

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            var json = JsonSerializer.Serialize(new { audioContent = Convert.ToBase64String(fakeWav) });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var provider = new GoogleCloudTtsProvider(client);

        foreach (var badModel in new[] { "gemini\r\nX-Inject: 1", "gemini 2.5", "models/gemini-2.5-flash-tts", new string('a', 129) })
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                provider.SynthesizeAsync("Hi", new SirenSettings
                {
                    GoogleCloud = new GoogleCloudTtsConfig
                    {
                        ApiKey = "gcp-key",
                        VoiceName = "Erinome",
                        ModelName = badModel,
                    },
                }));
        }

        var longPrompt = "\u202E" + new string('p', GoogleCloudTtsProvider.MaxStylePromptLength + 50) + "\u0007";
        await provider.SynthesizeAsync("Hi", new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-key",
                VoiceName = "Erinome",
                ModelName = "gemini-2.5-flash-tts",
                StylePrompt = longPrompt,
            },
        });

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody);
        var sentPrompt = doc.RootElement.GetProperty("input").GetProperty("prompt").GetString();
        Assert.NotNull(sentPrompt);
        Assert.Equal(GoogleCloudTtsProvider.MaxStylePromptLength, sentPrompt.Length);
        Assert.DoesNotContain("\u202E", sentPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0007", sentPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GoogleCloudProviderFetchVoices_UsesBearerTokenWhenConfigured()
    {
        HttpRequestMessage? captured = null;
        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"voices\":[]}", Encoding.UTF8, "application/json"),
            });
        }));

        var provider = new GoogleCloudTtsProvider(client);
        var voices = await provider.FetchVoicesAsync(new GoogleCloudTtsConfig
        {
            ApiKey = "ignored-api-key",
            BearerToken = "ya29.oauth-test-token",
        });

        Assert.Empty(voices);
        Assert.NotNull(captured);
        Assert.Equal("Bearer", captured.Headers.Authorization!.Scheme);
        Assert.Equal("ya29.oauth-test-token", captured.Headers.Authorization.Parameter);
        Assert.False(captured.Headers.Contains("X-Goog-Api-Key"));
    }

    [Fact]
    public async Task GoogleCloudProviderSynthesize_OmitsDefaultPitchAndSpeakingRateForChirpCompatibility()
    {
        var fakeWav = WavParser.WrapPcmAsWav(new byte[32], 24000, 1, 16);
        var capturedBodies = new List<string>();

        using var client = new HttpClient(new StubHandler(async (req, ct) =>
        {
            capturedBodies.Add(await req.Content!.ReadAsStringAsync(ct));
            var json = JsonSerializer.Serialize(new { audioContent = Convert.ToBase64String(fakeWav) });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var provider = new GoogleCloudTtsProvider(client);

        // Default rate/pitch and empty voice name omitted.
        await provider.SynthesizeAsync("Tank buster", new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-key",
                LanguageCode = "en-US",
                VoiceName = "   ",
                SpeakingRate = 1.0f,
                Pitch = 0.0f,
            },
        });

        // Non-default rate/pitch and voice name included.
        await provider.SynthesizeAsync("Raidwide", new SirenSettings
        {
            GoogleCloud = new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-key",
                LanguageCode = "en-US",
                VoiceName = "en-US-Neural2-F",
                SpeakingRate = 1.25f,
                Pitch = -2.0f,
            },
        });

        using var defaultDoc = JsonDocument.Parse(capturedBodies[0]);
        var defaultVoice = defaultDoc.RootElement.GetProperty("voice");
        var defaultAudio = defaultDoc.RootElement.GetProperty("audioConfig");
        Assert.False(defaultVoice.TryGetProperty("name", out _));
        Assert.False(defaultAudio.TryGetProperty("speakingRate", out _));
        Assert.False(defaultAudio.TryGetProperty("pitch", out _));

        using var customDoc = JsonDocument.Parse(capturedBodies[1]);
        var customVoice = customDoc.RootElement.GetProperty("voice");
        var customAudio = customDoc.RootElement.GetProperty("audioConfig");
        Assert.Equal("en-US-Neural2-F", customVoice.GetProperty("name").GetString());
        Assert.Equal(1.25, customAudio.GetProperty("speakingRate").GetDouble(), precision: 2);
        Assert.Equal(-2.0, customAudio.GetProperty("pitch").GetDouble(), precision: 2);
    }

    [Fact]
    public async Task Adversarial_GoogleCloudFetchVoices_SanitizesBidiRejectsRedirectsMalformedJsonCrlfAndRedactsSecrets()
    {
        var mode = "bidi";
        using var client = new HttpClient(new StubHandler((_, _) => mode switch
        {
            "bidi" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"voices\":[{\"languageCodes\":[\"en-\\u202EUS\\u0007\"],\"name\":\"en-US-\\u202ENeural2-F\\u0000\",\"ssmlGender\":\"FE\\u202EMALE\",\"naturalSampleRateHertz\":24000}]}",
                    Encoding.UTF8,
                    "application/json"),
            }),
            "redirect" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri("https://evil.example.com/voices") },
            }),
            "malformed" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"notVoices\":[]}", Encoding.UTF8, "application/json"),
            }),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent(
                    "{\"error\":{\"code\":403,\"message\":\"Denied for key=gcp-secret-api and token=ya29-secret-tok\"}}",
                    Encoding.UTF8,
                    "application/json"),
            }),
        }));

        var provider = new GoogleCloudTtsProvider(client);

        // Strips BiDi override and control characters from returned metadata.
        var sanitized = await provider.FetchVoicesAsync(new GoogleCloudTtsConfig { ApiKey = "ok-key" });
        Assert.Single(sanitized);
        Assert.Equal("en-US-Neural2-F", sanitized[0].Name);
        Assert.Equal("en-US", sanitized[0].LanguageCodes[0]);
        Assert.Equal("FEMALE", sanitized[0].SsmlGender);

        // Rejects HTTP 302 redirect.
        mode = "redirect";
        var redirectEx = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.FetchVoicesAsync(new GoogleCloudTtsConfig { ApiKey = "ok-key" }));
        Assert.Contains("redirect", redirectEx.Message, StringComparison.OrdinalIgnoreCase);

        // Rejects missing voices array.
        mode = "malformed";
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            provider.FetchVoicesAsync(new GoogleCloudTtsConfig { ApiKey = "ok-key" }));

        // Rejects CRLF injection in API key and Bearer token.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.FetchVoicesAsync(new GoogleCloudTtsConfig { ApiKey = "bad\r\nX-Inject: 1" }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.FetchVoicesAsync(new GoogleCloudTtsConfig { BearerToken = "bad\nX-Inject: 1" }));

        // Extracts Google error message and redacts both secrets on HTTP 403.
        mode = "forbidden";
        var authEx = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.FetchVoicesAsync(new GoogleCloudTtsConfig
            {
                ApiKey = "gcp-secret-api",
                BearerToken = "ya29-secret-tok",
            }));
        Assert.Contains("Denied for key=", authEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("gcp-secret-api", authEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ya29-secret-tok", authEx.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", authEx.Message, StringComparison.Ordinal);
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
