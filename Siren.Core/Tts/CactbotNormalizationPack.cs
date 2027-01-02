using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed class PackAcronymEntry
{
    [JsonPropertyName("pattern")]
    public string Pattern { get; set; } = string.Empty;

    [JsonPropertyName("replacement")]
    public string Replacement { get; set; } = string.Empty;

    [JsonPropertyName("caseSensitive")]
    public bool CaseSensitive { get; set; } = true;
}

public sealed class CactbotNormalizationPack
{
    public const int MaxPackBytes = 128 * 1024;
    public const int MaxAcronymEntries = 500;
    public const int MaxDirectionEntries = 64;
    public const int MaxIgnoreEntries = 500;
    public const int MaxFieldLength = 128;

    private const string EmbeddedResourceName = "Siren.Core.Data.cactbot-normalization.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
    };

    [JsonPropertyName("packVersion")]
    public int PackVersion { get; set; } = 1;

    [JsonPropertyName("cactbotTag")]
    public string CactbotTag { get; set; } = "unknown";

    [JsonPropertyName("outputsSha")]
    public string OutputsSha { get; set; } = string.Empty;

    [JsonPropertyName("updatedUtc")]
    public string UpdatedUtc { get; set; } = string.Empty;

    [JsonPropertyName("acronyms")]
    public List<PackAcronymEntry> Acronyms { get; set; } = [];

    [JsonPropertyName("directions")]
    public Dictionary<string, string> Directions { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("knownUppercaseIgnore")]
    public List<string> KnownUppercaseIgnore { get; set; } = [];

    public static CactbotNormalizationPack LoadEmbedded()
    {
        var assembly = typeof(CactbotNormalizationPack).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream is null)
        {
            return new CactbotNormalizationPack();
        }

        var bytes = SafeFileHelper.ReadStreamBounded(stream, MaxPackBytes);
        return TryParse(Encoding.UTF8.GetString(bytes), out var pack, out _)
            ? pack!
            : new CactbotNormalizationPack();
    }

    public static CactbotNormalizationPack LoadEffective(string? configDirectory)
    {
        var embedded = LoadEmbedded();
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            return embedded;
        }

        try
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(configDirectory);
            var path = SafeFileHelper.ResolveContainedPath(configDirectory, CactbotNormalizationPackUpdater.CacheFileName);
            if (!File.Exists(path))
            {
                return embedded;
            }

            var bytes = SafeFileHelper.ReadBytesBounded(path, MaxPackBytes);
            if (TryParse(Encoding.UTF8.GetString(bytes), out var remote, out _)
                && remote is not null
                && remote.PackVersion >= embedded.PackVersion)
            {
                return remote;
            }
        }
        catch
        {
            // Fall back silently to embedded pack if cached file is missing, invalid, or unsafe.
        }

        return embedded;
    }

    public static bool TryParse(string json, out CactbotNormalizationPack? pack, out string? error)
    {
        pack = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Pack JSON is empty.";
            return false;
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxPackBytes)
        {
            error = $"Pack exceeds maximum size of {MaxPackBytes} bytes.";
            return false;
        }

        CactbotNormalizationPack? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<CactbotNormalizationPack>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON: {TextSanitizer.SanitizeText(ex.Message)}";
            return false;
        }

        if (parsed is null || parsed.PackVersion < 1)
        {
            error = "Pack must specify packVersion >= 1.";
            return false;
        }

        parsed.CactbotTag = SanitizeBounded(parsed.CactbotTag, 64);
        parsed.OutputsSha = SanitizeBounded(parsed.OutputsSha, 64);
        parsed.UpdatedUtc = SanitizeBounded(parsed.UpdatedUtc, 64);
        parsed.Acronyms ??= [];
        parsed.Directions ??= new Dictionary<string, string>(StringComparer.Ordinal);
        parsed.KnownUppercaseIgnore ??= [];

        if (parsed.Acronyms.Count > MaxAcronymEntries)
        {
            error = $"Pack exceeds maximum acronym count ({MaxAcronymEntries}).";
            return false;
        }

        if (parsed.Directions.Count > MaxDirectionEntries)
        {
            error = $"Pack exceeds maximum direction count ({MaxDirectionEntries}).";
            return false;
        }

        if (parsed.KnownUppercaseIgnore.Count > MaxIgnoreEntries)
        {
            error = $"Pack exceeds maximum ignore list count ({MaxIgnoreEntries}).";
            return false;
        }

        var validatedAcronyms = new List<PackAcronymEntry>(parsed.Acronyms.Count);
        foreach (var entry in parsed.Acronyms)
        {
            if (entry is null)
            {
                continue;
            }

            var pattern = SanitizeBounded(entry.Pattern, MaxFieldLength);
            var replacement = SanitizeBounded(entry.Replacement, MaxFieldLength);
            if (string.IsNullOrEmpty(pattern))
            {
                error = "Pack contains an acronym entry with an empty pattern.";
                return false;
            }

            if (!IsValidLiteralPattern(pattern))
            {
                error = $"Invalid acronym pattern '{pattern}'.";
                return false;
            }

            validatedAcronyms.Add(new PackAcronymEntry
            {
                Pattern = pattern,
                Replacement = replacement,
                CaseSensitive = entry.CaseSensitive,
            });
        }

        var validatedDirections = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in parsed.Directions)
        {
            var k = SanitizeBounded(key, 16);
            var v = SanitizeBounded(value, MaxFieldLength);
            if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v) || !IsValidLiteralPattern(k))
            {
                error = "Pack contains an invalid direction entry.";
                return false;
            }

            validatedDirections[k] = v;
        }

        parsed.Acronyms = validatedAcronyms;
        parsed.Directions = validatedDirections;
        parsed.KnownUppercaseIgnore = parsed.KnownUppercaseIgnore
            .Select(t => SanitizeBounded(t, 32).ToUpperInvariant())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        pack = parsed;
        return true;
    }

    private static string SanitizeBounded(string? value, int maxLength)
    {
        var clean = TextSanitizer.SanitizeText(value).Trim();
        return clean.Length > maxLength ? clean[..maxLength] : clean;
    }

    private static bool IsValidLiteralPattern(string pattern)
    {
        try
        {
            _ = new Regex(Regex.Escape(pattern), RegexOptions.NonBacktracking);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
