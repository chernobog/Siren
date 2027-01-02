using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed record GoogleCloudVoiceInfo(
    string Name,
    IReadOnlyList<string> LanguageCodes,
    string SsmlGender,
    int NaturalSampleRateHertz);

public sealed record GoogleCloudVoicePricingInfo(
    string Family,
    bool HasFreeTier,
    string ShortBadge,
    string Summary);

public sealed class GoogleCloudTtsProvider : ITtsProvider
{
    public const string DefaultGeminiModelName = "gemini-2.5-flash-tts";
    public const int MaxStylePromptLength = 1000;
    public static readonly IReadOnlyList<string> SsmlEmphasisLevels = ["none", "reduced", "moderate", "strong"];
    public static readonly IReadOnlyList<(string Label, string Prompt)> TonePresets =
    [
        ("Serious & Quick", "Speak briskly and naturally in a serious, grounded, authoritative tone with crisp but relaxed enunciation. Avoid cheerful or theatrical pauses."),
        ("Urgent Raid Lead", "Deliver this quickly and decisively like a calm, experienced raid caller. Serious, crisp, conversational pacing with no wasted pauses."),
        ("Calm & Grave", "Speak steadily and low-key with quiet gravity, natural phrasing, and brisk, clear enunciation."),
        ("Deadpan", "Speak quickly in a flat, composed, matter-of-fact tone with crisp enunciation and zero hype."),
    ];

    public static readonly IReadOnlyList<string> GeminiTtsModels =
    [
        "gemini-2.5-flash-tts",
        "gemini-2.5-pro-tts",
        "gemini-3.1-flash-tts-preview",
        "gemini-2.5-flash-lite-preview-tts",
    ];

    private static readonly Uri SynthesizeEndpoint = new("https://texttospeech.googleapis.com/v1/text:synthesize");
    private static readonly Uri VoicesEndpoint = new("https://texttospeech.googleapis.com/v1/voices");
    private const int MaxVoicesJsonResponseBytes = 4 * 1024 * 1024;
    private static readonly int MaxBase64Chars = ((WavParser.MaxAudioBytes / 3) + 2) * 4;
    private readonly HttpClient httpClient;

    public GoogleCloudTtsProvider(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public TtsProviderType Type => TtsProviderType.GoogleCloud;

    public static bool RequiresModelName(string? voiceName)
    {
        var trimmed = voiceName?.Trim();
        // Locale-prefixed Cloud TTS voices contain '-' (e.g. en-US-Neural2-F); bare Gemini-TTS speaker names do not (e.g. Erinome).
        return !string.IsNullOrEmpty(trimmed) && !trimmed.Contains('-', StringComparison.Ordinal);
    }

    public static GoogleCloudVoicePricingInfo GetPricingInfo(string? voiceName, string? geminiModelName = null)
    {
        if (RequiresModelName(voiceName))
        {
            var effectiveModel = string.IsNullOrWhiteSpace(geminiModelName)
                ? DefaultGeminiModelName
                : geminiModelName.Trim();

            var summary = effectiveModel.ToLowerInvariant() switch
            {
                "gemini-2.5-flash-tts" or "gemini-2.5-flash-lite-preview-tts" =>
                    $"Gemini-TTS ({effectiveModel}): No free tier. US$0.50 / 1M text tokens in + US$10.00 / 1M audio tokens out (~US$0.015/min at 25 tok/s).",
                "gemini-2.5-pro-tts" or "gemini-3.1-flash-tts-preview" =>
                    $"Gemini-TTS ({effectiveModel}): No free tier. US$1.00 / 1M text tokens in + US$20.00 / 1M audio tokens out (~US$0.030/min at 25 tok/s).",
                _ =>
                    $"Gemini-TTS ({effectiveModel}): Token-billed, no free tier (verify current rates on cloud.google.com/text-to-speech/pricing).",
            };

            return new GoogleCloudVoicePricingInfo(
                "Gemini-TTS",
                false,
                "Gemini-TTS | Paid/token (no free tier)",
                summary);
        }

        var name = voiceName?.Trim() ?? string.Empty;
        if (name.Contains("-Standard-", StringComparison.OrdinalIgnoreCase))
        {
            return new("Standard", true, "Standard | $4/1M (4M free)", "Standard: Free up to 4M chars/mo, then US$4 / 1M chars.");
        }

        if (name.Contains("-Wavenet-", StringComparison.OrdinalIgnoreCase))
        {
            return new("WaveNet", true, "WaveNet | $4/1M (4M free)", "WaveNet: Free up to 4M chars/mo, then US$4 / 1M chars.");
        }

        if (name.Contains("-Neural2-", StringComparison.OrdinalIgnoreCase))
        {
            return new("Neural2", true, "Neural2 | $16/1M (1M free)", "Neural2: Free up to 1M chars/mo, then US$16 / 1M chars.");
        }

        if (name.Contains("-Polyglot-", StringComparison.OrdinalIgnoreCase))
        {
            return new("Polyglot", true, "Polyglot | $16/1M (1M free)", "Polyglot (Preview): Free up to 1M chars/mo, then US$16 / 1M chars.");
        }

        if (name.Contains("-Chirp3-HD-", StringComparison.OrdinalIgnoreCase))
        {
            return new("Chirp 3: HD", true, "Chirp 3 HD | $30/1M (1M free)", "Chirp 3: HD: Free up to 1M chars/mo, then US$30 / 1M chars.");
        }

        if (name.Contains("-Chirp-HD-", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-Journey-", StringComparison.OrdinalIgnoreCase))
        {
            return new("Chirp HD", true, "Chirp HD | $30/1M (1M free)", "Chirp HD / Journey: Free up to 1M chars/mo, then US$30 / 1M chars.");
        }

        if (name.Contains("-Studio-", StringComparison.OrdinalIgnoreCase))
        {
            return new("Studio", true, "Studio | $160/1M (1M free)", "Studio: Free up to 1M chars/mo, then US$160 / 1M chars.");
        }

        if (name.Contains("-News-", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                "News",
                true,
                "News | ~$16/1M (check GCP)",
                "News (legacy): Typically Neural2 tier (1M free/mo, US$16 / 1M chars) - verify on cloud.google.com/text-to-speech/pricing.");
        }

        if (name.Contains("-Casual-", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                "Casual",
                true,
                "Casual | Check GCP pricing",
                "Casual: Check current rate on cloud.google.com/text-to-speech/pricing.");
        }

        return new(
            "Other",
            false,
            "Check GCP pricing",
            "Pricing varies by voice tier - verify on cloud.google.com/text-to-speech/pricing.");
    }

    public static string FormatGeminiModelOption(string modelName)
    {
        var trimmed = modelName?.Trim() ?? string.Empty;
        return trimmed.ToLowerInvariant() switch
        {
            "gemini-2.5-flash-tts" => "gemini-2.5-flash-tts (GA - $0.50/1M in, $10/1M audio out)",
            "gemini-2.5-pro-tts" => "gemini-2.5-pro-tts (GA - $1.00/1M in, $20/1M audio out)",
            "gemini-3.1-flash-tts-preview" => "gemini-3.1-flash-tts-preview (Preview - $1.00/1M in, $20/1M audio out)",
            "gemini-2.5-flash-lite-preview-tts" => "gemini-2.5-flash-lite-preview-tts (Preview - $0.50/1M in, $10/1M audio out)",
            _ => trimmed,
        };
    }

    public static string? FindFreeTierEquivalentVoice(
        IReadOnlyList<GoogleCloudVoiceInfo> voices,
        string? languageCode,
        string? geminiVoiceName)
    {
        ArgumentNullException.ThrowIfNull(voices);
        if (!RequiresModelName(geminiVoiceName))
        {
            return null;
        }

        var suffix = $"-Chirp3-HD-{geminiVoiceName!.Trim()}";
        var matching = FilterVoicesByLanguage(voices, languageCode);
        return matching.FirstOrDefault(v => v.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))?.Name;
    }

    public static bool SupportsSsml(string? voiceName)
    {
        var trimmed = voiceName?.Trim();
        if (string.IsNullOrEmpty(trimmed) || RequiresModelName(trimmed))
        {
            return false;
        }

        // Chirp, Journey, and Studio voices reject SSML or prosody overrides.
        return !trimmed.Contains("Chirp", StringComparison.OrdinalIgnoreCase)
               && !trimmed.Contains("Journey", StringComparison.OrdinalIgnoreCase)
               && !trimmed.Contains("Studio", StringComparison.OrdinalIgnoreCase);
    }

    public static SirenSettings ApplyCastBarProfile(SirenSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ActiveProvider != TtsProviderType.GoogleCloud || !settings.GoogleCloud.UseSeparateCastBarProfile)
        {
            return settings;
        }

        var copy = settings.Clone();
        copy.GoogleCloud.StylePrompt = copy.GoogleCloud.CastBarStylePrompt;
        copy.GoogleCloud.SpeakingRate = copy.GoogleCloud.CastBarSpeakingRate;
        copy.GoogleCloud.Pitch = copy.GoogleCloud.CastBarPitch;
        return copy;
    }

    public static string NormalizeEmphasisLevel(string? level)
    {
        var trimmed = level?.Trim().ToLowerInvariant();
        return trimmed is "none" or "reduced" or "moderate" or "strong" ? trimmed : "moderate";
    }

    public static string BuildSsml(string text, GoogleCloudTtsConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var escaped = System.Security.SecurityElement.Escape(TextSanitizer.SanitizeText(text)) ?? string.Empty;
        var inner = escaped;

        var emphasis = NormalizeEmphasisLevel(cfg.SsmlEmphasisLevel);
        if (!string.Equals(emphasis, "none", StringComparison.Ordinal))
        {
            inner = $"<emphasis level=\"{emphasis}\">{inner}</emphasis>";
        }

        var rate = Math.Clamp(cfg.SpeakingRate, 0.25f, 4.0f);
        var pitch = Math.Clamp(cfg.Pitch, -20.0f, 20.0f);
        var hasRate = MathF.Abs(rate - 1.0f) >= 0.001f;
        var hasPitch = MathF.Abs(pitch) >= 0.001f;
        if (hasRate || hasPitch)
        {
            var attrs = new List<string>(2);
            if (hasRate)
            {
                attrs.Add($"rate=\"{Math.Round(rate * 100.0).ToString("0", CultureInfo.InvariantCulture)}%\"");
            }

            if (hasPitch)
            {
                attrs.Add($"pitch=\"{pitch.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)}st\"");
            }

            inner = $"<prosody {string.Join(' ', attrs)}>{inner}</prosody>";
        }

        var breakMs = Math.Clamp(cfg.SsmlTrailingBreakMs, 0, 500);
        if (breakMs > 0)
        {
            inner += $"<break time=\"{breakMs}ms\"/>";
        }

        return $"<speak>{inner}</speak>";
    }

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.GoogleCloud;
        var encoding = NormalizeEncoding(cfg.AudioEncoding);
        var parts = new List<string>(10)
        {
            cfg.LanguageCode.Trim(),
            cfg.VoiceName.Trim(),
            encoding,
            cfg.SpeakingRate.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.Pitch.ToString("0.###", CultureInfo.InvariantCulture),
        };

        if (RequiresModelName(cfg.VoiceName))
        {
            parts.Add(string.IsNullOrWhiteSpace(cfg.ModelName) ? DefaultGeminiModelName : cfg.ModelName.Trim());
            parts.Add(NormalizeStylePrompt(cfg.StylePrompt));
        }
        else if (cfg.UseSsmlForClassicVoices && SupportsSsml(cfg.VoiceName))
        {
            parts.Add("ssml");
            parts.Add(NormalizeEmphasisLevel(cfg.SsmlEmphasisLevel));
            parts.Add(Math.Clamp(cfg.SsmlTrailingBreakMs, 0, 500).ToString(CultureInfo.InvariantCulture));
        }

        return string.Join('|', parts);
    }

    public async Task<IReadOnlyList<GoogleCloudVoiceInfo>> FetchVoicesAsync(
        GoogleCloudTtsConfig cfg,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        using var request = new HttpRequestMessage(HttpMethod.Get, VoicesEndpoint);
        ApplyAuthentication(request, cfg);

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var json = await HttpResponseHelper.ReadJsonStringAsync(
            response,
            "Google Cloud TTS voices",
            MaxVoicesJsonResponseBytes,
            ct,
            cfg.ApiKey,
            cfg.BearerToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("voices", out var voicesProp)
            || voicesProp.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Google Cloud TTS /v1/voices response did not include a voices array.");
        }

        var result = new List<GoogleCloudVoiceInfo>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in voicesProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!item.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = TextSanitizer.SanitizeText(nameProp.GetString()).Trim();
            if (string.IsNullOrEmpty(name) || !seenNames.Add(name))
            {
                continue;
            }

            var languageCodes = new List<string>();
            var seenLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (item.TryGetProperty("languageCodes", out var langCodesProp) && langCodesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var codeElem in langCodesProp.EnumerateArray())
                {
                    if (codeElem.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var code = TextSanitizer.SanitizeText(codeElem.GetString()).Trim();
                    if (!string.IsNullOrEmpty(code) && seenLanguages.Add(code))
                    {
                        languageCodes.Add(code);
                    }
                }
            }

            if (languageCodes.Count == 0)
            {
                continue;
            }

            var ssmlGender = item.TryGetProperty("ssmlGender", out var genderProp) && genderProp.ValueKind == JsonValueKind.String
                ? TextSanitizer.SanitizeText(genderProp.GetString()).Trim()
                : string.Empty;

            var sampleRate = item.TryGetProperty("naturalSampleRateHertz", out var srProp) && srProp.TryGetInt32(out var parsedRate)
                ? parsedRate
                : 0;

            result.Add(new GoogleCloudVoiceInfo(name, languageCodes, ssmlGender, sampleRate));
        }

        result.Sort((a, b) =>
        {
            var geminiOrder = RequiresModelName(a.Name).CompareTo(RequiresModelName(b.Name));
            return geminiOrder != 0
                ? geminiOrder
                : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });
        return result;
    }

    public static IReadOnlyList<string> ExtractLanguageCodes(IReadOnlyList<GoogleCloudVoiceInfo> voices)
    {
        ArgumentNullException.ThrowIfNull(voices);

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var voice in voices)
        {
            foreach (var code in voice.LanguageCodes)
            {
                var trimmed = code.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    unique.Add(trimmed);
                }
            }
        }

        var list = unique.ToList();
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static IReadOnlyList<GoogleCloudVoiceInfo> FilterVoicesByLanguage(
        IReadOnlyList<GoogleCloudVoiceInfo> voices,
        string? languageCode,
        string? searchFilter = null,
        bool freeTierOnly = false)
    {
        ArgumentNullException.ThrowIfNull(voices);

        var lang = languageCode?.Trim();
        var filter = searchFilter?.Trim();
        var result = new List<GoogleCloudVoiceInfo>();

        foreach (var voice in voices)
        {
            if (freeTierOnly && !GetPricingInfo(voice.Name).HasFreeTier)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(lang)
                && !voice.LanguageCodes.Any(code => string.Equals(code.Trim(), lang, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(filter)
                && !voice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !FormatVoiceDisplayLabel(voice).Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(voice);
        }

        return result;
    }

    public static GoogleCloudVoiceInfo? SelectDefaultVoiceForLanguage(
        IReadOnlyList<GoogleCloudVoiceInfo> voices,
        string? languageCode)
    {
        var matching = FilterVoicesByLanguage(voices, languageCode);
        if (matching.Count == 0)
        {
            return null;
        }

        return matching.FirstOrDefault(v => v.Name.Contains("-Neural2-", StringComparison.OrdinalIgnoreCase))
               ?? matching.FirstOrDefault(v => v.Name.Contains("-Chirp3-HD-", StringComparison.OrdinalIgnoreCase))
               ?? matching.FirstOrDefault(v => v.Name.Contains("-Wavenet-", StringComparison.OrdinalIgnoreCase))
               ?? matching[0];
    }

    public static string FormatVoiceDisplayLabel(GoogleCloudVoiceInfo voice)
    {
        ArgumentNullException.ThrowIfNull(voice);

        var genderLabel = voice.SsmlGender.ToUpperInvariant() switch
        {
            "FEMALE" => "Female",
            "MALE" => "Male",
            "NEUTRAL" => "Neutral",
            _ => string.Empty,
        };

        var pricing = GetPricingInfo(voice.Name);
        return string.IsNullOrEmpty(genderLabel)
            ? $"{voice.Name} - {pricing.ShortBadge}"
            : $"{voice.Name} ({genderLabel}) - {pricing.ShortBadge}";
    }

    public static string BuildSynthesizeBodyJson(string text, GoogleCloudTtsConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var encoding = NormalizeEncoding(cfg.AudioEncoding);
        var trimmedName = cfg.VoiceName.Trim();
        var useSsml = cfg.UseSsmlForClassicVoices && SupportsSsml(trimmedName);

        var input = new Dictionary<string, object>(StringComparer.Ordinal);
        if (useSsml)
        {
            input["ssml"] = BuildSsml(text, cfg);
        }
        else
        {
            input["text"] = text;
        }

        var voice = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["languageCode"] = cfg.LanguageCode.Trim(),
        };

        if (!string.IsNullOrEmpty(trimmedName))
        {
            voice["name"] = trimmedName;
            if (RequiresModelName(trimmedName))
            {
                var rawModel = string.IsNullOrWhiteSpace(cfg.ModelName) ? DefaultGeminiModelName : cfg.ModelName;
                voice["modelName"] = ValidateModelName(rawModel);

                var prompt = NormalizeStylePrompt(cfg.StylePrompt);
                if (!string.IsNullOrEmpty(prompt))
                {
                    input["prompt"] = prompt;
                }
            }
        }

        // Omit default speakingRate/pitch so Chirp 3 HD, Journey, Studio, and Gemini voices do not reject neutral values with HTTP 400.
        // Also omit them when SSML already encodes <prosody> so Google does not double-apply rate/pitch.
        var audioConfig = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["audioEncoding"] = encoding,
        };

        if (!useSsml)
        {
            var speakingRate = Math.Clamp(cfg.SpeakingRate, 0.25f, 4.0f);
            if (MathF.Abs(speakingRate - 1.0f) >= 0.001f)
            {
                audioConfig["speakingRate"] = speakingRate;
            }

            var pitch = Math.Clamp(cfg.Pitch, -20.0f, 20.0f);
            if (MathF.Abs(pitch) >= 0.001f)
            {
                audioConfig["pitch"] = pitch;
            }
        }

        return JsonSerializer.Serialize(new
        {
            input,
            voice,
            audioConfig,
        });
    }

    public async Task<AudioPayload> SynthesizeAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("TTS text must not be empty.", nameof(text));
        }

        var cfg = settings.GoogleCloud;
        var encoding = NormalizeEncoding(cfg.AudioEncoding);
        var bodyJson = BuildSynthesizeBodyJson(text, cfg);

        using var request = new HttpRequestMessage(HttpMethod.Post, SynthesizeEndpoint)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json"),
        };

        ApplyAuthentication(request, cfg);

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var json = await HttpResponseHelper.ReadJsonStringAsync(
            response,
            "Google Cloud TTS",
            HttpResponseHelper.MaxBase64JsonResponseBytes,
            ct,
            cfg.ApiKey,
            cfg.BearerToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("audioContent", out var audioProp))
        {
            throw new InvalidDataException("Google Cloud TTS response did not include audioContent.");
        }

        var base64 = audioProp.GetString();
        if (string.IsNullOrEmpty(base64))
        {
            throw new InvalidDataException("Google Cloud TTS returned empty audioContent.");
        }

        if (base64.Length > MaxBase64Chars)
        {
            throw new InvalidDataException("Google Cloud TTS decoded audio exceeds maximum allowed size.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("Google Cloud TTS returned invalid base64 audioContent.", ex);
        }

        if (bytes.Length > WavParser.MaxAudioBytes)
        {
            throw new InvalidDataException("Google Cloud TTS decoded audio exceeds maximum allowed size.");
        }

        var format = encoding == "MP3" ? AudioContainerFormat.Mp3 : AudioContainerFormat.Wav;
        return new AudioPayload(bytes, format);
    }

    private static string ValidateModelName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Google Cloud Gemini TTS model name must not be empty.", nameof(value));
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 128)
        {
            throw new ArgumentException("Google Cloud Gemini TTS model name exceeds maximum length of 128 characters.", nameof(value));
        }

        foreach (var ch in trimmed)
        {
            var ok = (ch is >= 'a' and <= 'z')
                     || (ch is >= 'A' and <= 'Z')
                     || (ch is >= '0' and <= '9')
                     || ch is '-' or '_' or '.';
            if (!ok)
            {
                throw new ArgumentException("Google Cloud Gemini TTS model name contains disallowed characters.", nameof(value));
            }
        }

        return trimmed;
    }

    private static string NormalizeStylePrompt(string? prompt)
    {
        var sanitized = TextSanitizer.SanitizeText(prompt).Trim();
        return sanitized.Length > MaxStylePromptLength ? sanitized[..MaxStylePromptLength] : sanitized;
    }

    private static void ApplyAuthentication(HttpRequestMessage request, GoogleCloudTtsConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.ApiKey) && string.IsNullOrWhiteSpace(cfg.BearerToken))
        {
            throw new InvalidOperationException("Google Cloud TTS requires either an API key or an OAuth bearer token.");
        }

        // Pass API key strictly via header, never in the URL query string.
        if (!string.IsNullOrWhiteSpace(cfg.BearerToken))
        {
            var token = TextSanitizer.ValidateHeaderSecret(cfg.BearerToken, "Google Cloud OAuth bearer token");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else
        {
            var apiKey = TextSanitizer.ValidateHeaderSecret(cfg.ApiKey, "Google Cloud API key");
            request.Headers.Add("X-Goog-Api-Key", apiKey);
        }
    }

    private static string NormalizeEncoding(string? encoding)
    {
        return string.Equals(encoding?.Trim(), "MP3", StringComparison.OrdinalIgnoreCase) ? "MP3" : "LINEAR16";
    }
}
