using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Siren.Core.Tts;

public static class AwsSigV4Signer
{
    public static void SignRequest(
        HttpRequestMessage request,
        byte[] payloadBytes,
        string region,
        string service,
        string accessKeyId,
        string secretAccessKey,
        string? sessionToken,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.RequestUri);
        ArgumentNullException.ThrowIfNull(payloadBytes);

        RejectControlChars(region, nameof(region));
        RejectControlChars(service, nameof(service));
        RejectControlChars(accessKeyId, nameof(accessKeyId));
        if (!string.IsNullOrEmpty(sessionToken))
        {
            RejectControlChars(sessionToken, nameof(sessionToken));
        }

        var amzDate = utcNow.UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var dateStamp = utcNow.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));

        var host = request.RequestUri.IsDefaultPort
            ? request.RequestUri.Host
            : $"{request.RequestUri.Host}:{request.RequestUri.Port}";

        var canonicalHeadersMap = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host,
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = amzDate,
        };

        if (request.Content?.Headers.ContentType is not null)
        {
            canonicalHeadersMap["content-type"] = request.Content.Headers.ContentType.ToString();
        }

        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            canonicalHeadersMap["x-amz-security-token"] = sessionToken.Trim();
        }

        var canonicalHeadersBuilder = new StringBuilder();
        var signedHeadersBuilder = new StringBuilder();
        foreach (var (k, v) in canonicalHeadersMap)
        {
            canonicalHeadersBuilder.Append(k).Append(':').Append(NormalizeHeaderValue(v)).Append('\n');
            if (signedHeadersBuilder.Length > 0)
            {
                signedHeadersBuilder.Append(';');
            }

            signedHeadersBuilder.Append(k);
        }

        var canonicalUri = string.IsNullOrEmpty(request.RequestUri.AbsolutePath)
            ? "/"
            : request.RequestUri.AbsolutePath;

        var canonicalQuery = BuildCanonicalQueryString(request.RequestUri.Query);
        var signedHeaders = signedHeadersBuilder.ToString();

        var canonicalRequest = string.Join(
            '\n',
            request.Method.Method,
            canonicalUri,
            canonicalQuery,
            canonicalHeadersBuilder.ToString(),
            signedHeaders,
            payloadHash);

        var credentialScope = $"{dateStamp}/{region}/{service}/aws4_request";
        var stringToSign = string.Join(
            '\n',
            "AWS4-HMAC-SHA256",
            amzDate,
            credentialScope,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))));

        var signingKey = DeriveSigningKey(secretAccessKey, dateStamp, region, service);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign)));
        CryptographicOperations.ZeroMemory(signingKey);

        var authorization = $"AWS4-HMAC-SHA256 Credential={accessKeyId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";

        request.Headers.Remove("X-Amz-Date");
        request.Headers.Remove("X-Amz-Content-Sha256");
        request.Headers.Remove("X-Amz-Security-Token");
        request.Headers.Remove("Authorization");

        request.Headers.TryAddWithoutValidation("X-Amz-Date", amzDate);
        request.Headers.TryAddWithoutValidation("X-Amz-Content-Sha256", payloadHash);
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            request.Headers.TryAddWithoutValidation("X-Amz-Security-Token", sessionToken.Trim());
        }

        request.Headers.TryAddWithoutValidation("Authorization", authorization);
    }

    private static byte[] DeriveSigningKey(string secretAccessKey, string dateStamp, string region, string service)
    {
        var kSecret = Encoding.UTF8.GetBytes("AWS4" + secretAccessKey);
        try
        {
            var kDate = HMACSHA256.HashData(kSecret, Encoding.UTF8.GetBytes(dateStamp));
            var kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(region));
            var kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes(service));
            var kSigning = HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));

            CryptographicOperations.ZeroMemory(kDate);
            CryptographicOperations.ZeroMemory(kRegion);
            CryptographicOperations.ZeroMemory(kService);
            return kSigning;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kSecret);
        }
    }

    private static string NormalizeHeaderValue(string value)
    {
        var trimmed = value.Trim();
        var sb = new StringBuilder(trimmed.Length);
        var lastSpace = false;
        foreach (var ch in trimmed)
        {
            if (ch is ' ' or '\t')
            {
                if (!lastSpace)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastSpace = false;
            }
        }

        return sb.ToString();
    }

    private static string BuildCanonicalQueryString(string query)
    {
        if (string.IsNullOrEmpty(query) || query == "?")
        {
            return string.Empty;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        var pairs = trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p =>
            {
                var eq = p.IndexOf('=');
                if (eq < 0)
                {
                    return (Key: AwsEncode(Uri.UnescapeDataString(p)), Value: string.Empty);
                }

                return (
                    Key: AwsEncode(Uri.UnescapeDataString(p[..eq])),
                    Value: AwsEncode(Uri.UnescapeDataString(p[(eq + 1)..])));
            })
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ThenBy(p => p.Value, StringComparer.Ordinal);

        return string.Join('&', pairs.Select(p => $"{p.Key}={p.Value}"));
    }

    private static string AwsEncode(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var b in Encoding.UTF8.GetBytes(input))
        {
            if ((b >= 'A' && b <= 'Z')
                || (b >= 'a' && b <= 'z')
                || (b >= '0' && b <= '9')
                || b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    private static void RejectControlChars(string? value, string name)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ArgumentException($"{name} must not be empty.", name);
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                throw new ArgumentException($"{name} contains disallowed control characters.", name);
            }
        }
    }
}
