using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Siren.Core.Security;

namespace Siren.Core.Ipc;

public enum HealthCheckSeverity
{
    Ok = 0,
    Warning = 1,
    Info = 2,
}

public sealed record HealthCheckItem(
    string Component,
    HealthCheckSeverity Severity,
    string Message,
    string? FixedUrl = null,
    string? OverlayName = null);

public sealed record CactbotHealthReport(IReadOnlyList<HealthCheckItem> Items);

public static partial class CactbotHealthChecker
{
    public const int MaxConfigFileBytes = 2 * 1024 * 1024;

    public static CactbotHealthReport InspectSiblingConfigs(string sirenConfigDirectory, int bridgePort)
    {
        var items = new List<HealthCheckItem>();
        if (string.IsNullOrWhiteSpace(sirenConfigDirectory))
        {
            items.Add(new HealthCheckItem("Config", HealthCheckSeverity.Info, "Plugin config directory unavailable."));
            return new CactbotHealthReport(items);
        }

        string? pluginConfigsDir;
        try
        {
            SafeFileHelper.EnsureNotUncPath(sirenConfigDirectory);
            if (!Path.IsPathFullyQualified(sirenConfigDirectory))
            {
                items.Add(new HealthCheckItem("Config", HealthCheckSeverity.Info, "Siren config directory is not absolute."));
                return new CactbotHealthReport(items);
            }

            var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sirenConfigDirectory));
            pluginConfigsDir = Path.GetDirectoryName(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            items.Add(new HealthCheckItem("Config", HealthCheckSeverity.Info, TextSanitizer.SanitizeText(ex.Message)));
            return new CactbotHealthReport(items);
        }

        if (string.IsNullOrEmpty(pluginConfigsDir) || !Directory.Exists(pluginConfigsDir))
        {
            items.Add(new HealthCheckItem("Config", HealthCheckSeverity.Info, "Dalamud pluginConfigs directory not found."));
            return new CactbotHealthReport(items);
        }

        items.Add(CheckIinactConfig(pluginConfigsDir));
        items.AddRange(CheckBrowsingwayConfig(pluginConfigsDir, bridgePort));
        return new CactbotHealthReport(items);
    }

    public static HealthCheckItem CheckIinactConfig(string pluginConfigsDir)
    {
        var configPath = FindConfigFile(pluginConfigsDir, "IINACT.json", "IINACTEx.json");
        if (configPath is null)
        {
            return new HealthCheckItem("IINACT", HealthCheckSeverity.Info, "IINACT.json not found (optional if using another host).");
        }

        try
        {
            var bytes = SafeFileHelper.ReadBytesBounded(configPath, MaxConfigFileBytes);
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new HealthCheckItem("IINACT", HealthCheckSeverity.Info, "IINACT.json has an unexpected format.");
            }

            if (TryGetPropertyIgnoreCase(doc.RootElement, "ForceGoogleTts", out var prop)
                && prop.ValueKind == JsonValueKind.True)
            {
                return new HealthCheckItem(
                    "IINACT",
                    HealthCheckSeverity.Warning,
                    "ForceGoogleTts is ENABLED in IINACT. Uncheck 'Force Google TTS' in IINACT so Siren can silence IINACT's built-in TTS.");
            }

            return new HealthCheckItem("IINACT", HealthCheckSeverity.Ok, "ForceGoogleTts is disabled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new HealthCheckItem("IINACT", HealthCheckSeverity.Info, $"Could not read IINACT.json: {TextSanitizer.SanitizeText(ex.Message)}");
        }
    }

    public static IReadOnlyList<HealthCheckItem> CheckBrowsingwayConfig(string pluginConfigsDir, int bridgePort)
    {
        var configPath = FindConfigFile(pluginConfigsDir, "Browsingway.json");
        if (configPath is null)
        {
            var subDir = Path.Combine(pluginConfigsDir, "Browsingway");
            try
            {
                SafeFileHelper.EnsureDirectoryNotSymlink(subDir);
                if (Directory.Exists(subDir))
                {
                    configPath = FindConfigFile(subDir, "Browsingway.json");
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                return [new HealthCheckItem("Browsingway", HealthCheckSeverity.Info, TextSanitizer.SanitizeText(ex.Message))];
            }
        }

        if (configPath is null)
        {
            return [new HealthCheckItem("Browsingway", HealthCheckSeverity.Info, "Browsingway.json not found (skip if you use another overlay host).")];
        }

        var items = new List<HealthCheckItem>();
        try
        {
            var bytes = SafeFileHelper.ReadBytesBounded(configPath, MaxConfigFileBytes);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return [new HealthCheckItem("Browsingway", HealthCheckSeverity.Info, "Browsingway.json has an unexpected format.")];
            }

            var schemaVersion = TryGetPropertyIgnoreCase(root, "Version", out var versionProp)
                                && versionProp.ValueKind == JsonValueKind.Number
                                && versionProp.TryGetInt32(out var v)
                ? v
                : 0;

            var hasOverlays = TryGetPropertyIgnoreCase(root, "Overlays", out var overlaysProp)
                              && overlaysProp.ValueKind == JsonValueKind.Array
                              && overlaysProp.GetArrayLength() > 0;
            var hasInlays = TryGetPropertyIgnoreCase(root, "Inlays", out var inlaysProp)
                            && inlaysProp.ValueKind == JsonValueKind.Array
                            && inlaysProp.GetArrayLength() > 0;

            if (schemaVersion < 1 && !hasOverlays && hasInlays)
            {
                items.Add(new HealthCheckItem(
                    "Browsingway",
                    HealthCheckSeverity.Warning,
                    "Legacy Browsingway 1.x config detected. Update to Browsingway 2.x (Testing) so loopback requests to Siren are not blocked."));
            }

            var foundRaidboss = false;
            var arrayToScan = hasOverlays ? overlaysProp : (hasInlays ? inlaysProp : default);
            if (arrayToScan.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in arrayToScan.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!TryGetPropertyIgnoreCase(entry, "Url", out var urlProp)
                        || urlProp.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var rawUrl = TextSanitizer.SanitizeText(urlProp.GetString()).Trim();
                    if (!rawUrl.Contains("raidboss.html", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    foundRaidboss = true;
                    var name = TryGetPropertyIgnoreCase(entry, "Name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                        ? TextSanitizer.SanitizeText(nameProp.GetString())
                        : "Raidboss";

                    if (!IsSafeOverlayHttpUrl(rawUrl))
                    {
                        items.Add(new HealthCheckItem(
                            "Browsingway",
                            HealthCheckSeverity.Warning,
                            $"Overlay '{name}' uses a non-HTTP(S) or invalid URL; skipped auto-fix.",
                            OverlayName: name));
                        continue;
                    }

                    var expectedEndpoint = $"127.0.0.1:{bridgePort}";
                    if (HasExpectedSirenEndpoint(rawUrl, bridgePort))
                    {
                        items.Add(new HealthCheckItem(
                            "Browsingway",
                            HealthCheckSeverity.Ok,
                            $"Overlay '{name}' includes {expectedEndpoint}.",
                            OverlayName: name));
                    }
                    else
                    {
                        var fixedUrl = BuildFixedRaidbossUrl(rawUrl, bridgePort);
                        items.Add(new HealthCheckItem(
                            "Browsingway",
                            HealthCheckSeverity.Warning,
                            $"Overlay '{name}' is missing SIREN_URL=http://{expectedEndpoint}. Copy the fixed URL and paste it into Browsingway (do not edit Browsingway.json while loaded).",
                            FixedUrl: fixedUrl,
                            OverlayName: name));
                    }
                }
            }

            if (!foundRaidboss)
            {
                items.Add(new HealthCheckItem(
                    "Browsingway",
                    HealthCheckSeverity.Info,
                    "No raidboss.html overlay URL found in Browsingway.json."));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            items.Add(new HealthCheckItem("Browsingway", HealthCheckSeverity.Info, $"Could not read Browsingway.json: {TextSanitizer.SanitizeText(ex.Message)}"));
        }

        return items;
    }

    public static string? BuildFixedRaidbossUrl(string originalUrl, int bridgePort)
    {
        var sanitized = TextSanitizer.SanitizeText(originalUrl).Trim();
        if (!IsSafeOverlayHttpUrl(sanitized))
        {
            return null;
        }

        var expectedValue = $"http://127.0.0.1:{bridgePort}";
        var hashIdx = sanitized.IndexOf('#', StringComparison.Ordinal);
        var beforeHash = hashIdx >= 0 ? sanitized[..hashIdx] : sanitized;
        var hashPart = hashIdx >= 0 ? sanitized[hashIdx..] : string.Empty;

        var existingParam = SirenUrlParamPattern();
        if (existingParam.IsMatch(beforeHash))
        {
            var replaced = existingParam.Replace(beforeHash, $"$1SIREN_URL={expectedValue}", 1);
            return replaced + hashPart;
        }

        var separator = beforeHash.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        if (beforeHash.EndsWith('?') || beforeHash.EndsWith('&'))
        {
            return $"{beforeHash}SIREN_URL={expectedValue}{hashPart}";
        }

        return $"{beforeHash}{separator}SIREN_URL={expectedValue}{hashPart}";
    }

    private static bool IsSafeOverlayHttpUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasExpectedSirenEndpoint(string url, int bridgePort)
    {
        var match = SirenUrlValuePattern().Match(url);
        if (!match.Success)
        {
            return false;
        }

        var val = Uri.UnescapeDataString(match.Groups[1].Value).Trim();
        if (!Uri.TryCreate(val, UriKind.Absolute, out var sirenUri))
        {
            return false;
        }

        return string.Equals(sirenUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               && string.IsNullOrEmpty(sirenUri.UserInfo)
               && TextSanitizer.IsLoopbackHost(sirenUri.Host)
               && sirenUri.Port == bridgePort;
    }

    private static string? FindConfigFile(string directory, params string[] fileNames)
    {
        foreach (var candidateName in fileNames)
        {
            var exact = SafeFileHelper.ResolveContainedPath(directory, candidateName);
            if (File.Exists(exact))
            {
                return exact;
            }
        }

        if (!Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                foreach (var candidateName in fileNames)
                {
                    if (string.Equals(name, candidateName, StringComparison.OrdinalIgnoreCase))
                    {
                        return SafeFileHelper.ResolveContainedPath(directory, name);
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable directory listings.
        }

        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    [GeneratedRegex(@"([?&])SIREN_URL=[^&#]*", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex SirenUrlParamPattern();

    [GeneratedRegex(@"[?&]SIREN_URL=([^&#]*)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex SirenUrlValuePattern();
}
