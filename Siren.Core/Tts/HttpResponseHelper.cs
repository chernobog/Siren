using System.Text;
using System.Text.Json;
using Siren.Core.Audio;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public static class HttpResponseHelper
{
    public const int MaxAudioResponseBytes = WavParser.MaxAudioBytes;
    public const int MaxErrorResponseBytes = 4096;
    public const int MaxJsonResponseBytes = 2 * 1024 * 1024;
    public const int MaxBase64JsonResponseBytes = ((WavParser.MaxAudioBytes / 3) * 4) + 65536;

    public static async Task<byte[]> ReadAudioBytesAsync(
        HttpResponseMessage response,
        string providerName,
        CancellationToken ct,
        params string?[] secrets)
    {
        EnsureSuccessAndNoRedirect(response, providerName);

        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadErrorSnippetAsync(response, ct).ConfigureAwait(false);
            var readable = ExtractReadableErrorDetail(body);
            var detail = TextSanitizer.SanitizeError(readable, secrets);
            var suffix = string.IsNullOrEmpty(detail) ? string.Empty : $": {detail}";
            throw new HttpRequestException(
                $"{providerName} TTS request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}){suffix}",
                null,
                response.StatusCode);
        }

        if (response.Content.Headers.ContentLength is long declaredLength && declaredLength > MaxAudioResponseBytes)
        {
            throw new InvalidDataException($"{providerName} audio response exceeds maximum allowed size of {MaxAudioResponseBytes} bytes.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var bytes = await SafeFileHelper.ReadStreamBoundedAsync(stream, MaxAudioResponseBytes, ct).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            throw new InvalidDataException($"{providerName} returned an empty audio response.");
        }

        return bytes;
    }

    public static async Task<string> ReadJsonStringAsync(
        HttpResponseMessage response,
        string providerName,
        CancellationToken ct,
        params string?[] secrets) =>
        await ReadJsonStringAsync(response, providerName, MaxJsonResponseBytes, ct, secrets).ConfigureAwait(false);

    public static async Task<string> ReadJsonStringAsync(
        HttpResponseMessage response,
        string providerName,
        int maxBytes,
        CancellationToken ct,
        params string?[] secrets)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        EnsureSuccessAndNoRedirect(response, providerName);

        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadErrorSnippetAsync(response, ct).ConfigureAwait(false);
            var readable = ExtractReadableErrorDetail(body);
            var detail = TextSanitizer.SanitizeError(readable, secrets);
            var suffix = string.IsNullOrEmpty(detail) ? string.Empty : $": {detail}";
            throw new HttpRequestException(
                $"{providerName} request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}){suffix}",
                null,
                response.StatusCode);
        }

        if (response.Content.Headers.ContentLength is long declaredLength && declaredLength > maxBytes)
        {
            throw new InvalidDataException($"{providerName} JSON response exceeds maximum allowed size of {maxBytes} bytes.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var bytes = await SafeFileHelper.ReadStreamBoundedAsync(stream, maxBytes, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes);
    }

    private static void EnsureSuccessAndNoRedirect(HttpResponseMessage response, string providerName)
    {
        var code = (int)response.StatusCode;
        if (code is >= 300 and < 400)
        {
            throw new HttpRequestException(
                $"{providerName} request received unexpected HTTP redirect ({code}); automatic redirects are disabled for security.",
                null,
                response.StatusCode);
        }
    }

    private static async Task<string> ReadErrorSnippetAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[MaxErrorResponseBytes];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return total == 0 ? string.Empty : Encoding.UTF8.GetString(buffer, 0, total);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string ExtractReadableErrorDetail(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return string.Empty;
        }

        var trimmed = rawBody.Trim();
        if (!trimmed.StartsWith('{'))
        {
            return rawBody;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return rawBody;
            }

            // Google Cloud / OpenAI: { "error": { "message": "..." } }
            if (root.TryGetProperty("error", out var errorProp)
                && errorProp.ValueKind == JsonValueKind.Object
                && errorProp.TryGetProperty("message", out var errorMsgProp)
                && errorMsgProp.ValueKind == JsonValueKind.String)
            {
                var msg = errorMsgProp.GetString();
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    return msg;
                }
            }

            // ElevenLabs / FastAPI / Kokoro / VOICEVOX: { "detail": { "message": "..." } } or { "detail": "..." }
            if (root.TryGetProperty("detail", out var detailProp))
            {
                if (detailProp.ValueKind == JsonValueKind.String)
                {
                    var msg = detailProp.GetString();
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        return msg;
                    }
                }
                else if (detailProp.ValueKind == JsonValueKind.Object
                         && detailProp.TryGetProperty("message", out var detailMsgProp)
                         && detailMsgProp.ValueKind == JsonValueKind.String)
                {
                    var msg = detailMsgProp.GetString();
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        return msg;
                    }
                }
            }

            // Amazon Polly / generic APIs: { "message": "..." } or { "Message": "..." }
            if (root.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String)
            {
                var msg = msgProp.GetString();
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    return msg;
                }
            }

            if (root.TryGetProperty("Message", out var capMsgProp) && capMsgProp.ValueKind == JsonValueKind.String)
            {
                var msg = capMsgProp.GetString();
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    return msg;
                }
            }
        }
        catch (JsonException)
        {
            // Not valid JSON (or truncated error body); fall back to raw text.
        }

        return rawBody;
    }
}
