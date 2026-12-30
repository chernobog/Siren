using System.Security;
using System.Text;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class AzureSpeechTtsProvider : ITtsProvider
{
    private readonly HttpClient httpClient;

    public AzureSpeechTtsProvider(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public TtsProviderType Type => TtsProviderType.AzureSpeech;

    public string GetCacheKey(SirenSettings settings)
    {
        var cfg = settings.AzureSpeech;
        return string.Join(
            '|',
            cfg.Region.Trim(),
            cfg.Language.Trim(),
            cfg.VoiceName.Trim(),
            NormalizeOutputFormat(cfg.OutputFormat),
            cfg.ProsodyRate.Trim(),
            cfg.ProsodyPitch.Trim());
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

        var cfg = settings.AzureSpeech;
        if (string.IsNullOrWhiteSpace(cfg.SubscriptionKey))
        {
            throw new InvalidOperationException("Azure Speech requires a subscription key.");
        }

        var region = TextSanitizer.ValidateSafeIdentifier(cfg.Region, "Azure region");
        var outputFormat = TextSanitizer.ValidateSafeIdentifier(NormalizeOutputFormat(cfg.OutputFormat), "Azure output format", 64);
        var subscriptionKey = TextSanitizer.ValidateHeaderSecret(cfg.SubscriptionKey, "Azure subscription key");
        var endpoint = new Uri($"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1");

        var ssml = BuildSsml(text, cfg.Language, cfg.VoiceName, cfg.ProsodyRate, cfg.ProsodyPitch);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml"),
        };
        request.Headers.Add("Ocp-Apim-Subscription-Key", subscriptionKey);
        request.Headers.Add("X-Microsoft-OutputFormat", outputFormat);
        request.Headers.UserAgent.ParseAdd("Siren/0.1");

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var bytes = await HttpResponseHelper.ReadAudioBytesAsync(response, "Azure Speech", ct, cfg.SubscriptionKey).ConfigureAwait(false);

        var container = outputFormat.Contains("mp3", StringComparison.OrdinalIgnoreCase)
            ? AudioContainerFormat.Mp3
            : AudioContainerFormat.Wav;

        return new AudioPayload(bytes, container);
    }

    public static string BuildSsml(string text, string language, string voiceName, string rate, string pitch)
    {
        var escapedLang = SecurityElement.Escape(string.IsNullOrWhiteSpace(language) ? "en-US" : language.Trim()) ?? "en-US";
        var escapedVoice = SecurityElement.Escape(string.IsNullOrWhiteSpace(voiceName) ? "en-US-AriaNeural" : voiceName.Trim()) ?? "en-US-AriaNeural";
        var escapedRate = SecurityElement.Escape(string.IsNullOrWhiteSpace(rate) ? "0%" : rate.Trim()) ?? "0%";
        var escapedPitch = SecurityElement.Escape(string.IsNullOrWhiteSpace(pitch) ? "0%" : pitch.Trim()) ?? "0%";
        var escapedText = SecurityElement.Escape(TextSanitizer.SanitizeText(text)) ?? string.Empty;

        return $"<speak version=\"1.0\" xml:lang=\"{escapedLang}\">" +
               $"<voice name=\"{escapedVoice}\">" +
               $"<prosody rate=\"{escapedRate}\" pitch=\"{escapedPitch}\">{escapedText}</prosody>" +
               "</voice></speak>";
    }

    private static string NormalizeOutputFormat(string? outputFormat)
    {
        var trimmed = outputFormat?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? "riff-24khz-16bit-mono-pcm" : trimmed;
    }
}
