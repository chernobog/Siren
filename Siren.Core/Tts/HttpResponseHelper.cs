using System.Text;
using Siren.Core.Audio;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public static class HttpResponseHelper
{
    public const int MaxAudioResponseBytes = WavParser.MaxAudioBytes;
    public const int MaxErrorResponseBytes = 4096;
    public const int MaxJsonResponseBytes = 2 * 1024 * 1024;

    public static async Task<byte[]> ReadAudioBytesAsync(
        HttpResponseMessage response,
        string providerName,
        CancellationToken ct,
        params string?[] secrets)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadErrorSnippetAsync(response, ct).ConfigureAwait(false);
            var detail = TextSanitizer.SanitizeError(body, secrets);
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
        params string?[] secrets)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadErrorSnippetAsync(response, ct).ConfigureAwait(false);
            var detail = TextSanitizer.SanitizeError(body, secrets);
            var suffix = string.IsNullOrEmpty(detail) ? string.Empty : $": {detail}";
            throw new HttpRequestException(
                $"{providerName} request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}){suffix}",
                null,
                response.StatusCode);
        }

        if (response.Content.Headers.ContentLength is long declaredLength && declaredLength > MaxJsonResponseBytes)
        {
            throw new InvalidDataException($"{providerName} JSON response exceeds maximum allowed size of {MaxJsonResponseBytes} bytes.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var bytes = await SafeFileHelper.ReadStreamBoundedAsync(stream, MaxJsonResponseBytes, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes);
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
}
