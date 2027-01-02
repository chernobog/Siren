using Siren.Core.Config;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class TextNormalizerTests
{
    private readonly TextNormalizer normalizer = new();

    [Theory]
    [InlineData("AOE", "A-O-E")]
    [InlineData("aoe", "A-O-E")]
    [InlineData("AoE", "A-O-E")]
    [InlineData("Big AoEs!", "Big A-O-Es!")]
    public void NormalizesAoeVariantsIdenticallyWithoutExpandingE(string input, string expected)
    {
        var result = normalizer.Normalize(input, new TtsNormalizationConfig());
        Assert.Equal(expected, result);
    }

    [Fact]
    public void ExpandsSixteenPointCompassDirectionsLongestFirst()
    {
        var config = new TtsNormalizationConfig();
        Assert.Equal("north-northeast then northwest then north", normalizer.Normalize("NNE then NW then N", config));
        Assert.Equal("Go northeast, avoid southwest", normalizer.Normalize("Go NE, avoid SW", config));
    }

    [Fact]
    public void HandlesSlashedPairsWithConjunctionToggle()
    {
        var withConj = new TtsNormalizationConfig { UseConjunctions = true };
        var withoutConj = new TtsNormalizationConfig { UseConjunctions = false };

        Assert.Equal("Go north or south then east or west", normalizer.Normalize("Go N/S then E/W", withConj));
        Assert.Equal("Go north south then east west", normalizer.Normalize("Go N/S then E/W", withoutConj));
        Assert.Equal("south or southwest", normalizer.Normalize("S/SW", withConj));
        Assert.Equal("Front or Back", normalizer.Normalize("Front/Back", withConj));
    }

    [Fact]
    public void DoesNotMangleProseHyphensOrAbbreviations()
    {
        var config = new TtsNormalizationConfig();
        Assert.Equal("Watch in No. 2, E.g. boss'S AoE => wait",
            normalizer.Normalize("Watch in No. 2, E.g. boss'S AoE => wait", new TtsNormalizationConfig { Enabled = false }));

        var output = normalizer.Normalize("Stay in No. 2, E.g. tank'S A-O-E", config);
        Assert.Equal("Stay in No. 2, E.g. tank'S A-O-E", output);
    }

    [Fact]
    public void NormalizesArrowsAndSymbols()
    {
        var config = new TtsNormalizationConfig();
        Assert.Equal("A-O-E, then Go northeast or north or south, dodge knockback!",
            normalizer.Normalize("AoE => Go NE or N/S, dodge KB!", config));
        Assert.Equal("Get Left or West", normalizer.Normalize("<= Get Left/West", config));
        Assert.Equal("Get Right or East", normalizer.Normalize("Get Right/East =>", config));
        Assert.Equal("Stack and knockback", normalizer.Normalize("Stack + KB", config));
    }

    [Fact]
    public void CustomRulesOverrideBuiltInDefaultsAndHandleInvalidRegex()
    {
        var config = new TtsNormalizationConfig
        {
            CustomRules =
            [
                new TtsNormalizationRule { Pattern = "AoE", Replacement = "area damage", CaseSensitive = false, WholeWord = true },
                new TtsNormalizationRule { Pattern = "[invalid(", Replacement = "nope", IsRegex = true },
            ],
        };

        var result = normalizer.Normalize("Dodge AoE and KB", config);
        Assert.Equal("Dodge area damage and knockback", result);
    }

    [Theory]
    [InlineData("dodge KB!", "...", "dodge KB...")]
    [InlineData("Get out!!", "!", "Get out!")]
    [InlineData("Stack middle", "!!!", "Stack middle!!!")]
    [InlineData("Move?", "..", "Move..")]
    public void ApplyVariantPunctuationReplacesTrailingPunctuationCleanly(string input, string suffix, string expected)
    {
        Assert.Equal(expected, TextNormalizer.ApplyVariantPunctuation(input, suffix));
    }

    [Fact]
    public void SanitizesPunctuationSuffixList()
    {
        var parsed = TextNormalizer.ParseSuffixCsv("., !, abc, ..., .., !, !!!, ????, ?????");
        Assert.Equal([".", "!", "...", "..", "!!!", "????"], parsed);
        Assert.False(TextNormalizer.IsValidPunctuationSuffix("a"));
        Assert.False(TextNormalizer.IsValidPunctuationSuffix("....."));
    }

    [Fact]
    public void CapsRegexBackreferenceExpansionAndStripsSentinels()
    {
        var bombConfig = new TtsNormalizationConfig
        {
            CustomRules =
            [
                new TtsNormalizationRule
                {
                    Pattern = "a+",
                    Replacement = "$&$&$&$&$&$&$&$&$&$&$&$&$&$&$&$&",
                    IsRegex = true,
                },
                new TtsNormalizationRule
                {
                    Pattern = "secret",
                    Replacement = "\uE0000\uE001injected",
                    IsRegex = false,
                },
            ],
        };

        var input = new string('a', 100) + " secret";
        var result = normalizer.Normalize(input, bombConfig);
        Assert.True(result.Length <= 500);
        Assert.DoesNotContain('\uE000', result);
        Assert.DoesNotContain('\uE001', result);
    }

    [Fact]
    public void TruncationDoesNotSplitSurrogatePair()
    {
        var input = new string('x', 499) + "😀";
        var truncated = Siren.Core.Security.TextSanitizer.TruncateTtsText(input);
        Assert.Equal(499, truncated.Length);
        Assert.False(char.IsHighSurrogate(truncated[^1]));
    }
}
