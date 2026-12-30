using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class GoogleCloudTtsProvider : ITtsProvider
{
    private static readonly Uri Endpoint = new("https://texttospeech.googleapis.com/v1/text:synthesize");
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
        if (string.IsNullOrWhiteSpace(cfg.ApiKey) && string.IsNullOrWhiteSpace(cfg.BearerToken))
        {
            throw new InvalidOperationException("Google Cloud TTS requires either an API key or an OAuth bearer token.");
        }

        var encoding = NormalizeEncoding(cfg.AudioEncoding);
        var bodyJson = JsonSerializer.Serialize(new
        {
            input = new { text },
            voice = new
            {
                languageCode = cfg.LanguageCode.Trim(),
                name = cfg.VoiceName.Trim(),
            },
            audioConfig = new
            {
                audioEncoding = encoding,
                speakingRate = Math.Clamp(cfg.SpeakingRate, 0.25f, 4.0f),
                pitch = Math.Clamp(cfg.Pitch, -20.0f, 20.0f),
            },
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json"),
        };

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

    private static string NormalizeEncoding(string? encoding)
    {
        return string.Equals(encoding?.Trim(), "MP3", StringComparison.OrdinalIgnoreCase) ? "MP3" : "LINEAR16";
    }
}
