using Siren.Core.Ipc;
using Xunit;

namespace Siren.Tests;

public sealed class CactbotHealthCheckerTests
{
    [Fact]
    public void ChecksIinactForceGoogleTts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "siren-health-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "IINACT.json"), "{\"ForceGoogleTts\":true}");
            Assert.Equal(HealthCheckSeverity.Warning, CactbotHealthChecker.CheckIinactConfig(tempDir).Severity);

            File.WriteAllText(Path.Combine(tempDir, "IINACT.json"), "{\"ForceGoogleTts\":false}");
            Assert.Equal(HealthCheckSeverity.Ok, CactbotHealthChecker.CheckIinactConfig(tempDir).Severity);

            File.WriteAllText(Path.Combine(tempDir, "IINACT.json"), "{not-json");
            Assert.Equal(HealthCheckSeverity.Info, CactbotHealthChecker.CheckIinactConfig(tempDir).Severity);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ChecksBrowsingwayUrlsAndBuildsFixedUrls()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "siren-bw-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var json = """
                {
                  "Version": 1,
                  "Overlays": [
                    { "Name": "Raidboss Alerts", "Url": "http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?alerts=1&OVERLAY_WS=ws://127.0.0.1:10501/ws" },
                    { "Name": "Good Raidboss", "Url": "http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?alerts=1&SIREN_URL=http://127.0.0.1:47621" }
                  ]
                }
                """;
            File.WriteAllText(Path.Combine(tempDir, "Browsingway.json"), json);

            var items = CactbotHealthChecker.CheckBrowsingwayConfig(tempDir, 47621);
            Assert.Equal(2, items.Count);
            Assert.Equal(HealthCheckSeverity.Warning, items[0].Severity);
            Assert.EndsWith("&SIREN_URL=http://127.0.0.1:47621", items[0].FixedUrl);
            Assert.Equal(HealthCheckSeverity.Ok, items[1].Severity);

            Assert.Equal(
                "http://example.test/raidboss.html?SIREN_URL=http://127.0.0.1:47621#frag",
                CactbotHealthChecker.BuildFixedRaidbossUrl("http://example.test/raidboss.html#frag", 47621));
            Assert.Equal(
                "http://example.test/raidboss.html?alerts=1&SIREN_URL=http://127.0.0.1:49999",
                CactbotHealthChecker.BuildFixedRaidbossUrl("http://example.test/raidboss.html?alerts=1&SIREN_URL=http://127.0.0.1:47621", 49999));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FlagsLegacyBrowsingwayV1Config()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "siren-bw1-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var json = """
                {
                  "Inlays": [
                    { "Name": "Old Raidboss", "Url": "http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?alerts=1" }
                  ]
                }
                """;
            File.WriteAllText(Path.Combine(tempDir, "Browsingway.json"), json);

            var items = CactbotHealthChecker.CheckBrowsingwayConfig(tempDir, 47621);
            Assert.Contains(items, i => i.Severity == HealthCheckSeverity.Warning && i.Message.Contains("1.x", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RejectsSpoofedSirenEndpointsPortPrefixAndNonHttpSchemes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "siren-bw-adv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var json = """
                {
                  "Version": 1,
                  "Overlays": [
                    { "Name": "EvilHost", "Url": "http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?SIREN_URL=http://evil.example/?x=127.0.0.1:4762" },
                    { "Name": "PortPrefix", "Url": "http://proxy.iinact.com/overlay/cactbot/ui/raidboss/raidboss.html?SIREN_URL=http://127.0.0.1:47621" },
                    { "Name": "JsScheme", "Url": "javascript:alert(1)//raidboss.html" }
                  ]
                }
                """;
            File.WriteAllText(Path.Combine(tempDir, "Browsingway.json"), json);

            var items = CactbotHealthChecker.CheckBrowsingwayConfig(tempDir, 4762);
            Assert.Equal(3, items.Count);
            Assert.All(items, i => Assert.Equal(HealthCheckSeverity.Warning, i.Severity));
            Assert.NotNull(items[0].FixedUrl);
            Assert.NotNull(items[1].FixedUrl);
            Assert.Null(items[2].FixedUrl);
            Assert.Null(CactbotHealthChecker.BuildFixedRaidbossUrl("javascript:alert(1)//raidboss.html", 4762));
            Assert.Null(CactbotHealthChecker.BuildFixedRaidbossUrl("http://user:pass@proxy.iinact.com/raidboss.html", 4762));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
