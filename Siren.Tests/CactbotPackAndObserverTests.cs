using System.Net;
using System.Text;
using Siren.Core.Config;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class CactbotPackAndObserverTests
{
    [Fact]
    public void EmbeddedPackLoadsValidly()
    {
        var pack = CactbotNormalizationPack.LoadEmbedded();
        Assert.True(pack.PackVersion >= 1);
        Assert.NotEmpty(pack.Acronyms);
        Assert.Contains("NNE", pack.Directions.Keys);
        Assert.Contains("YOU", pack.KnownUppercaseIgnore);
    }

    [Fact]
    public void TryParseRejectsInvalidOrOversizedPacks()
    {
        Assert.False(CactbotNormalizationPack.TryParse("{\"packVersion\":0}", out _, out _));
        Assert.False(CactbotNormalizationPack.TryParse("not-json", out _, out _));
        var huge = new string('x', CactbotNormalizationPack.MaxPackBytes + 10);
        Assert.False(CactbotNormalizationPack.TryParse(huge, out _, out _));
    }

    [Fact]
    public async Task UpdaterValidatesAndRejectsDowngrades()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "siren-pack-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var embedded = CactbotNormalizationPack.LoadEmbedded();
            var downgradeJson = "{\"packVersion\":0,\"cactbotTag\":\"v0.1.0\",\"outputsSha\":\"abc\",\"acronyms\":[],\"directions\":{},\"knownUppercaseIgnore\":[]}";
            using var downgradeClient = new HttpClient(new StubHandler(downgradeJson));
            var updater = new CactbotNormalizationPackUpdater(downgradeClient, tempDir);
            var bad = await updater.CheckAndUpdateAsync(embedded, CancellationToken.None);
            Assert.False(bad.Success);

            using var redirectClient = new HttpClient(new StubHandler(
                "{\"packVersion\":9,\"cactbotTag\":\"v9\",\"outputsSha\":\"x\",\"acronyms\":[],\"directions\":{},\"knownUppercaseIgnore\":[]}",
                finalUri: new Uri("https://evil.example/cactbot-normalization.json")));
            var redirectUpdater = new CactbotNormalizationPackUpdater(redirectClient, tempDir);
            var redirected = await redirectUpdater.CheckAndUpdateAsync(embedded, CancellationToken.None);
            Assert.False(redirected.Success);
            Assert.Contains("disallowed host", redirected.Message, StringComparison.OrdinalIgnoreCase);

            var validJson = "{\"packVersion\":2,\"cactbotTag\":\"v0.99.0\",\"outputsSha\":\"newsha\",\"acronyms\":[{\"pattern\":\"TBN\",\"replacement\":\"Blackest Night\",\"caseSensitive\":true}],\"directions\":{\"N\":\"north\"},\"knownUppercaseIgnore\":[\"YOU\"]}";
            using var validClient = new HttpClient(new StubHandler(validJson));
            var goodUpdater = new CactbotNormalizationPackUpdater(validClient, tempDir);
            var ok = await goodUpdater.CheckAndUpdateAsync(embedded, CancellationToken.None);
            Assert.True(ok.Success);
            Assert.True(ok.Updated);
            Assert.Equal(2, ok.ActivePack.PackVersion);
            Assert.Equal(2, CactbotNormalizationPack.LoadEffective(tempDir).PackVersion);

            Assert.True(CactbotNormalizationPackUpdater.IsAllowedPackUri(CactbotNormalizationPackUpdater.DefaultPackUrl));
            Assert.False(CactbotNormalizationPackUpdater.IsAllowedPackUri("https://evil.example/cactbot-normalization.json"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ObserverIgnoresKnownUppercaseWordsDirectionPairsCapsAt200AndHonorsIgnoredTerms()
    {
        var observer = new CactbotTermObserver();
        var config = new TtsNormalizationConfig
        {
            TrackUnhandledCactbotTerms = true,
            IgnoredTerms = ["SKIP"],
        };

        observer.Observe("Get YOU OUT now, N/S S/SW E/W SKIP, watch XYZ and XYZ!", config);
        var snapshot = observer.GetSnapshot();
        Assert.Single(snapshot);
        Assert.Equal("XYZ", snapshot[0].Term);
        Assert.Equal(2, snapshot[0].Count);

        var t0 = DateTimeOffset.UtcNow;
        for (var i = 0; i < 230; i++)
        {
            var token = $"{(char)('A' + (i / 26))}{(char)('A' + (i % 26))}Z";
            observer.Observe(token, config, t0.AddSeconds(i));
        }

        Assert.Equal(CactbotTermObserver.MaxTrackedTerms, observer.GetSnapshot().Count);
    }

    private sealed class StubHandler(string body, Uri? finalUri = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (finalUri is not null)
            {
                request.RequestUri = finalUri;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
