using System.Text;
using System.Text.RegularExpressions;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed record NormalizationResult(string Output, IReadOnlyList<string> AppliedRules);

public sealed partial class TextNormalizer
{
    public const int MaxCustomRules = 200;
    public const int MaxRuleFieldLength = 256;
    public const int MaxExpandedTextLength = 4096;
    public const int MaxVariantSuffixes = 8;
    public const int MaxVariantSuffixLength = 4;
    private const int MaxCachedCustomRegexes = 400;

    private static readonly TimeSpan FallbackRegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly char[] AllowedSuffixChars = ['.', '!', '?', '…'];

    private readonly object packLock = new();
    private readonly object customRegexLock = new();
    private readonly Dictionary<CustomRegexKey, Regex?> customRegexCache = new();
    private CactbotNormalizationPack pack;
    private CompiledPack compiledPack;

    public TextNormalizer(CactbotNormalizationPack? initialPack = null)
    {
        pack = initialPack ?? CactbotNormalizationPack.LoadEmbedded();
        compiledPack = CompilePack(pack);
    }

    public CactbotNormalizationPack ActivePack
    {
        get
        {
            lock (packLock)
            {
                return pack;
            }
        }
    }

    public void UpdatePack(CactbotNormalizationPack newPack)
    {
        ArgumentNullException.ThrowIfNull(newPack);
        var compiled = CompilePack(newPack);
        lock (packLock)
        {
            pack = newPack;
            compiledPack = compiled;
        }
    }

    public string Normalize(string? input, TtsNormalizationConfig? config) =>
        NormalizeWithTrace(input, config).Output;

    public NormalizationResult NormalizeWithTrace(string? input, TtsNormalizationConfig? config)
    {
        var sanitized = TextSanitizer.SanitizeText(input).Trim();
        if (string.IsNullOrEmpty(sanitized))
        {
            return new NormalizationResult(string.Empty, []);
        }

        if (config is null || !config.Enabled)
        {
            return new NormalizationResult(TextSanitizer.TruncateTtsText(sanitized), []);
        }

        CompiledPack active;
        lock (packLock)
        {
            active = compiledPack;
        }

        // Strip any literal private-use sentinel codepoints so protected spans cannot collide.
        var working = StripSentinels(sanitized);

        var protectedSpans = new List<string>();
        var totalProtectedLength = 0;
        var applied = new List<string>();
        var expansionLimitHit = false;

        string Protect(string value)
        {
            var clean = StripSentinels(value);
            if (totalProtectedLength + clean.Length > MaxExpandedTextLength)
            {
                var remaining = Math.Max(0, MaxExpandedTextLength - totalProtectedLength);
                clean = remaining == 0 ? string.Empty : TruncateSafe(clean, remaining);
                expansionLimitHit = true;
            }

            totalProtectedLength += clean.Length;
            var token = $"\uE000{protectedSpans.Count}\uE001";
            protectedSpans.Add(clean);
            return token;
        }

        // 1. User custom rules run first and their output is protected from built-in re-expansion.
        var customCount = Math.Min(config.CustomRules.Count, MaxCustomRules);
        for (var i = 0; i < customCount && !expansionLimitHit; i++)
        {
            var rule = config.CustomRules[i];
            if (!rule.Enabled || string.IsNullOrEmpty(rule.Pattern))
            {
                continue;
            }

            var regex = GetOrCompileCustomRule(rule);
            if (regex is null)
            {
                continue;
            }

            var matched = false;
            try
            {
                var replacement = StripSentinels(rule.Replacement ?? string.Empty);
                if (replacement.Length > MaxRuleFieldLength)
                {
                    replacement = replacement[..MaxRuleFieldLength];
                }

                working = regex.Replace(working, m =>
                {
                    if (expansionLimitHit)
                    {
                        return string.Empty;
                    }

                    matched = true;
                    string rendered;
                    if (rule.IsRegex)
                    {
                        // Guard against backreference expansion bombs (e.g. "$&$&$&...").
                        rendered = m.Result(replacement);
                        if (rendered.Length > MaxRuleFieldLength)
                        {
                            rendered = TruncateSafe(rendered, MaxRuleFieldLength);
                            expansionLimitHit = true;
                        }
                    }
                    else
                    {
                        rendered = replacement;
                    }

                    return Protect(rendered);
                });
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }

            if (matched)
            {
                applied.Add($"Custom: {rule.Pattern}");
            }
        }

        // 2. Acronyms run before directions so tokens like "A-O-E" are protected from single-letter "E".
        if (config.EnableAcronymPreset)
        {
            foreach (var entry in active.Acronyms)
            {
                var matched = false;
                working = entry.Regex.Replace(working, _ =>
                {
                    matched = true;
                    return Protect(entry.Replacement);
                });

                if (matched)
                {
                    applied.Add($"Acronym: {entry.Pattern} → {entry.Replacement}");
                }
            }
        }

        // 3. Symbols & arrows
        if (config.EnableSymbolPreset)
        {
            var before = working;
            working = LeadingArrowRegex().Replace(working, string.Empty);
            working = TrailingArrowRegex().Replace(working, string.Empty);
            if (!string.Equals(before, working, StringComparison.Ordinal))
            {
                applied.Add("Symbol: edge arrows");
            }

            working = ReplaceAndRecord(working, ArrowThenRegex(), ", then ", "Symbol: => → , then ", applied);
            working = ReplaceAndRecord(working, PlusOperatorRegex(), " and ", "Symbol: + → and", applied);

            var slashReplacement = config.UseConjunctions ? " or " : " ";
            working = ReplaceAndRecord(working, SpacedSlashRegex(), slashReplacement, $"Symbol: / → {slashReplacement.Trim()}", applied);
        }

        // 4. Directions (slashed pairs first, then 3-char, 2-char, and finally strict single-letter cardinals)
        if (config.EnableDirectionPreset)
        {
            if (active.SlashDirectionRegex is not null)
            {
                var joiner = config.UseConjunctions ? " or " : " ";
                var slashMatched = false;
                working = active.SlashDirectionRegex.Replace(working, m =>
                {
                    var left = active.DirectionMap.TryGetValue(m.Groups[1].Value, out var lVal) ? lVal : m.Groups[1].Value;
                    var right = active.DirectionMap.TryGetValue(m.Groups[2].Value, out var rVal) ? rVal : m.Groups[2].Value;
                    slashMatched = true;
                    return Protect($"{left}{joiner}{right}");
                });

                if (slashMatched)
                {
                    applied.Add(config.UseConjunctions ? "Direction: slash pair (with 'or')" : "Direction: slash pair");
                }
            }

            // Common Cactbot word/word slash pairs (Front/Back, Right/East, Left/West)
            var wordSlashMatched = false;
            var wordJoiner = config.UseConjunctions ? " or " : " ";
            working = WordSlashPairRegex().Replace(working, m =>
            {
                wordSlashMatched = true;
                return Protect($"{m.Groups[1].Value}{wordJoiner}{m.Groups[2].Value}");
            });
            if (wordSlashMatched)
            {
                applied.Add(config.UseConjunctions ? "Direction: word slash pair (with 'or')" : "Direction: word slash pair");
            }

            foreach (var entry in active.MultiCharDirections)
            {
                var matched = false;
                working = entry.Regex.Replace(working, _ =>
                {
                    matched = true;
                    return Protect(entry.Replacement);
                });

                if (matched)
                {
                    applied.Add($"Direction: {entry.Pattern} → {entry.Replacement}");
                }
            }

            foreach (var entry in active.SingleCharDirections)
            {
                var matched = false;
                working = entry.Regex.Replace(working, _ =>
                {
                    matched = true;
                    return Protect(entry.Replacement);
                });

                if (matched)
                {
                    applied.Add($"Direction: {entry.Pattern} → {entry.Replacement}");
                }
            }
        }

        // Restore protected spans (iterate back-to-front in case of nested expansions).
        for (var i = protectedSpans.Count - 1; i >= 0; i--)
        {
            working = working.Replace($"\uE000{i}\uE001", protectedSpans[i], StringComparison.Ordinal);
        }

        working = MultiWhitespaceRegex().Replace(working, " ");
        working = SpaceBeforePunctRegex().Replace(working, "$1");
        working = TextSanitizer.SanitizeText(working).Trim();
        working = TruncateSafe(working, TextSanitizer.MaxTtsTextLength);

        return new NormalizationResult(working, applied);
    }

    private static string StripSentinels(string value) =>
        value.Replace("\uE000", string.Empty, StringComparison.Ordinal)
             .Replace("\uE001", string.Empty, StringComparison.Ordinal);

    private static string TruncateSafe(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return value[..cut];
    }

    private Regex? GetOrCompileCustomRule(TtsNormalizationRule rule)
    {
        var key = new CustomRegexKey(rule.Pattern, rule.IsRegex, rule.CaseSensitive, rule.WholeWord);
        lock (customRegexLock)
        {
            if (customRegexCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var compiled = TryCompileCustomRule(rule);
        lock (customRegexLock)
        {
            if (customRegexCache.Count >= MaxCachedCustomRegexes)
            {
                customRegexCache.Clear();
            }

            customRegexCache[key] = compiled;
        }

        return compiled;
    }

    private readonly record struct CustomRegexKey(string Pattern, bool IsRegex, bool CaseSensitive, bool WholeWord);

    public static bool IsValidPunctuationSuffix(string? suffix)
    {
        if (string.IsNullOrEmpty(suffix) || suffix.Length > MaxVariantSuffixLength)
        {
            return false;
        }

        foreach (var ch in suffix)
        {
            if (Array.IndexOf(AllowedSuffixChars, ch) < 0)
            {
                return false;
            }
        }

        return true;
    }

    public static List<string> SanitizeSuffixList(IEnumerable<string>? rawSuffixes)
    {
        var result = new List<string>();
        if (rawSuffixes is not null)
        {
            foreach (var raw in rawSuffixes)
            {
                var trimmed = raw?.Trim();
                if (!IsValidPunctuationSuffix(trimmed))
                {
                    continue;
                }

                if (!result.Contains(trimmed!, StringComparer.Ordinal))
                {
                    result.Add(trimmed!);
                }

                if (result.Count >= MaxVariantSuffixes)
                {
                    break;
                }
            }
        }

        if (result.Count == 0)
        {
            result.AddRange(SirenSettings.DefaultVariantPunctuationSuffixes);
        }

        return result;
    }

    public static List<string> ParseSuffixCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return [.. SirenSettings.DefaultVariantPunctuationSuffixes];
        }

        return SanitizeSuffixList(csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    public static string ApplyVariantPunctuation(string normalizedText, string? suffix)
    {
        var baseText = TextSanitizer.SanitizeText(normalizedText).Trim();
        if (string.IsNullOrEmpty(baseText) || !IsValidPunctuationSuffix(suffix))
        {
            return TextSanitizer.TruncateTtsText(baseText);
        }

        // Strip trailing sentence punctuation cleanly so we never stack "!..".
        var stripped = TrailingSentencePunctRegex().Replace(baseText, string.Empty).TrimEnd();
        if (string.IsNullOrEmpty(stripped))
        {
            return TextSanitizer.TruncateTtsText(baseText);
        }

        var maxBase = Math.Max(0, TextSanitizer.MaxTtsTextLength - suffix!.Length);
        if (stripped.Length > maxBase)
        {
            stripped = stripped[..maxBase].TrimEnd();
        }

        return stripped + suffix;
    }

    public static Regex? TryCompileCustomRule(TtsNormalizationRule rule)
    {
        if (string.IsNullOrEmpty(rule.Pattern) || rule.Pattern.Length > MaxRuleFieldLength)
        {
            return null;
        }

        var body = rule.IsRegex ? rule.Pattern : Regex.Escape(rule.Pattern);
        if (rule.WholeWord && !rule.IsRegex)
        {
            body = $@"\b{body}\b";
        }

        var options = rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
        try
        {
            return new Regex(body, options | RegexOptions.NonBacktracking);
        }
        catch (NotSupportedException)
        {
            try
            {
                return new Regex(body, options, FallbackRegexTimeout);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string ReplaceAndRecord(string input, Regex regex, string replacement, string label, List<string> applied)
    {
        var matched = false;
        var output = regex.Replace(input, _ =>
        {
            matched = true;
            return replacement;
        });

        if (matched)
        {
            applied.Add(label);
        }

        return output;
    }

    private static CompiledPack CompilePack(CactbotNormalizationPack source)
    {
        var acronyms = source.Acronyms
            .OrderByDescending(a => a.Pattern.Length)
            .Select(a => new CompiledEntry(
                a.Pattern,
                a.Replacement,
                BuildSafeWordRegex(a.Pattern, a.CaseSensitive, strictNeighborGuard: false)))
            .Where(e => e.Regex is not null)
            .Select(e => e!)
            .ToList();

        var dirKeys = source.Directions.Keys
            .OrderByDescending(k => k.Length)
            .ToList();

        Regex? slashRegex = null;
        if (dirKeys.Count > 0)
        {
            var alt = string.Join('|', dirKeys.Select(Regex.Escape));
            slashRegex = new Regex($@"(?<![A-Za-z0-9'\-])({alt})/({alt})(?![A-Za-z0-9'\-])", RegexOptions.None, FallbackRegexTimeout);
        }

        var multiDirs = dirKeys
            .Where(k => k.Length > 1)
            .Select(k => new CompiledEntry(
                k,
                source.Directions[k],
                BuildSafeWordRegex(k, caseSensitive: true, strictNeighborGuard: true)))
            .ToList();

        var singleDirs = dirKeys
            .Where(k => k.Length == 1)
            .Select(k => new CompiledEntry(
                k,
                source.Directions[k],
                BuildSafeWordRegex(k, caseSensitive: true, strictNeighborGuard: true)))
            .ToList();

        return new CompiledPack(
            acronyms,
            new Dictionary<string, string>(source.Directions, StringComparer.Ordinal),
            slashRegex,
            multiDirs,
            singleDirs);
    }

    private static Regex BuildSafeWordRegex(string pattern, bool caseSensitive, bool strictNeighborGuard)
    {
        var escaped = Regex.Escape(pattern);
        var options = caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
        if (strictNeighborGuard)
        {
            // Exclude hyphenated tokens ("A-O-E"), possessives ("'S"), and abbreviations ("E.g.").
            var body = $@"(?<![A-Za-z0-9'\-]){escaped}(?![A-Za-z0-9'\.\-])";
            return new Regex(body, options, FallbackRegexTimeout);
        }

        return new Regex($@"\b{escaped}\b", options | RegexOptions.NonBacktracking);
    }

    private sealed record CompiledEntry(string Pattern, string Replacement, Regex Regex);

    private sealed record CompiledPack(
        IReadOnlyList<CompiledEntry> Acronyms,
        IReadOnlyDictionary<string, string> DirectionMap,
        Regex? SlashDirectionRegex,
        IReadOnlyList<CompiledEntry> MultiCharDirections,
        IReadOnlyList<CompiledEntry> SingleCharDirections);

    private static Regex LeadingArrowRegex() => LeadingArrowPattern();
    private static Regex TrailingArrowRegex() => TrailingArrowPattern();
    private static Regex ArrowThenRegex() => ArrowThenPattern();
    private static Regex PlusOperatorRegex() => PlusOperatorPattern();
    private static Regex SpacedSlashRegex() => SpacedSlashPattern();
    private static Regex WordSlashPairRegex() => WordSlashPairPattern();
    private static Regex MultiWhitespaceRegex() => MultiWhitespacePattern();
    private static Regex SpaceBeforePunctRegex() => SpaceBeforePunctPattern();
    private static Regex TrailingSentencePunctRegex() => TrailingSentencePunctPattern();

    [GeneratedRegex(@"^\s*<=\s*", RegexOptions.NonBacktracking)]
    private static partial Regex LeadingArrowPattern();

    [GeneratedRegex(@"\s*=>\s*$", RegexOptions.NonBacktracking)]
    private static partial Regex TrailingArrowPattern();

    [GeneratedRegex(@"\s*=>\s*", RegexOptions.NonBacktracking)]
    private static partial Regex ArrowThenPattern();

    [GeneratedRegex(@"\s+\+\s+", RegexOptions.NonBacktracking)]
    private static partial Regex PlusOperatorPattern();

    [GeneratedRegex(@"\s+/\s+", RegexOptions.NonBacktracking)]
    private static partial Regex SpacedSlashPattern();

    [GeneratedRegex(@"\b(Front|Back|Left|Right|North|South|East|West)/(Front|Back|Left|Right|North|South|East|West)\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex WordSlashPairPattern();

    [GeneratedRegex(@"\s{2,}", RegexOptions.NonBacktracking)]
    private static partial Regex MultiWhitespacePattern();

    [GeneratedRegex(@"\s+([,.;:!?])", RegexOptions.NonBacktracking)]
    private static partial Regex SpaceBeforePunctPattern();

    [GeneratedRegex(@"[\s.!?…]+$", RegexOptions.NonBacktracking)]
    private static partial Regex TrailingSentencePunctPattern();
}
