using System.Globalization;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class AmazonPollyTtsProvider : ITtsProvider
{
    private readonly HttpClient httpClient;
    private readonly Func<DateTimeOffset> clock;

    public AmazonPollyTtsProvider(HttpClient httpClient, Func<DateTimeOffset>? clock = null)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public TtsProviderType Type => TtsProviderType.AmazonPolly;

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.AmazonPolly;
        var format = NormalizeFormat(cfg.OutputFormat);
        var sampleRate = NormalizeSampleRate(cfg.SampleRate, format);
        return string.Join(
            '|',
            cfg.Region.Trim(),
            cfg.VoiceId.Trim(),
            NormalizeEngine(cfg.Engine),
            cfg.LanguageCode.Trim(),
            format,
            sampleRate.ToString(CultureInfo.InvariantCulture));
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

        var cfg = settings.AmazonPolly;
        if (string.IsNullOrWhiteSpace(cfg.AccessKeyId) || string.IsNullOrWhiteSpace(cfg.SecretAccessKey))
        {
            throw new InvalidOperationException("Amazon Polly requires Access Key ID and Secret Access Key.");
        }

        var region = TextSanitizer.ValidateSafeIdentifier(cfg.Region, "AWS region");
        var format = NormalizeFormat(cfg.OutputFormat);
        var sampleRate = NormalizeSampleRate(cfg.SampleRate, format);
        var engine = NormalizeEngine(cfg.Engine);

        var payloadDict = new Dictionary<string, object>
        {
            ["OutputFormat"] = format,
            ["Text"] = text,
            ["TextType"] = "text",
            ["VoiceId"] = cfg.VoiceId.Trim(),
            ["Engine"] = engine,
            ["SampleRate"] = sampleRate.ToString(CultureInfo.InvariantCulture),
        };

        if (!string.IsNullOrWhiteSpace(cfg.LanguageCode))
        {
            payloadDict["LanguageCode"] = cfg.LanguageCode.Trim();
        }

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payloadDict);
        var endpoint = new Uri($"https://polly.{region}.amazonaws.com/v1/speech");

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(jsonBytes),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        var accessKeyId = TextSanitizer.ValidateHeaderSecret(cfg.AccessKeyId, "AWS Access Key ID");
        var secretAccessKey = TextSanitizer.ValidateHeaderSecret(cfg.SecretAccessKey, "AWS Secret Access Key");
        var sessionToken = string.IsNullOrWhiteSpace(cfg.SessionToken)
            ? null
            : TextSanitizer.ValidateHeaderSecret(cfg.SessionToken, "AWS Session Token");

        AwsSigV4Signer.SignRequest(
            request,
            jsonBytes,
            region,
            "polly",
            accessKeyId,
            secretAccessKey,
            sessionToken,
            clock());

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var bytes = await HttpResponseHelper.ReadAudioBytesAsync(
            response,
            "Amazon Polly",
            ct,
            cfg.AccessKeyId,
            cfg.SecretAccessKey,
            cfg.SessionToken).ConfigureAwait(false);

        if (format == "pcm")
        {
            var wavBytes = WavParser.WrapPcmAsWav(bytes, sampleRate, channels: 1, bitsPerSample: 16);
            return new AudioPayload(wavBytes, AudioContainerFormat.Wav, sampleRate, 1, 16);
        }

        return new AudioPayload(bytes, AudioContainerFormat.Mp3);
    }

    private static string NormalizeFormat(string? format)
    {
        return string.Equals(format?.Trim(), "mp3", StringComparison.OrdinalIgnoreCase) ? "mp3" : "pcm";
    }

    private static string NormalizeEngine(string? engine)
    {
        return engine?.Trim().ToLowerInvariant() switch
        {
            "standard" => "standard",
            "generative" => "generative",
            "long-form" => "long-form",
            _ => "neural",
        };
    }

    private static int NormalizeSampleRate(int sampleRate, string format)
    {
        if (format == "pcm")
        {
            return sampleRate is 8000 or 16000 ? sampleRate : 16000;
        }

        return sampleRate is 8000 or 16000 or 22050 or 24000 ? sampleRate : 24000;
    }
}
