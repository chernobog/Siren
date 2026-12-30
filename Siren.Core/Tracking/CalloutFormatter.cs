using System.Text.RegularExpressions;
using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Security;

namespace Siren.Core.Tracking;

public sealed record FormatResult(string Text, bool IsMuted, string? MuteReason);

public sealed class CalloutFormatter
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    public static bool TryValidateRegex(string pattern, out string? errorMessage)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            errorMessage = "Regex pattern cannot be empty.";
            return false;
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            errorMessage = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            errorMessage = TextSanitizer.SanitizeText(ex.Message);
            return false;
        }
    }

    public FormatResult Format(CastSnapshot snapshot, SirenSettings settings)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(settings);

        var rawActionName = TextSanitizer.SanitizeText(snapshot.ActionName).Trim();
        var isUnknown = string.IsNullOrWhiteSpace(rawActionName)
                        || rawActionName.Contains("unknown", StringComparison.OrdinalIgnoreCase);

        if (isUnknown && !settings.AnnounceUnknownActions)
        {
            return new FormatResult(string.Empty, true, "Unknown action suppressed");
        }

        var effectiveActionName = string.IsNullOrWhiteSpace(rawActionName)
            ? $"Action {snapshot.ActionId}"
            : rawActionName;

        // Dictionary priority: ActionId -> ExactName -> Regex (first enabled match within each tier)
        var matchedRule = FindMatchingRule(snapshot.ActionId, effectiveActionName, settings.DictionaryRules);
        if (matchedRule is not null)
        {
            if (matchedRule.Mute || string.IsNullOrWhiteSpace(matchedRule.Replacement))
            {
                return new FormatResult(string.Empty, true, $"Muted by rule ({matchedRule.MatchKind}: {TextSanitizer.SanitizeText(matchedRule.Pattern)})");
            }

            effectiveActionName = TextSanitizer.SanitizeText(matchedRule.Replacement).Trim();
            if (string.IsNullOrWhiteSpace(effectiveActionName))
            {
                return new FormatResult(string.Empty, true, "Replacement sanitized to empty string");
            }
        }

        var interruptText = settings.IncludeInterruptPrefix && snapshot.IsInterruptible
            ? TextSanitizer.SanitizeText(settings.InterruptPrefix)
            : string.Empty;

        var typeText = settings.IncludeDamageTypePrefix
            ? snapshot.DamageType switch
            {
                DamageType.Physical => TextSanitizer.SanitizeText(settings.PhysicalPrefix),
                DamageType.Magic => TextSanitizer.SanitizeText(settings.MagicPrefix),
                DamageType.Unaspected => TextSanitizer.SanitizeText(settings.UnaspectedPrefix),
                _ => string.Empty,
            }
            : string.Empty;

        var casterName = TextSanitizer.SanitizeText(snapshot.CasterName).Trim();
        var targetName = TextSanitizer.SanitizeText(snapshot.CastTargetName).Trim();
        var template = string.IsNullOrWhiteSpace(settings.CalloutTemplate)
            ? "{interrupt}{type}{action}"
            : settings.CalloutTemplate;

        var formatted = template
            .Replace("{interrupt}", interruptText, StringComparison.OrdinalIgnoreCase)
            .Replace("{type}", typeText, StringComparison.OrdinalIgnoreCase)
            .Replace("{action}", effectiveActionName, StringComparison.OrdinalIgnoreCase)
            .Replace("{caster}", casterName, StringComparison.OrdinalIgnoreCase)
            .Replace("{target}", targetName, StringComparison.OrdinalIgnoreCase);

        formatted = CollapseWhitespace(TextSanitizer.SanitizeText(formatted));

        if (string.IsNullOrWhiteSpace(formatted))
        {
            return new FormatResult(string.Empty, true, "Formatted callout is empty");
        }

        return new FormatResult(formatted, false, null);
    }

    private static DictionaryRule? FindMatchingRule(
        uint actionId,
        string actionName,
        IReadOnlyList<DictionaryRule> rules)
    {
        if (rules.Count == 0)
        {
            return null;
        }

        var actionIdString = actionId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        foreach (var rule in rules)
        {
            if (rule.Enabled
                && rule.MatchKind == DictionaryMatchKind.ActionId
                && string.Equals(rule.Pattern.Trim(), actionIdString, StringComparison.Ordinal))
            {
                return rule;
            }
        }

        foreach (var rule in rules)
        {
            if (rule.Enabled
                && rule.MatchKind == DictionaryMatchKind.ExactName
                && string.Equals(rule.Pattern.Trim(), actionName, StringComparison.OrdinalIgnoreCase))
            {
                return rule;
            }
        }

        foreach (var rule in rules)
        {
            if (!rule.Enabled || rule.MatchKind != DictionaryMatchKind.Regex || string.IsNullOrEmpty(rule.Pattern))
            {
                continue;
            }

            try
            {
                if (Regex.IsMatch(actionName, rule.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout))
                {
                    return rule;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Skip runaway regexes gracefully instead of stalling the tracker.
            }
            catch (ArgumentException)
            {
                // Skip invalid regex syntax gracefully.
            }
        }

        return null;
    }

    private static string CollapseWhitespace(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        Span<char> buffer = input.Length <= 512 ? stackalloc char[input.Length] : new char[input.Length];
        var write = 0;
        var lastWasSpace = true;

        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    buffer[write++] = ' ';
                    lastWasSpace = true;
                }
            }
            else
            {
                buffer[write++] = ch;
                lastWasSpace = false;
            }
        }

        if (write > 0 && buffer[write - 1] == ' ')
        {
            write--;
        }

        return new string(buffer[..write]);
    }
}
