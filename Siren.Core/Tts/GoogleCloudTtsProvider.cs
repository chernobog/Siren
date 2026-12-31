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

public sealed class GoogleCloudTtsProvider : ITtsProvider
{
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

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.GoogleCloud;
        var encoding = NormalizeEncoding(cfg.AudioEncoding);
        return string.Join(
            '|',
            cfg.LanguageCode.Trim(),
            cfg.VoiceName.Trim(),
            encoding,
            cfg.SpeakingRate.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.Pitch.ToString("0.###", CultureInfo.InvariantCulture));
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

        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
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
        string? searchFilter = null)
    {
        ArgumentNullException.ThrowIfNull(voices);

        var lang = languageCode?.Trim();
        var filter = searchFilter?.Trim();
        var result = new List<GoogleCloudVoiceInfo>();

        foreach (var voice in voices)
        {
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

        return string.IsNullOrEmpty(genderLabel) ? voice.Name : $"{voice.Name} ({genderLabel})";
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
        var voice = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["languageCode"] = cfg.LanguageCode.Trim(),
        };

        var trimmedName = cfg.VoiceName.Trim();
        if (!string.IsNullOrEmpty(trimmedName))
        {
            voice["name"] = trimmedName;
        }

        // Omit default speakingRate/pitch so Chirp 3 HD, Journey, and Studio voices do not reject neutral values with HTTP 400.
        var audioConfig = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["audioEncoding"] = encoding,
        };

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

        var bodyJson = JsonSerializer.Serialize(new
        {
            input = new { text },
            voice,
            audioConfig,
        });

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
