using System.Net.Sockets;
using System.Text;
using Siren.Core.Config;
using Siren.Core.Ipc;
using Siren.Core.Models;
using Siren.Core.Security;
using Siren.Core.Tracking;
using Xunit;

namespace Siren.Tests;

public sealed class CactbotIntegrationTests
{
    [Theory]
    [InlineData(0u, false, DutyCategory.OpenWorld)]
    [InlineData(2u, false, DutyCategory.Dungeon)]
    [InlineData(4u, false, DutyCategory.Trial)]
    [InlineData(5u, false, DutyCategory.Raid)]
    [InlineData(37u, false, DutyCategory.Raid)]
    [InlineData(6u, false, DutyCategory.PvP)]
    [InlineData(0u, true, DutyCategory.PvP)]
    [InlineData(28u, false, DutyCategory.Ultimate)]
    [InlineData(21u, false, DutyCategory.DeepOrVariantDungeon)]
    [InlineData(30u, false, DutyCategory.DeepOrVariantDungeon)]
    [InlineData(39u, false, DutyCategory.DeepOrVariantDungeon)]
    [InlineData(26u, false, DutyCategory.FieldOperation)]
    [InlineData(29u, false, DutyCategory.FieldOperation)]
    [InlineData(38u, false, DutyCategory.FieldOperation)]
    [InlineData(99u, false, DutyCategory.OtherDuty)]
    public void ClassifyDutyCategory_MapsAllFfxivContentTypes(uint contentTypeId, bool isPvp, DutyCategory expected)
    {
        Assert.Equal(expected, ZoneContext.ClassifyDutyCategory(contentTypeId, isPvp));
    }

    [Fact]
    public void ZoneFilterEvaluator_HandlesPerZoneHighEndCategoriesPresetAndClear()
    {
        var settings = new SirenSettings();
        var raidZone = new ZoneContext(1234, "AAC Light-heavyweight M1 (Savage)", 5, DutyCategory.Raid, IsHighEndDuty: true);
        var dungeonZone = new ZoneContext(567, "Some Dungeon", 2, DutyCategory.Dungeon, IsHighEndDuty: false);
        var trialZone = new ZoneContext(890, "Some Trial", 4, DutyCategory.Trial, IsHighEndDuty: false);
        var ultimateZone = new ZoneContext(999, "Some Ultimate", 28, DutyCategory.Ultimate, IsHighEndDuty: true);
        var openWorld = new ZoneContext(128, "Limsa Lominsa", 0, DutyCategory.OpenWorld, IsHighEndDuty: false);

        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(raidZone, settings, out _));

        // Per-zone mute takes precedence.
        settings.MutedTerritoryIds.Add(567);
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(dungeonZone, settings, out var zoneReason));
        Assert.Equal("Zone muted", zoneReason);

        // High-end mute.
        settings.MuteInHighEndDutiesOnly = true;
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(raidZone, settings, out var heReason));
        Assert.Equal("High-end duty muted", heReason);
        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(trialZone, settings, out _));

        // Cactbot preset mutes Trials, Raids, Ultimates while leaving Open World / Dungeons alone.
        settings.MuteInHighEndDutiesOnly = false;
        ZoneFilterEvaluator.ApplyCactbotDutyPreset(settings);
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(trialZone, settings, out _));
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(raidZone, settings, out _));
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(ultimateZone, settings, out _));
        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(openWorld, settings, out _));

        // Every individual category mute toggle works.
        settings.MuteInOpenWorld = true;
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(openWorld, settings, out _));
        settings.MuteInDeepAndVariantDungeons = true;
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(new(1, "DD", 21, DutyCategory.DeepOrVariantDungeon, false), settings, out _));
        settings.MuteInFieldOperations = true;
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(new(2, "Bozja", 29, DutyCategory.FieldOperation, false), settings, out _));
        settings.MuteInPvP = true;
        Assert.True(ZoneFilterEvaluator.IsCastTrackingMuted(new(3, "CC", 6, DutyCategory.PvP, false), settings, out _));

        // Clear resets all duty flags and AnnounceInterruptibleOnly.
        settings.AnnounceInterruptibleOnly = true;
        ZoneFilterEvaluator.ClearDutyFilters(settings);
        Assert.False(settings.AnnounceInterruptibleOnly);
        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(trialZone, settings, out _));
        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(raidZone, settings, out _));
        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(ultimateZone, settings, out _));
        Assert.False(ZoneFilterEvaluator.IsCastTrackingMuted(openWorld, settings, out _));
        // Per-zone list stays intact unless explicitly removed.
        Assert.Contains(567u, settings.MutedTerritoryIds);
    }

    [Fact]
    public void CastTracker_HonorsInterruptibleOnlyAndCactbotSuppressionWindow()
    {
        var tracker = new CastTracker();
        var t0 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var nonInt = new CastSnapshot(1, 1, "Boss", 1_000_000, true, true, 100, "Tankbuster", 0, DamageType.Magic, false, 0.2f, 4.0f, "Tank", WatchSourceFlags.Boss);
        var yesInt = new CastSnapshot(2, 2, "Add", 1_000_000, true, true, 101, "Bad Breath", 0, DamageType.Magic, true, 0.2f, 4.0f, "Tank", WatchSourceFlags.Target);

        var settings = new SirenSettings
        {
            AnnounceInterruptibleOnly = true,
            CactbotBridge = new CactbotBridgeConfig
            {
                SuppressCastCalloutsWhileCactbotActive = true,
                CactbotSuppressWindowMilliseconds = 2500,
            },
        };

        var ev1 = tracker.Update([nonInt, yesInt], settings, t0);
        Assert.Single(ev1);
        Assert.Equal(101u, ev1[0].Snapshot.ActionId);
        // Both casts stay visible in ActiveCasts for the overlay.
        Assert.Equal(2, tracker.ActiveCasts.Count);

        // Within suppression window: cast is recorded as muted with "Cactbot active".
        settings.AnnounceInterruptibleOnly = false;
        var laterCast = nonInt with { EntityId = 3, ActionId = 102, ActionName = "Raidwide" };
        var suppressed = tracker.Update([laterCast], settings, t0.AddMilliseconds(1000), lastExternalTtsUtc: t0);
        Assert.Single(suppressed);
        Assert.True(suppressed[0].WasMuted);
        Assert.Equal("Cactbot active", suppressed[0].MuteReason);
        Assert.Equal(string.Empty, suppressed[0].FormattedText);

        // After suppression window expires: casts announce normally again.
        var resumedCast = nonInt with { EntityId = 4, ActionId = 103, ActionName = "Stack" };
        var resumed = tracker.Update([resumedCast], settings, t0.AddMilliseconds(3000), lastExternalTtsUtc: t0);
        Assert.Single(resumed);
        Assert.False(resumed[0].WasMuted);
        Assert.Contains("Stack", resumed[0].FormattedText, StringComparison.Ordinal);
    }

    [Fact]
    public void SirenSettings_ClonePreservesAnnounceEnemyCasts()
    {
        var defaults = new SirenSettings();
        Assert.True(defaults.AnnounceEnemyCasts);

        var ttsOnly = new SirenSettings { AnnounceEnemyCasts = false };
        Assert.False(ttsOnly.Clone().AnnounceEnemyCasts);
        Assert.False(ttsOnly.WithoutSecrets().AnnounceEnemyCasts);
    }

    [Fact]
    public async Task CactbotBridgeServer_AuthenticatesSanitizesHandlesCorsAndEnforcesSecurityBoundaries()
    {
        var spoken = new List<string>();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var limiter = new TokenBucketRateLimiter(capacity: 4, refillPerSecond: 1.0, clock: () => now);
        using var server = new CactbotTtsBridgeServer(
            text => { lock (spoken) spoken.Add(text); },
            limiter,
            () => now);

        var token = CactbotTtsBridgeServer.GenerateAuthToken();
        Assert.True(token.Length >= 48);
        Assert.True(server.Start(0, token, extraAllowedOrigin: "https://custom-cactbot.example.com", allowEphemeralPort: true));
        var port = server.BoundPort;
        Assert.True(port > 0);

        // Script preview must never leak the raw token.
        var script = CactbotTtsBridgeServer.BuildRaidbossUserScript(port, token);
        var preview = CactbotTtsBridgeServer.BuildRedactedScriptPreview(port);
        Assert.Contains($"http://127.0.0.1:{port}/speak", script, StringComparison.Ordinal);
        Assert.Contains(token, script, StringComparison.Ordinal);
        Assert.DoesNotContain(token, preview, StringComparison.Ordinal);

        // Valid POST with X-Siren-Token sanitizes BiDi & control characters.
        var validBody = "{\"text\":\"Move \\u202Eout\\u0007 now\"}";
        var resp1 = await SendRawHttpAsync(
            port,
            $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Type: application/json\r\nX-Siren-Token: {token}\r\nContent-Length: {Encoding.UTF8.GetByteCount(validBody)}\r\n\r\n{validBody}");
        Assert.StartsWith("HTTP/1.1 202", resp1, StringComparison.Ordinal);
        Assert.Equal(1, server.ReceivedCount);
        Assert.Equal(now, server.LastMessageUtc);

        // Valid POST with Authorization: Bearer + allowed custom Origin.
        var bearerBody = "{\"text\":\"Stack\"}";
        var resp2 = await SendRawHttpAsync(
            port,
            $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nOrigin: https://custom-cactbot.example.com\r\nContent-Type: application/json\r\nAuthorization: Bearer {token}\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}");
        Assert.StartsWith("HTTP/1.1 202", resp2, StringComparison.Ordinal);
        Assert.Contains("Access-Control-Allow-Origin: https://custom-cactbot.example.com", resp2, StringComparison.Ordinal);
        Assert.Equal(2, server.ReceivedCount);

        lock (spoken)
        {
            Assert.Equal(["Move out now", "Stack"], spoken);
        }

        // OPTIONS preflight with PNA from overlayplugin.github.io succeeds.
        var preflightOk = await SendRawHttpAsync(
            port,
            $"OPTIONS /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nOrigin: https://overlayplugin.github.io\r\nAccess-Control-Request-Method: POST\r\nAccess-Control-Request-Private-Network: true\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 204", preflightOk, StringComparison.Ordinal);
        Assert.Contains("Access-Control-Allow-Origin: https://overlayplugin.github.io", preflightOk, StringComparison.Ordinal);
        Assert.Contains("Access-Control-Allow-Private-Network: true", preflightOk, StringComparison.Ordinal);

        // OPTIONS preflight from IINACT's default plaintext proxy origin succeeds.
        var iinactPreflight = await SendRawHttpAsync(
            port,
            $"OPTIONS /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nOrigin: http://proxy.iinact.com\r\nAccess-Control-Request-Method: POST\r\nAccess-Control-Request-Private-Network: true\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 204", iinactPreflight, StringComparison.Ordinal);
        Assert.Contains("Access-Control-Allow-Origin: http://proxy.iinact.com", iinactPreflight, StringComparison.Ordinal);

        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("null"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("http://proxy.iinact.com"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("https://proxy.iinact.com"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("http://overlayplugin.github.io"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("http://quisquous.github.io"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("https://custom-cactbot.example.com", "https://custom-cactbot.example.com/"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("http://127.0.0.1:8080"));
        Assert.True(CactbotTtsBridgeServer.IsAllowedOrigin("http://localhost:3000"));
        Assert.False(CactbotTtsBridgeServer.IsAllowedOrigin("http://127.0.0.1:8080/evil"));
        Assert.False(CactbotTtsBridgeServer.IsAllowedOrigin("https://evil.example.com"));

        // Script logs non-sensitive warnings without leaking token in preview.
        Assert.Contains("[Siren TTS]", script, StringComparison.Ordinal);
        Assert.DoesNotContain(token, preview, StringComparison.Ordinal);

        // Adversarial: disallowed Origin -> 403 with no Access-Control-Allow-Origin and recorded diagnostics.
        var evilOrigin = await SendRawHttpAsync(
            port,
            $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nOrigin: https://evil.example.com\r\nX-Siren-Token: {token}\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}");
        Assert.StartsWith("HTTP/1.1 403", evilOrigin, StringComparison.Ordinal);
        Assert.DoesNotContain("Access-Control-Allow-Origin", evilOrigin, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, server.RejectedCount);
        Assert.Equal("https://evil.example.com", server.LastRejectedOrigin);
        Assert.Contains("403 origin_forbidden", server.LastRejectedSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(token, server.LastRejectedSummary, StringComparison.Ordinal);

        // Missing, wrong, and query-string-only tokens -> 401.
        var missingTok = await SendRawHttpAsync(
            port,
            $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}");
        Assert.StartsWith("HTTP/1.1 401", missingTok, StringComparison.Ordinal);

        var wrongTok = await SendRawHttpAsync(
            port,
            $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Siren-Token: wrong\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}");
        Assert.StartsWith("HTTP/1.1 401", wrongTok, StringComparison.Ordinal);

        var queryTok = await SendRawHttpAsync(
            port,
            $"POST /speak?token={token} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}");
        Assert.StartsWith("HTTP/1.1 401", queryTok, StringComparison.Ordinal);
        Assert.Equal(4, server.RejectedCount);
        Assert.Contains("401 unauthorized", server.LastRejectedSummary, StringComparison.Ordinal);
        Assert.Equal(string.Empty, server.LastRejectedOrigin);

        // Wrong path -> 404, wrong method -> 405, Transfer-Encoding -> 400.
        Assert.StartsWith("HTTP/1.1 404", await SendRawHttpAsync(port, $"POST /other HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Length: 0\r\n\r\n"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 405", await SendRawHttpAsync(port, $"GET /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 400", await SendRawHttpAsync(port, $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nTransfer-Encoding: chunked\r\nX-Siren-Token: {token}\r\n\r\n0\r\n\r\n"), StringComparison.Ordinal);

        // Oversized body (> 4096) -> 413.
        Assert.StartsWith("HTTP/1.1 413", await SendRawHttpAsync(port, $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Siren-Token: {token}\r\nContent-Length: {CactbotTtsBridgeServer.MaxBodyBytes + 1}\r\n\r\n"), StringComparison.Ordinal);

        // Oversized headers (> 8192) -> 431.
        var bigHeader = new string('x', CactbotTtsBridgeServer.MaxHeaderBytes + 64);
        Assert.StartsWith("HTTP/1.1 431", await SendRawHttpAsync(port, $"POST /speak HTTP/1.1\r\nX-Big: {bigHeader}\r\n\r\n"), StringComparison.Ordinal);

        // Invalid JSON -> 400 (consumes 3rd token), valid -> 202 (4th token), next -> 429 rate limited.
        Assert.StartsWith("HTTP/1.1 400", await SendRawHttpAsync(port, $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Siren-Token: {token}\r\nContent-Length: 5\r\n\r\n{{bad!"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 202", await SendRawHttpAsync(port, $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Siren-Token: {token}\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}"), StringComparison.Ordinal);
        Assert.StartsWith("HTTP/1.1 429", await SendRawHttpAsync(port, $"POST /speak HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Siren-Token: {token}\r\nContent-Length: {Encoding.UTF8.GetByteCount(bearerBody)}\r\n\r\n{bearerBody}"), StringComparison.Ordinal);

        Assert.Equal(3, server.ReceivedCount);

        // Restarting the bridge clears stale rejected diagnostics.
        Assert.True(server.Start(0, token, extraAllowedOrigin: "https://custom-cactbot.example.com/", allowEphemeralPort: true));
        Assert.Equal(0, server.RejectedCount);
        Assert.Equal(string.Empty, server.LastRejectedSummary);
        Assert.Equal(string.Empty, server.LastRejectedOrigin);
    }

    private static async Task<string> SendRawHttpAsync(int port, string rawRequest)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        await using var stream = client.GetStream();
        var reqBytes = Encoding.UTF8.GetBytes(rawRequest);
        await stream.WriteAsync(reqBytes);
        await stream.FlushAsync();

        using var ms = new MemoryStream();
        var buf = new byte[4096];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buf, cts.Token);
                if (read == 0)
                {
                    break;
                }

                ms.Write(buf, 0, read);
            }
        }
        catch (IOException)
        {
            // Connection reset after server rejected oversized header before draining body.
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
