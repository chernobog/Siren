using System.Text.RegularExpressions;
using Siren.Core.Config;

namespace Siren.Core.Tts;

public sealed record ObservedTerm(string Term, int Count, DateTimeOffset LastSeenUtc);

public sealed partial class CactbotTermObserver
{
    public const int MaxTrackedTerms = 200;

    private readonly object sync = new();
    private readonly Dictionary<string, (int Count, DateTimeOffset LastSeenUtc)> seen = new(StringComparer.Ordinal);
    private HashSet<string> knownTerms;

    public CactbotTermObserver(CactbotNormalizationPack? pack = null)
    {
        knownTerms = BuildKnownSet(pack ?? CactbotNormalizationPack.LoadEmbedded());
    }

    public void UpdatePack(CactbotNormalizationPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var updated = BuildKnownSet(pack);
        lock (sync)
        {
            knownTerms = updated;
        }
    }

    public void Observe(string? rawCactbotText, TtsNormalizationConfig? config, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(rawCactbotText) || config is null || !config.TrackUnhandledCactbotTerms)
        {
            return;
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var candidates = ExtractCandidates(rawCactbotText);
        if (candidates.Count == 0)
        {
            return;
        }

        var ignored = new HashSet<string>(config.IgnoredTerms, StringComparer.OrdinalIgnoreCase);
        var customPatterns = new HashSet<string>(
            config.CustomRules.Where(r => r.Enabled && !r.IsRegex && !string.IsNullOrWhiteSpace(r.Pattern))
                              .Select(r => r.Pattern.Trim()),
            StringComparer.OrdinalIgnoreCase);

        lock (sync)
        {
            foreach (var token in candidates)
            {
                if (knownTerms.Contains(token.ToUpperInvariant())
                    || ignored.Contains(token)
                    || customPatterns.Contains(token))
                {
                    continue;
                }

                if (seen.TryGetValue(token, out var existing))
                {
                    seen[token] = (existing.Count + 1, now);
                    continue;
                }

                if (seen.Count >= MaxTrackedTerms)
                {
                    EvictOldestLocked();
                }

                seen[token] = (1, now);
            }
        }
    }

    public IReadOnlyList<ObservedTerm> GetSnapshot()
    {
        lock (sync)
        {
            return seen
                .Select(kvp => new ObservedTerm(kvp.Key, kvp.Value.Count, kvp.Value.LastSeenUtc))
                .OrderByDescending(t => t.LastSeenUtc)
                .ThenByDescending(t => t.Count)
                .ToList();
        }
    }

    public void Remove(string term)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return;
        }

        lock (sync)
        {
            seen.Remove(term);
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            seen.Clear();
        }
    }

    private void EvictOldestLocked()
    {
        string? oldestKey = null;
        var oldestTime = DateTimeOffset.MaxValue;
        foreach (var (key, value) in seen)
        {
            if (value.LastSeenUtc < oldestTime)
            {
                oldestTime = value.LastSeenUtc;
                oldestKey = key;
            }
        }

        if (oldestKey is not null)
        {
            seen.Remove(oldestKey);
        }
    }

    private static List<string> ExtractCandidates(string text)
    {
        var results = new List<string>();
        foreach (Match match in CandidateTokenPattern().Matches(text))
        {
            var token = match.Value;
            if (token.Length is >= 2 and <= 12)
            {
                results.Add(token);
            }
        }

        return results;
    }

    private static HashSet<string> BuildKnownSet(CactbotNormalizationPack pack)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in pack.KnownUppercaseIgnore)
        {
            set.Add(item.ToUpperInvariant());
        }

        foreach (var a in pack.Acronyms)
        {
            set.Add(a.Pattern.ToUpperInvariant());
        }

        foreach (var d in pack.Directions.Keys)
        {
            set.Add(d.ToUpperInvariant());
        }

        return set;
    }

    [GeneratedRegex(@"\b(?:[A-Z]{1,3}/[A-Z]{1,3}|[A-Z]{2,5}|[a-z][A-Z]{2,4}s?)\b", RegexOptions.NonBacktracking)]
    private static partial Regex CandidateTokenPattern();
}
