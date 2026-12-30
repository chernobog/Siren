using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class OpenAiCompatibleTtsProvider : ITtsProvider
{
    private readonly HttpClient httpClient;

    public OpenAiCompatibleTtsProvider(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public TtsProviderType Type => TtsProviderType.OpenAiCompatible;

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.OpenAi;
        var format = NormalizeFormat(cfg.ResponseFormat);
        return string.Join(
            '|',
            cfg.BaseUrl.Trim().TrimEnd('/'),
            cfg.Model.Trim(),
            cfg.Voice.Trim(),
            cfg.Speed.ToString("0.###", CultureInfo.InvariantCulture),
            format);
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

        var cfg = settings.OpenAi;
        var baseUri = TextSanitizer.ValidateEndpointUri(cfg.BaseUrl, cfg.AllowInsecureLocalHttp, cfg.AllowInsecureLanHttp);
        var endpoint = BuildSpeechEndpoint(baseUri);
        var format = NormalizeFormat(cfg.ResponseFormat);
        var speed = Math.Clamp(cfg.Speed, 0.25f, 4.0f);

        var bodyJson = JsonSerializer.Serialize(new
        {
            model = cfg.Model.Trim(),
            input = text,
            voice = cfg.Voice.Trim(),
            response_format = format,
            speed,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrWhiteSpace(cfg.ApiKey))
        {
            var apiKey = TextSanitizer.ValidateHeaderSecret(cfg.ApiKey, "OpenAI API key");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var bytes = await HttpResponseHelper.ReadAudioBytesAsync(response, "OpenAI-Compatible", ct, cfg.ApiKey).ConfigureAwait(false);

        var container = format == "mp3" ? AudioContainerFormat.Mp3 : AudioContainerFormat.Wav;
        return new AudioPayload(bytes, container);
    }

    private static Uri BuildSpeechEndpoint(Uri baseUri)
    {
        var path = baseUri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/audio/speech", StringComparison.OrdinalIgnoreCase))
        {
            return baseUri;
        }

        var builder = new UriBuilder(baseUri)
        {
            Path = $"{path}/audio/speech",
            Query = string.Empty,
            Fragment = string.Empty,
        };
        return builder.Uri;
    }

    private static string NormalizeFormat(string? format)
    {
        return string.Equals(format?.Trim(), "mp3", StringComparison.OrdinalIgnoreCase) ? "mp3" : "wav";
    }
}
