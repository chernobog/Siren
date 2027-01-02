using System.Net;
using System.Text;

namespace Siren.Core.Security;

public static class TextSanitizer
{
    private static readonly char[] ForbiddenBidiChars =
    [
        '\u200E', // LRM
        '\u200F', // RLM
        '\u202A', // LRE
        '\u202B', // RLE
        '\u202C', // PDF
        '\u202D', // LRO
        '\u202E', // RLO
        '\u2066', // LRI
        '\u2067', // RLI
        '\u2068', // FSI
        '\u2069', // PDI
    ];

    /// <summary>
    /// Removes ASCII/C1 control characters and Unicode BiDi override/isolate characters.
    /// </summary>
    public static string SanitizeText(string? input, bool preserveNewlines = false)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (Array.IndexOf(ForbiddenBidiChars, ch) >= 0)
            {
                continue;
            }

            if (char.IsControl(ch))
            {
                if (preserveNewlines && ch is '\n' or '\r')
                {
                    sb.Append(ch);
                }
                else if (ch == '\t')
                {
                    sb.Append(' ');
                }

                continue;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    public const int MaxTtsTextLength = 500;

    /// <summary>
    /// Redacts known secret values (raw, trimmed, and URL-encoded) from error messages before logging or displaying them.
    /// </summary>
    public static string SanitizeError(string? message, params string?[] secrets)
    {
        var sanitized = SanitizeText(message);
        if (string.IsNullOrEmpty(sanitized))
        {
            return string.Empty;
        }

        foreach (var secret in secrets)
        {
            if (string.IsNullOrEmpty(secret))
            {
                continue;
            }

            sanitized = sanitized.Replace(secret, "[REDACTED]", StringComparison.Ordinal);

            var trimmed = secret.Trim();
            if (trimmed.Length > 0)
            {
                if (!string.Equals(trimmed, secret, StringComparison.Ordinal))
                {
                    sanitized = sanitized.Replace(trimmed, "[REDACTED]", StringComparison.Ordinal);
                }

                var escaped = Uri.EscapeDataString(trimmed);
                if (!string.Equals(escaped, trimmed, StringComparison.Ordinal))
                {
                    sanitized = sanitized.Replace(escaped, "[REDACTED]", StringComparison.Ordinal);
                }
            }
        }

        return sanitized.Length > 512 ? sanitized[..512] + "..." : sanitized;
    }

    public static string TruncateTtsText(string? input)
    {
        var sanitized = SanitizeText(input).Trim();
        if (sanitized.Length <= MaxTtsTextLength)
        {
            return sanitized;
        }

        var cut = MaxTtsTextLength;
        if (cut > 0 && char.IsHighSurrogate(sanitized[cut - 1]))
        {
            cut--;
        }

        return sanitized[..cut];
    }

    /// <summary>
    /// Validates an HTTP(S) endpoint URL strictly: rejects non-HTTP schemes, embedded credentials,
    /// and plaintext HTTP unless explicitly allowed for loopback or LAN hosts.
    /// </summary>
    public static Uri ValidateEndpointUri(string url, bool allowLoopbackHttp, bool allowLanHttp)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Endpoint URL must not be empty.", nameof(url));
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("Endpoint URL is not a valid absolute URI.", nameof(url));
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("Endpoint URL must not contain embedded credentials.", nameof(url));
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return uri;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            var isLoopback = IsLoopbackHost(uri.Host);
            if (isLoopback && allowLoopbackHttp)
            {
                return uri;
            }

            if (!isLoopback && allowLanHttp)
            {
                return uri;
            }

            throw new InvalidOperationException(
                isLoopback
                    ? "Plaintext HTTP to loopback host is disabled in settings."
                    : "Plaintext HTTP to non-loopback hosts is blocked. Use HTTPS or explicitly enable insecure LAN HTTP.");
        }

        throw new InvalidOperationException($"Unsupported URI scheme '{uri.Scheme}'. Only HTTPS (or opted-in HTTP) is permitted.");
    }

    public static bool IsLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var normalized = host.Trim('[', ']');
        if (string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(normalized, out var addr) && IPAddress.IsLoopback(addr);
    }

    public static string ValidateSafeIdentifier(string value, string name, int maxLength = 128)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} must not be empty.", name);
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException($"{name} exceeds maximum length of {maxLength} characters.", name);
        }

        foreach (var ch in trimmed)
        {
            var ok = (ch is >= 'a' and <= 'z')
                     || (ch is >= 'A' and <= 'Z')
                     || (ch is >= '0' and <= '9')
                     || ch is '-' or '_';
            if (!ok)
            {
                throw new ArgumentException($"{name} contains disallowed characters.", name);
            }
        }

        return trimmed;
    }

    public static string ValidateHeaderSecret(string value, string name)
    {
        var trimmed = value.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                throw new ArgumentException($"{name} contains disallowed control characters.", name);
            }
        }

        return trimmed;
    }
}
