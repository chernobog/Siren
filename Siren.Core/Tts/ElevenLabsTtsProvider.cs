using System.Globalization;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class ElevenLabsTtsProvider : ITtsProvider
{
    public const string DefaultModelId = "eleven_flash_v2_5";

    private readonly HttpClient httpClient;

    public ElevenLabsTtsProvider(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public TtsProviderType Type => TtsProviderType.ElevenLabs;

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.ElevenLabs;
        return string.Join(
            '|',
            cfg.VoiceId.Trim(),
            NormalizeModelId(cfg.ModelId),
            NormalizeFormat(cfg.OutputFormat),
            cfg.Stability.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.SimilarityBoost.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.Speed.ToString("0.###", CultureInfo.InvariantCulture));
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

        var cfg = settings.ElevenLabs;
        if (string.IsNullOrWhiteSpace(cfg.ApiKey))
        {
            throw new InvalidOperationException("ElevenLabs requires an API key.");
        }

        if (string.IsNullOrWhiteSpace(cfg.VoiceId))
        {
            throw new InvalidOperationException("ElevenLabs requires a Voice ID. Copy a Voice ID from My Voices or the Voice Library in your ElevenLabs dashboard.");
        }

        var voiceId = TextSanitizer.ValidateSafeIdentifier(cfg.VoiceId, "ElevenLabs voice ID");
        var outputFormat = NormalizeFormat(cfg.OutputFormat);
        var endpoint = new Uri($"https://api.elevenlabs.io/v1/text-to-speech/{voiceId}?output_format={Uri.EscapeDataString(outputFormat)}");

        var bodyJson = JsonSerializer.Serialize(new
        {
            text,
            model_id = NormalizeModelId(cfg.ModelId),
            voice_settings = new
            {
                stability = Math.Clamp(cfg.Stability, 0.0f, 1.0f),
                similarity_boost = Math.Clamp(cfg.SimilarityBoost, 0.0f, 1.0f),
                speed = Math.Clamp(cfg.Speed, 0.7f, 1.2f),
            },
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json"),
        };
        var apiKey = TextSanitizer.ValidateHeaderSecret(cfg.ApiKey, "ElevenLabs API key");
        request.Headers.Add("xi-api-key", apiKey);

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var bytes = await HttpResponseHelper.ReadAudioBytesAsync(response, "ElevenLabs", ct, cfg.ApiKey).ConfigureAwait(false);

        if (outputFormat.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase))
        {
            var sampleRate = ParsePcmSampleRate(outputFormat);
            var wavBytes = WavParser.WrapPcmAsWav(bytes, sampleRate, channels: 1, bitsPerSample: 16);
            return new AudioPayload(wavBytes, AudioContainerFormat.Wav, sampleRate, 1, 16);
        }

        return new AudioPayload(bytes, AudioContainerFormat.Mp3);
    }

    private static string NormalizeModelId(string? modelId)
    {
        return string.IsNullOrWhiteSpace(modelId) ? DefaultModelId : modelId.Trim();
    }

    private static string NormalizeFormat(string? format)
    {
        var trimmed = format?.Trim().ToLowerInvariant();
        return trimmed switch
        {
            "pcm_16000" or "pcm_22050" or "pcm_24000" or "pcm_44100" => trimmed,
            "mp3_22050_32" or "mp3_44100_64" or "mp3_44100_128" or "mp3_44100_192" => trimmed,
            _ => "mp3_44100_128",
        };
    }

    private static int ParsePcmSampleRate(string format)
    {
        var parts = format.Split('_');
        if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var rate))
        {
            return rate;
        }

        return 24000;
    }
}
