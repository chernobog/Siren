using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Siren.Core.Security;

namespace Siren.Core.Ipc;

public sealed class CactbotTtsBridgeServer : IDisposable
{
    public const int DefaultPort = 47621;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;
    public const int MaxHeaderBytes = 8 * 1024;
    public const int MaxBodyBytes = 4 * 1024;
    public const int MaxConcurrentConnections = 8;
    private const int ConnectionTimeoutMs = 3000;
    private const int MaxHeaders = 64;

    private static readonly string[] DefaultAllowedOrigins =
    [
        "https://overlayplugin.github.io",
        "http://overlayplugin.github.io",
        "https://quisquous.github.io",
        "http://quisquous.github.io",
        "https://proxy.iinact.com",
        "http://proxy.iinact.com",
    ];

    private readonly Action<string> onSpeak;
    private readonly TokenBucketRateLimiter rateLimiter;
    private readonly Func<DateTimeOffset> clock;
    private readonly SemaphoreSlim connectionGate = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly object lifecycleLock = new();

    private TcpListener? listener;
    private CancellationTokenSource? acceptCts;
    private Task? acceptTask;
    private byte[]? expectedTokenHash;
    private string? configuredExtraOrigin;
    private volatile bool isListening;
    private volatile int boundPort;
    private volatile string lastError = string.Empty;
    private long receivedCount;
    private long rejectedCount;
    private volatile string lastRejectedSummary = string.Empty;
    private volatile string lastRejectedOrigin = string.Empty;
    private long lastMessageUtcTicks;
    private bool disposed;

    public CactbotTtsBridgeServer(
        Action<string> onSpeak,
        TokenBucketRateLimiter? rateLimiter = null,
        Func<DateTimeOffset>? clock = null)
    {
        this.onSpeak = onSpeak ?? throw new ArgumentNullException(nameof(onSpeak));
        this.rateLimiter = rateLimiter ?? new TokenBucketRateLimiter(capacity: 15, refillPerSecond: 6.0);
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsListening => isListening;

    public int BoundPort => boundPort;

    public string LastError => lastError;

    public long ReceivedCount => Interlocked.Read(ref receivedCount);

    public long RejectedCount => Interlocked.Read(ref rejectedCount);

    public string LastRejectedSummary => lastRejectedSummary;

    public string LastRejectedOrigin => lastRejectedOrigin;

    public DateTimeOffset? LastMessageUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref lastMessageUtcTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public static string GenerateAuthToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public static bool IsAllowedOrigin(string? origin, string? extraAllowedOrigin = null)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        var trimmed = origin.Trim();
        if (ContainsControlChars(trimmed))
        {
            return false;
        }

        if (string.Equals(trimmed, "null", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var allowed in DefaultAllowedOrigins)
        {
            if (string.Equals(trimmed, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!TryParseExactOrigin(trimmed, out var uri))
        {
            return false;
        }

        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(extraAllowedOrigin))
        {
            var extraTrimmed = extraAllowedOrigin.Trim().TrimEnd('/');
            if (TryParseExactOrigin(extraTrimmed, out var extraUri)
                && string.Equals(uri.Scheme, extraUri.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(uri.Authority, extraUri.Authority, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public const string ScriptStartMarker = "// >>> SIREN CACTBOT BRIDGE START (managed by Siren - do not edit this block)";
    public const string ScriptEndMarker = "// <<< SIREN CACTBOT BRIDGE END";

    public static string BuildRaidbossUserScript(int port, string authToken)
    {
        var tokenLiteral = JsonSerializer.Serialize(authToken);
        return $$"""
            {{ScriptStartMarker}}
            // Siren local TTS bridge for Cactbot + IINACT
            // Keep "Force Google TTS" UNCHECKED in IINACT so returning '' stays silent.
            (() => {
              const SIREN_URL = 'http://127.0.0.1:{{port}}/speak';
              const SIREN_TOKEN = {{tokenLiteral}};
              const prevTransform = Options.TransformTts;
              Options.TransformTts = (text) => {
                const out = typeof prevTransform === 'function' ? prevTransform(text) : text;
                if (!out) return '';
                fetch(SIREN_URL, {
                  method: 'POST',
                  headers: {
                    'Content-Type': 'application/json',
                    'X-Siren-Token': SIREN_TOKEN,
                  },
                  body: JSON.stringify({ text: out }),
                })
                  .then((res) => {
                    if (!res.ok) {
                      console.warn(`[Siren TTS] Bridge returned HTTP ${res.status}`);
                    }
                  })
                  .catch((err) => {
                    console.warn('[Siren TTS] Bridge request failed:', err);
                  });
                return '';
              };
            })();
            {{ScriptEndMarker}}
            """;
    }

    public static string BuildRedactedScriptPreview(int port)
    {
        return $$"""
            // Siren local TTS bridge for Cactbot + IINACT
            (() => {
              const SIREN_URL = 'http://127.0.0.1:{{port}}/speak';
              const SIREN_TOKEN = '<hidden - use Copy button>';
              const prevTransform = Options.TransformTts;
              Options.TransformTts = (text) => {
                const out = typeof prevTransform === 'function' ? prevTransform(text) : text;
                if (!out) return '';
                fetch(SIREN_URL, {
                  method: 'POST',
                  headers: {
                    'Content-Type': 'application/json',
                    'X-Siren-Token': SIREN_TOKEN,
                  },
                  body: JSON.stringify({ text: out }),
                })
                  .then((res) => {
                    if (!res.ok) {
                      console.warn(`[Siren TTS] Bridge returned HTTP ${res.status}`);
                    }
                  })
                  .catch((err) => {
                    console.warn('[Siren TTS] Bridge request failed:', err);
                  });
                return '';
              };
            })();
            """;
    }

    public bool Start(int port, string authToken, string? extraAllowedOrigin = null, bool allowEphemeralPort = false)
    {
        lock (lifecycleLock)
        {
            if (disposed)
            {
                return false;
            }

            StopLocked();

            if (!((allowEphemeralPort && port == 0) || (port is >= MinPort and <= MaxPort)))
            {
                lastError = $"Port must be between {MinPort} and {MaxPort}.";
                return false;
            }

            string validatedToken;
            try
            {
                if (string.IsNullOrWhiteSpace(authToken))
                {
                    throw new ArgumentException("Cactbot bridge token must not be empty.");
                }

                validatedToken = TextSanitizer.ValidateHeaderSecret(authToken, "Cactbot bridge token");
            }
            catch (ArgumentException ex)
            {
                lastError = TextSanitizer.SanitizeText(ex.Message);
                return false;
            }

            expectedTokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(validatedToken));
            configuredExtraOrigin = string.IsNullOrWhiteSpace(extraAllowedOrigin)
                ? null
                : extraAllowedOrigin.Trim().TrimEnd('/');
            Interlocked.Exchange(ref rejectedCount, 0);
            lastRejectedSummary = string.Empty;
            lastRejectedOrigin = string.Empty;

            try
            {
                var tcpListener = new TcpListener(IPAddress.Loopback, port);
                tcpListener.Start();
                listener = tcpListener;
                boundPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
                acceptCts = new CancellationTokenSource();
                isListening = true;
                lastError = string.Empty;

                var ct = acceptCts.Token;
                acceptTask = Task.Run(() => AcceptLoopAsync(tcpListener, ct), ct);
                return true;
            }
            catch (Exception ex) when (ex is SocketException or InvalidOperationException)
            {
                StopLocked();
                lastError = TextSanitizer.SanitizeError(ex.Message, validatedToken);
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (lifecycleLock)
        {
            StopLocked();
        }
    }

    public void Dispose()
    {
        lock (lifecycleLock)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            StopLocked();
        }
    }

    private void StopLocked()
    {
        isListening = false;
        boundPort = 0;

        var cts = acceptCts;
        acceptCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var tcpListener = listener;
        listener = null;
        if (tcpListener is not null)
        {
            try
            {
                tcpListener.Stop();
            }
            catch (SocketException)
            {
            }
        }

        var task = acceptTask;
        acceptTask = null;
        if (task is not null)
        {
            try
            {
                task.Wait(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // Best-effort shutdown wait.
            }
        }

        cts?.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener tcpListener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await tcpListener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            if (!connectionGate.Wait(0))
            {
                client.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    {
                        await HandleClientAsync(client, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    connectionGate.Release();
                }
            });
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        client.ReceiveTimeout = ConnectionTimeoutMs;
        client.SendTimeout = ConnectionTimeoutMs;

        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        connCts.CancelAfter(ConnectionTimeoutMs);
        var ct = connCts.Token;

        await using var stream = client.GetStream();

        var headerResult = await ReadHeadersAsync(stream, ct).ConfigureAwait(false);
        if (headerResult.TooLarge)
        {
            await SendResponseAsync(stream, 431, "Request Header Fields Too Large", "{\"error\":\"headers_too_large\"}", null, false, ct).ConfigureAwait(false);
            return;
        }

        if (headerResult.HeaderText is null)
        {
            return;
        }

        if (!TryParseRequest(headerResult.HeaderText, out var method, out var path, out var headers))
        {
            await SendResponseAsync(stream, 400, "Bad Request", "{\"error\":\"malformed_request\"}", null, false, ct).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(path, "/speak", StringComparison.Ordinal))
        {
            await SendResponseAsync(stream, 404, "Not Found", "{\"error\":\"not_found\"}", null, false, ct).ConfigureAwait(false);
            return;
        }

        headers.TryGetValue("Origin", out var origin);
        var hasOrigin = !string.IsNullOrWhiteSpace(origin);
        var originAllowed = hasOrigin && IsAllowedOrigin(origin, configuredExtraOrigin);

        if (string.Equals(method, "OPTIONS", StringComparison.Ordinal))
        {
            if (!originAllowed)
            {
                RecordRejected(403, "origin_forbidden", origin);
                await SendResponseAsync(stream, 403, "Forbidden", "{\"error\":\"origin_forbidden\"}", null, false, ct).ConfigureAwait(false);
                return;
            }

            var allowPrivateNetwork = headers.TryGetValue("Access-Control-Request-Private-Network", out var pna)
                                      && string.Equals(pna.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            await SendPreflightResponseAsync(stream, origin!.Trim(), allowPrivateNetwork, ct).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(method, "POST", StringComparison.Ordinal))
        {
            await SendResponseAsync(stream, 405, "Method Not Allowed", "{\"error\":\"method_not_allowed\"}", null, false, ct, "Allow: POST, OPTIONS").ConfigureAwait(false);
            return;
        }

        if (hasOrigin && !originAllowed)
        {
            RecordRejected(403, "origin_forbidden", origin);
            await SendResponseAsync(stream, 403, "Forbidden", "{\"error\":\"origin_forbidden\"}", null, false, ct).ConfigureAwait(false);
            return;
        }

        var corsOrigin = originAllowed ? origin!.Trim() : null;

        if (headers.ContainsKey("Transfer-Encoding"))
        {
            await SendResponseAsync(stream, 400, "Bad Request", "{\"error\":\"transfer_encoding_unsupported\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        if (!headers.TryGetValue("Content-Length", out var contentLengthRaw)
            || !int.TryParse(contentLengthRaw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var contentLength)
            || contentLength < 0)
        {
            await SendResponseAsync(stream, 400, "Bad Request", "{\"error\":\"invalid_content_length\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        if (contentLength > MaxBodyBytes)
        {
            await SendResponseAsync(stream, 413, "Payload Too Large", "{\"error\":\"payload_too_large\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        if (!IsAuthorized(headers))
        {
            RecordRejected(401, "unauthorized (token mismatch - click Install / Update raidboss.js)", origin);
            await SendResponseAsync(stream, 401, "Unauthorized", "{\"error\":\"unauthorized\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        if (!rateLimiter.TryAcquire())
        {
            RecordRejected(429, "rate_limited", origin);
            await SendResponseAsync(stream, 429, "Too Many Requests", "{\"error\":\"rate_limited\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        var bodyBytes = await ReadExactBodyAsync(stream, headerResult.BodyPrefix, contentLength, ct).ConfigureAwait(false);
        if (bodyBytes is null)
        {
            await SendResponseAsync(stream, 400, "Bad Request", "{\"error\":\"incomplete_body\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        string? rawText;
        try
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("text", out var textProp)
                || textProp.ValueKind != JsonValueKind.String)
            {
                RecordRejected(400, "invalid_json_schema", origin);
                await SendResponseAsync(stream, 400, "Bad Request", "{\"error\":\"invalid_json_schema\"}", corsOrigin, false, ct).ConfigureAwait(false);
                return;
            }

            rawText = textProp.GetString();
        }
        catch (JsonException)
        {
            RecordRejected(400, "invalid_json", origin);
            await SendResponseAsync(stream, 400, "Bad Request", "{\"error\":\"invalid_json\"}", corsOrigin, false, ct).ConfigureAwait(false);
            return;
        }

        var bounded = TextSanitizer.TruncateTtsText(rawText);
        if (!string.IsNullOrEmpty(bounded))
        {
            Interlocked.Increment(ref receivedCount);
            Interlocked.Exchange(ref lastMessageUtcTicks, clock().UtcTicks);
            try
            {
                onSpeak(bounded);
            }
            catch
            {
                // Keep bridge responsive even if speak callback throws unexpectedly.
            }
        }

        await SendResponseAsync(stream, 202, "Accepted", "{\"ok\":true}", corsOrigin, true, ct).ConfigureAwait(false);
    }

    private bool IsAuthorized(IReadOnlyDictionary<string, string> headers)
    {
        var expected = expectedTokenHash;
        if (expected is null)
        {
            return false;
        }

        string? candidate = null;
        if (headers.TryGetValue("X-Siren-Token", out var headerToken))
        {
            candidate = headerToken.Trim();
        }
        else if (headers.TryGetValue("Authorization", out var authHeader))
        {
            const string bearerPrefix = "Bearer ";
            if (authHeader.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
            {
                candidate = authHeader[bearerPrefix.Length..].Trim();
            }
        }

        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(candidateHash, expected);
    }

    private void RecordRejected(int statusCode, string reason, string? origin)
    {
        Interlocked.Increment(ref rejectedCount);

        var safeOrigin = string.IsNullOrWhiteSpace(origin)
            ? string.Empty
            : TextSanitizer.SanitizeText(origin).Trim();
        if (safeOrigin.Length > 128)
        {
            safeOrigin = safeOrigin[..128] + "...";
        }

        lastRejectedOrigin = string.Equals(reason, "origin_forbidden", StringComparison.Ordinal) ? safeOrigin : string.Empty;
        lastRejectedSummary = string.IsNullOrEmpty(safeOrigin)
            ? $"{statusCode} {reason}"
            : $"{statusCode} {reason} (from {safeOrigin})";
    }

    private static async Task<(string? HeaderText, byte[] BodyPrefix, bool TooLarge)> ReadHeadersAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        var total = 0;

        while (total < buffer.Length)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            }
            catch
            {
                return (null, [], false);
            }

            if (read == 0)
            {
                return (null, [], false);
            }

            total += read;
            var headerEnd = FindHeaderEnd(buffer.AsSpan(0, total));
            if (headerEnd >= 0)
            {
                var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
                var bodyStart = headerEnd + 4;
                var prefixLength = total - bodyStart;
                var bodyPrefix = prefixLength > 0 ? buffer.AsSpan(bodyStart, prefixLength).ToArray() : [];
                return (headerText, bodyPrefix, false);
            }
        }

        return (null, [], true);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task<byte[]?> ReadExactBodyAsync(
        NetworkStream stream,
        byte[] prefix,
        int contentLength,
        CancellationToken ct)
    {
        if (contentLength == 0)
        {
            return [];
        }

        var body = new byte[contentLength];
        var copied = Math.Min(prefix.Length, contentLength);
        if (copied > 0)
        {
            prefix.AsSpan(0, copied).CopyTo(body);
        }

        var offset = copied;
        while (offset < contentLength)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
            }
            catch
            {
                return null;
            }

            if (read == 0)
            {
                return null;
            }

            offset += read;
        }

        return body;
    }

    private static bool TryParseRequest(
        string headerText,
        out string method,
        out string path,
        out Dictionary<string, string> headers)
    {
        method = string.Empty;
        path = string.Empty;
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || lines.Length - 1 > MaxHeaders)
        {
            return false;
        }

        var parts = lines[0].Split(' ', StringSplitOptions.None);
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return false;
        }

        method = parts[0].ToUpperInvariant();
        var target = parts[1];
        if (string.IsNullOrEmpty(target) || ContainsControlChars(target))
        {
            return false;
        }

        var queryIdx = target.IndexOf('?', StringComparison.Ordinal);
        path = queryIdx >= 0 ? target[..queryIdx] : target;

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            if (ContainsControlChars(line))
            {
                return false;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                return false;
            }

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Length == 0)
            {
                return false;
            }

            if (headers.TryGetValue(name, out var existing))
            {
                headers[name] = $"{existing}, {value}";
            }
            else
            {
                headers[name] = value;
            }
        }

        return true;
    }

    private static bool TryParseExactOrigin(string value, out Uri uri)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            || (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || parsed.AbsolutePath != "/")
        {
            uri = null!;
            return false;
        }

        var canonical = $"{parsed.Scheme}://{parsed.Authority}";
        if (!string.Equals(value, canonical, StringComparison.OrdinalIgnoreCase))
        {
            uri = null!;
            return false;
        }

        uri = parsed;
        return true;
    }

    private static bool ContainsControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task SendPreflightResponseAsync(
        NetworkStream stream,
        string allowedOrigin,
        bool allowPrivateNetwork,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 204 No Content\r\n");
        sb.Append("Access-Control-Allow-Origin: ").Append(allowedOrigin).Append("\r\n");
        sb.Append("Access-Control-Allow-Methods: POST, OPTIONS\r\n");
        sb.Append("Access-Control-Allow-Headers: Content-Type, X-Siren-Token, Authorization\r\n");
        sb.Append("Access-Control-Max-Age: 600\r\n");
        sb.Append("Vary: Origin\r\n");
        if (allowPrivateNetwork)
        {
            sb.Append("Access-Control-Allow-Private-Network: true\r\n");
        }

        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("Content-Length: 0\r\n");
        sb.Append("Connection: close\r\n\r\n");

        var bytes = Encoding.ASCII.GetBytes(sb.ToString());
        try
        {
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static async Task SendResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reasonPhrase,
        string jsonBody,
        string? corsOrigin,
        bool emitCorsOnSuccess,
        CancellationToken ct,
        string? extraHeader = null)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(statusCode.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reasonPhrase).Append("\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(bodyBytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        if (!string.IsNullOrEmpty(extraHeader))
        {
            sb.Append(extraHeader).Append("\r\n");
        }

        if (!string.IsNullOrEmpty(corsOrigin) && (emitCorsOnSuccess || statusCode >= 400))
        {
            sb.Append("Access-Control-Allow-Origin: ").Append(corsOrigin).Append("\r\n");
            sb.Append("Vary: Origin\r\n");
        }

        sb.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        try
        {
            await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
        }
    }
}
