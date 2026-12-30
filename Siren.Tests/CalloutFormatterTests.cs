using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Tracking;
using Xunit;

namespace Siren.Tests;

public sealed class CalloutFormatterTests
{
    private static CastSnapshot SampleCast(
        uint actionId = 1234,
        string actionName = "Megaflare",
        bool interruptible = false,
        DamageType damageType = DamageType.Magic,
        string caster = "Bahamut",
        string? target = "Paladin") =>
        new(1, 1, caster, 1_000_000, true, true, actionId, actionName, 1, damageType, interruptible, 0.1f, 4.0f, target, WatchSourceFlags.Boss);

    [Fact]
    public void DictionaryPriorityFollowsActionIdThenExactNameThenRegex()
    {
        var formatter = new CalloutFormatter();
        var settings = new SirenSettings
        {
            DictionaryRules =
            [
                new() { MatchKind = DictionaryMatchKind.Regex, Pattern = "mega.*", Replacement = "Regex Hit" },
                new() { MatchKind = DictionaryMatchKind.ExactName, Pattern = "megaflare", Replacement = "Exact Hit" },
                new() { MatchKind = DictionaryMatchKind.ActionId, Pattern = "1234", Replacement = "ID Hit" },
            ],
        };

        Assert.Equal("ID Hit", formatter.Format(SampleCast(1234, "Megaflare"), settings).Text);
        Assert.Equal("Exact Hit", formatter.Format(SampleCast(9999, "Megaflare"), settings).Text);
        Assert.Equal("Regex Hit", formatter.Format(SampleCast(9999, "MegaBeam"), settings).Text);
    }

    [Fact]
    public void MuteFlagAndEmptyReplacementBothSuppressCallout()
    {
        var formatter = new CalloutFormatter();
        var settings = new SirenSettings
        {
            DictionaryRules =
            [
                new() { MatchKind = DictionaryMatchKind.ExactName, Pattern = "Auto Attack", Replacement = "ignored", Mute = true },
                new() { MatchKind = DictionaryMatchKind.ExactName, Pattern = "Whisper", Replacement = "   ", Mute = false },
            ],
        };

        Assert.True(formatter.Format(SampleCast(1, "Auto Attack"), settings).IsMuted);
        Assert.True(formatter.Format(SampleCast(2, "Whisper"), settings).IsMuted);
    }

    [Fact]
    public void FormatsAllTemplateTokensCleanly()
    {
        var formatter = new CalloutFormatter();
        var settings = new SirenSettings
        {
            CalloutTemplate = "{interrupt}{type}{caster} casts {action} on {target}",
            IncludeInterruptPrefix = true,
            InterruptPrefix = "Interrupt! ",
            IncludeDamageTypePrefix = true,
            MagicPrefix = "Magic, ",
        };

        var result = formatter.Format(SampleCast(10, "Thunder", interruptible: true, damageType: DamageType.Magic), settings);
        Assert.False(result.IsMuted);
        Assert.Equal("Interrupt! Magic, Bahamut casts Thunder on Paladin", result.Text);
    }

    [Fact]
    public void SuppressesUnknownActionsByDefault()
    {
        var formatter = new CalloutFormatter();
        var settings = new SirenSettings { AnnounceUnknownActions = false };

        Assert.True(formatter.Format(SampleCast(1, "unknown_1a2b"), settings).IsMuted);
        Assert.True(formatter.Format(SampleCast(1, "   "), settings).IsMuted);

        settings.AnnounceUnknownActions = true;
        Assert.False(formatter.Format(SampleCast(1, "   "), settings).IsMuted);
    }

    [Fact]
    public void Adversarial_ReDoSAndInvalidRegexAndBiDiAreHandledSafely()
    {
        var formatter = new CalloutFormatter();
        var settings = new SirenSettings
        {
            DictionaryRules =
            [
                new() { MatchKind = DictionaryMatchKind.Regex, Pattern = "[unclosed", Replacement = "Bad" },
                new() { MatchKind = DictionaryMatchKind.Regex, Pattern = "(a+)+$", Replacement = "ReDoS" },
            ],
        };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var nastyInput = new string('a', 40) + "!\u202E\u2066\u0007\u0000evil";
        var result = formatter.Format(SampleCast(55, nastyInput), settings);
        sw.Stop();

        Assert.False(result.IsMuted);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Regex evaluation took too long: {sw.Elapsed}");
        Assert.DoesNotContain("\u202E", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2066", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\x07", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\x00", result.Text, StringComparison.Ordinal);
        Assert.Contains("evil", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateRegexRejectsMalformedPattern()
    {
        Assert.False(CalloutFormatter.TryValidateRegex("(unclosed", out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.True(CalloutFormatter.TryValidateRegex("^Tank.*Buster$", out var okErr));
        Assert.Null(okErr);
    }
}
