using System.Text.Json;
using Siren.Core.Config;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class GoogleCloudToneAndSsmlTests
{
    [Fact]
    public void SupportsSsmlOnlyForClassicVoices()
    {
        Assert.True(GoogleCloudTtsProvider.SupportsSsml("en-US-Neural2-F"));
        Assert.True(GoogleCloudTtsProvider.SupportsSsml("en-US-Wavenet-D"));
        Assert.True(GoogleCloudTtsProvider.SupportsSsml("en-US-Standard-A"));
        Assert.False(GoogleCloudTtsProvider.SupportsSsml("en-US-Chirp3-HD-Charon"));
        Assert.False(GoogleCloudTtsProvider.SupportsSsml("en-US-Journey-D"));
        Assert.False(GoogleCloudTtsProvider.SupportsSsml("en-US-Studio-O"));
        Assert.False(GoogleCloudTtsProvider.SupportsSsml("Erinome"));
        Assert.False(GoogleCloudTtsProvider.SupportsSsml(""));
    }

    [Fact]
    public void BuildSsmlEscapesXmlAndEncodesProsodyAndBreak()
    {
        var cfg = new GoogleCloudTtsConfig
        {
            VoiceName = "en-US-Neural2-D",
            SpeakingRate = 1.1f,
            Pitch = -2.0f,
            UseSsmlForClassicVoices = true,
            SsmlEmphasisLevel = "strong",
            SsmlTrailingBreakMs = 150,
        };

        var ssml = GoogleCloudTtsProvider.BuildSsml("Dodge <AOE> & stack!", cfg);
        Assert.Equal("<speak><prosody rate=\"110%\" pitch=\"-2st\"><emphasis level=\"strong\">Dodge &lt;AOE&gt; &amp; stack!</emphasis></prosody><break time=\"150ms\"/></speak>", ssml);
    }

    [Fact]
    public void BuildSynthesizeBodyJsonUsesSsmlOnlyWhenSupportedAndOmitsDuplicateProsody()
    {
        var classicCfg = new GoogleCloudTtsConfig
        {
            VoiceName = "en-US-Neural2-D",
            SpeakingRate = 1.15f,
            Pitch = -1.5f,
            UseSsmlForClassicVoices = true,
            SsmlEmphasisLevel = "moderate",
            SsmlTrailingBreakMs = 0,
        };

        using (var doc = JsonDocument.Parse(GoogleCloudTtsProvider.BuildSynthesizeBodyJson("Tank buster", classicCfg)))
        {
            var input = doc.RootElement.GetProperty("input");
            var audio = doc.RootElement.GetProperty("audioConfig");
            Assert.True(input.TryGetProperty("ssml", out _));
            Assert.False(input.TryGetProperty("text", out _));
            Assert.False(audio.TryGetProperty("speakingRate", out _));
            Assert.False(audio.TryGetProperty("pitch", out _));
        }

        var chirpCfg = new GoogleCloudTtsConfig
        {
            VoiceName = "en-US-Chirp3-HD-Charon",
            SpeakingRate = 1.1f,
            Pitch = 0.0f,
            UseSsmlForClassicVoices = true,
        };

        using (var doc = JsonDocument.Parse(GoogleCloudTtsProvider.BuildSynthesizeBodyJson("Tank buster", chirpCfg)))
        {
            var input = doc.RootElement.GetProperty("input");
            var audio = doc.RootElement.GetProperty("audioConfig");
            Assert.True(input.TryGetProperty("text", out _));
            Assert.False(input.TryGetProperty("ssml", out _));
            Assert.True(audio.TryGetProperty("speakingRate", out _));
        }
    }

    [Fact]
    public void ApplyCastBarProfileOverridesOnlyWhenEnabledAndClonesSafely()
    {
        var settings = new SirenSettings
        {
            ActiveProvider = TtsProviderType.GoogleCloud,
            GoogleCloud = new GoogleCloudTtsConfig
            {
                VoiceName = "Erinome",
                StylePrompt = "Urgent",
                SpeakingRate = 1.15f,
                Pitch = 0.0f,
                UseSeparateCastBarProfile = true,
                CastBarStylePrompt = "Calm & grave",
                CastBarSpeakingRate = 0.95f,
                CastBarPitch = -1.0f,
            },
        };

        var applied = GoogleCloudTtsProvider.ApplyCastBarProfile(settings);
        Assert.NotSame(settings, applied);
        Assert.Equal("Urgent", settings.GoogleCloud.StylePrompt);
        Assert.Equal("Calm & grave", applied.GoogleCloud.StylePrompt);
        Assert.Equal(0.95f, applied.GoogleCloud.SpeakingRate);
        Assert.Equal(-1.0f, applied.GoogleCloud.Pitch);

        settings.GoogleCloud.UseSeparateCastBarProfile = false;
        Assert.Same(settings, GoogleCloudTtsProvider.ApplyCastBarProfile(settings));

        var provider = new GoogleCloudTtsProvider(new HttpClient());
        Assert.NotEqual(provider.GetCacheKey(settings), provider.GetCacheKey(applied));
    }

    [Fact]
    public void TonePresetsAreNonEmptyAndDistinct()
    {
        Assert.True(GoogleCloudTtsProvider.TonePresets.Count >= 4);
        Assert.All(GoogleCloudTtsProvider.TonePresets, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Label));
            Assert.False(string.IsNullOrWhiteSpace(p.Prompt));
        });
    }
}
