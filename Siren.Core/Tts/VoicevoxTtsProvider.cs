using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed record VoicevoxSpeakerStyle(int Id, string Name);

public sealed record VoicevoxSpeakerInfo(string Name, IReadOnlyList<VoicevoxSpeakerStyle> Styles);

public sealed class VoicevoxTtsProvider : ITtsProvider
{
    private readonly HttpClient httpClient;

    public VoicevoxTtsProvider(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public TtsProviderType Type => TtsProviderType.Voicevox;

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.Voicevox;
        return string.Join(
            '|',
            cfg.BaseUrl.Trim().TrimEnd('/'),
            cfg.SpeakerId.ToString(CultureInfo.InvariantCulture),
            cfg.SpeedScale.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.PitchScale.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.IntonationScale.ToString("0.###", CultureInfo.InvariantCulture),
            cfg.VolumeScale.ToString("0.###", CultureInfo.InvariantCulture));
    }

    public async Task<IReadOnlyList<VoicevoxSpeakerInfo>> FetchSpeakersAsync(
        VoicevoxTtsConfig cfg,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var baseUri = TextSanitizer.ValidateEndpointUri(cfg.BaseUrl, cfg.AllowInsecureLocalHttp, cfg.AllowInsecureLanHttp);
        var speakersUri = AppendPath(baseUri, "/speakers", string.Empty);

        using var request = new HttpRequestMessage(HttpMethod.Get, speakersUri);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var json = await HttpResponseHelper.ReadJsonStringAsync(response, "VOICEVOX", ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("VOICEVOX /speakers response was not a JSON array.");
        }

        var result = new List<VoicevoxSpeakerInfo>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var speakerName = item.TryGetProperty("name", out var nameProp)
                ? TextSanitizer.SanitizeText(nameProp.GetString())
                : "Speaker";

            var styles = new List<VoicevoxSpeakerStyle>();
            if (item.TryGetProperty("styles", out var stylesProp) && stylesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var style in stylesProp.EnumerateArray())
                {
                    if (!style.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out var styleId))
                    {
                        continue;
                    }

                    var styleName = style.TryGetProperty("name", out var sNameProp)
                        ? TextSanitizer.SanitizeText(sNameProp.GetString())
                        : "Default";

                    styles.Add(new VoicevoxSpeakerStyle(styleId, styleName));
                }
            }

            if (styles.Count > 0)
            {
                result.Add(new VoicevoxSpeakerInfo(speakerName, styles));
            }
        }

        return result;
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

        var cfg = settings.Voicevox;
        var baseUri = TextSanitizer.ValidateEndpointUri(cfg.BaseUrl, cfg.AllowInsecureLocalHttp, cfg.AllowInsecureLanHttp);
        var speaker = cfg.SpeakerId.ToString(CultureInfo.InvariantCulture);

        var queryUri = AppendPath(baseUri, "/audio_query", $"text={Uri.EscapeDataString(text)}&speaker={speaker}");
        using var queryRequest = new HttpRequestMessage(HttpMethod.Post, queryUri)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, "application/json"),
        };
        using var queryResponse = await httpClient.SendAsync(queryRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var queryJson = await HttpResponseHelper.ReadJsonStringAsync(queryResponse, "VOICEVOX audio_query", ct).ConfigureAwait(false);

        var queryNode = JsonNode.Parse(queryJson) as JsonObject
                        ?? throw new InvalidDataException("VOICEVOX audio_query returned invalid JSON.");

        queryNode["speedScale"] = Math.Clamp(cfg.SpeedScale, 0.5f, 2.0f);
        queryNode["pitchScale"] = Math.Clamp(cfg.PitchScale, -0.15f, 0.15f);
        queryNode["intonationScale"] = Math.Clamp(cfg.IntonationScale, 0.0f, 2.0f);
        queryNode["volumeScale"] = Math.Clamp(cfg.VolumeScale, 0.0f, 2.0f);

        var synthesisUri = AppendPath(baseUri, "/synthesis", $"speaker={speaker}");
        using var synthesisRequest = new HttpRequestMessage(HttpMethod.Post, synthesisUri)
        {
            Content = new StringContent(queryNode.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var synthesisResponse = await httpClient.SendAsync(synthesisRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var wavBytes = await HttpResponseHelper.ReadAudioBytesAsync(synthesisResponse, "VOICEVOX synthesis", ct).ConfigureAwait(false);

        return new AudioPayload(wavBytes, AudioContainerFormat.Wav);
    }

    private static Uri AppendPath(Uri baseUri, string suffixPath, string query)
    {
        var basePath = baseUri.AbsolutePath.TrimEnd('/');
        var builder = new UriBuilder(baseUri)
        {
            Path = $"{basePath}{suffixPath}",
            Query = query,
            Fragment = string.Empty,
        };
        return builder.Uri;
    }
}
