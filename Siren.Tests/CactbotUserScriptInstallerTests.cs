using System.Text;
using System.Text.Json;
using Siren.Core.Ipc;
using Xunit;

namespace Siren.Tests;

public sealed class CactbotUserScriptInstallerTests : IDisposable
{
    private readonly string rootDir;
    private readonly string pluginConfigsDir;
    private readonly string sirenConfigDir;
    private readonly string iinactConfigDir;

    public CactbotUserScriptInstallerTests()
    {
        rootDir = Path.Combine(Path.GetTempPath(), $"siren-cactbot-inst-{Guid.NewGuid():N}");
        pluginConfigsDir = Path.Combine(rootDir, "pluginConfigs");
        sirenConfigDir = Path.Combine(pluginConfigsDir, "Siren");
        iinactConfigDir = Path.Combine(pluginConfigsDir, "IINACT");
        Directory.CreateDirectory(sirenConfigDir);
        Directory.CreateDirectory(iinactConfigDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(rootDir))
        {
            Directory.Delete(rootDir, recursive: true);
        }
    }

    [Fact]
    public void ResolveTargetDirectory_AutoDetectsSiblingIinactAndOverlayConfig()
    {
        // Default sibling IINACT/cactbot_user detection.
        var defaultRes = CactbotUserScriptInstaller.ResolveTargetDirectory(sirenConfigDir);
        Assert.Null(defaultRes.ErrorMessage);
        Assert.True(defaultRes.IinactConfigDetected);
        Assert.Equal(Path.Combine(iinactConfigDir, "cactbot_user"), defaultRes.TargetDirectory);
        Assert.Equal(Path.Combine(iinactConfigDir, "cactbot_user", "raidboss.js"), defaultRes.TargetFilePath);

        // Plain custom path in RainbowMage.OverlayPlugin.config.json.
        var customDir = Path.Combine(rootDir, "custom-cactbot-user");
        Directory.CreateDirectory(customDir);
        WriteOverlayConfig(customDir);
        var plainRes = CactbotUserScriptInstaller.ResolveTargetDirectory(sirenConfigDir);
        Assert.Null(plainRes.ErrorMessage);
        Assert.Equal(customDir, plainRes.TargetDirectory);
        Assert.Contains("CactbotUserDirectory", plainRes.SourceDescription, StringComparison.Ordinal);

        // file:// URI in CactbotUserDirectory.
        WriteOverlayConfig(new Uri(customDir).AbsoluteUri);
        var fileUriRes = CactbotUserScriptInstaller.ResolveTargetDirectory(sirenConfigDir);
        Assert.Null(fileUriRes.ErrorMessage);
        Assert.Equal(customDir, fileUriRes.TargetDirectory);

        // Remote HTTP URL is rejected.
        WriteOverlayConfig("https://example.com/cactbot_user");
        var remoteRes = CactbotUserScriptInstaller.ResolveTargetDirectory(sirenConfigDir);
        Assert.NotNull(remoteRes.ErrorMessage);
        Assert.Null(remoteRes.TargetFilePath);
        Assert.Contains("remote HTTP", remoteRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HostAndWinePathHelpers_TranslateCleanlyAndGateOnWine()
    {
        Assert.Equal(
            "/home/user/.xlcore/pluginConfigs/IINACT/cactbot_user/raidboss.js",
            CactbotUserScriptInstaller.FormatHostPathHint(@"Z:\home\user\.xlcore\pluginConfigs\IINACT\cactbot_user\raidboss.js", isWineEnvironment: true));
        Assert.Equal(
            "/Users/alice/Library/Application Support/XIV on Mac/pluginConfigs/IINACT/cactbot_user/raidboss.js",
            CactbotUserScriptInstaller.FormatHostPathHint(@"Z:\Users\alice\Library\Application Support\XIV on Mac\pluginConfigs\IINACT\cactbot_user\raidboss.js", isWineEnvironment: true));
        Assert.Equal(
            "/var/app/raidboss.js",
            CactbotUserScriptInstaller.FormatHostPathHint("z:/var/app/raidboss.js", isWineEnvironment: true));
        Assert.Null(CactbotUserScriptInstaller.FormatHostPathHint(@"Z:\Games\XIVLauncher\pluginConfigs\IINACT\cactbot_user\raidboss.js", isWineEnvironment: false));
        Assert.Null(CactbotUserScriptInstaller.FormatHostPathHint(@"C:\Users\me\raidboss.js", isWineEnvironment: true));

        Assert.Equal(
            @"Z:\home\user\.xlcore\pluginConfigs\IINACT\cactbot_user",
            CactbotUserScriptInstaller.TranslatePosixPathForWine("/home/user/.xlcore/pluginConfigs/IINACT/cactbot_user"));
        Assert.Equal(
            @"Z:\Users\alice\cactbot_user",
            CactbotUserScriptInstaller.TranslatePosixPathForWine("/Users/alice/cactbot_user"));
        Assert.Equal("//server/share", CactbotUserScriptInstaller.TranslatePosixPathForWine("//server/share"));
    }

    [Fact]
    public void InstallUpdateUninstall_FullLifecycleAndPreservesUserCode()
    {
        var token1 = CactbotTtsBridgeServer.GenerateAuthToken();
        var token2 = CactbotTtsBridgeServer.GenerateAuthToken();

        var initial = CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token1);
        Assert.Equal(CactbotScriptInstallState.NotInstalled, initial.State);

        // Fresh install.
        var install = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token1);
        Assert.True(install.Success);
        Assert.Equal(CactbotScriptInstallState.InstalledUpToDate, install.Status.State);

        var scriptPath = install.Status.Resolution.TargetFilePath!;
        var content = File.ReadAllText(scriptPath);
        Assert.Contains(CactbotTtsBridgeServer.ScriptStartMarker, content, StringComparison.Ordinal);
        Assert.Contains(CactbotTtsBridgeServer.ScriptEndMarker, content, StringComparison.Ordinal);
        Assert.Contains("http://127.0.0.1:47621/speak", content, StringComparison.Ordinal);
        Assert.Contains(token1, content, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(scriptPath);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }

        // Port or token change reports out-of-date.
        Assert.Equal(
            CactbotScriptInstallState.InstalledOutOfDate,
            CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47622, token1).State);
        Assert.Equal(
            CactbotScriptInstallState.InstalledOutOfDate,
            CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token2).State);

        // Update in place without duplicating markers.
        var updated = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47622, token2);
        Assert.True(updated.Success);
        Assert.Equal(CactbotScriptInstallState.InstalledUpToDate, updated.Status.State);
        var updatedText = File.ReadAllText(scriptPath);
        Assert.Equal(1, CountOccurrences(updatedText, CactbotTtsBridgeServer.ScriptStartMarker));
        Assert.Equal(1, CountOccurrences(updatedText, CactbotTtsBridgeServer.ScriptEndMarker));
        Assert.Contains("http://127.0.0.1:47622/speak", updatedText, StringComparison.Ordinal);
        Assert.Contains(token2, updatedText, StringComparison.Ordinal);
        Assert.DoesNotContain(token1, updatedText, StringComparison.Ordinal);

        // Uninstall deletes empty file when only Siren block existed.
        var removedEmpty = CactbotUserScriptInstaller.Uninstall(sirenConfigDir, 47622, token2);
        Assert.True(removedEmpty.Success);
        Assert.False(File.Exists(scriptPath));
        Assert.Equal(CactbotScriptInstallState.NotInstalled, removedEmpty.Status.State);

        // Preserve user JS before & after across install, update, and uninstall (CRLF preserved).
        const string userBefore = "// user header\r\nOptions.SpokenAlertsEnabled = true;";
        const string userAfter = "// user footer\r\nOptions.SoundVolume = 0.8;";
        File.WriteAllText(scriptPath, $"{userBefore}\r\n{userAfter}\r\n", Encoding.UTF8);

        var withUser = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token1);
        Assert.True(withUser.Success);
        var withUserContent = File.ReadAllText(scriptPath);
        Assert.Contains(userBefore, withUserContent, StringComparison.Ordinal);
        Assert.Contains(userAfter, withUserContent, StringComparison.Ordinal);
        Assert.Contains("\r\n", withUserContent, StringComparison.Ordinal);

        // Splice custom code after the managed block and verify update + uninstall keep both sides.
        File.WriteAllText(scriptPath, withUserContent + "\r\n" + userAfter + "\r\n", Encoding.UTF8);
        var updatedWithUser = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47623, token2);
        Assert.True(updatedWithUser.Success);
        var updatedWithUserText = File.ReadAllText(scriptPath);
        Assert.Contains(userBefore, updatedWithUserText, StringComparison.Ordinal);
        Assert.Contains(userAfter, updatedWithUserText, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(updatedWithUserText, CactbotTtsBridgeServer.ScriptStartMarker));

        var uninstalledWithUser = CactbotUserScriptInstaller.Uninstall(sirenConfigDir, 47623, token2);
        Assert.True(uninstalledWithUser.Success);
        Assert.True(File.Exists(scriptPath));
        var remaining = File.ReadAllText(scriptPath);
        Assert.Contains(userBefore, remaining, StringComparison.Ordinal);
        Assert.Contains(userAfter, remaining, StringComparison.Ordinal);
        Assert.DoesNotContain(CactbotTtsBridgeServer.ScriptStartMarker, remaining, StringComparison.Ordinal);
        Assert.DoesNotContain(token2, remaining, StringComparison.Ordinal);
    }

    [Fact]
    public void Adversarial_RejectsSymlinksTraversalUncOversizeCorruptAndLegacy()
    {
        var token = CactbotTtsBridgeServer.GenerateAuthToken();
        var userDir = Path.Combine(iinactConfigDir, "cactbot_user");
        Directory.CreateDirectory(userDir);
        var raidbossPath = Path.Combine(userDir, "raidboss.js");

        // UNC, control characters, relative path, and HTTP URL rejected.
        Assert.Equal(CactbotScriptInstallState.InvalidTarget, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token, @"\\server\share").State);
        Assert.Equal(CactbotScriptInstallState.InvalidTarget, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token, "/tmp/bad\npath").State);
        Assert.Equal(CactbotScriptInstallState.InvalidTarget, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token, "../escape").State);
        Assert.False(CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token, "https://evil.example.com").Success);

        // Oversized file rejected cleanly without modifying file.
        var bigContent = new string('a', CactbotUserScriptInstaller.MaxExistingFileBytes + 10);
        File.WriteAllText(raidbossPath, bigContent);
        Assert.Equal(CactbotScriptInstallState.Error, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token).State);
        Assert.False(CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token).Success);
        Assert.Equal(bigContent.Length, new FileInfo(raidbossPath).Length);

        // Corrupt incomplete marker block fails closed without modifying file.
        const string incomplete = "// >>> SIREN CACTBOT BRIDGE START (managed by Siren - do not edit this block)\nconst x = 1;\n";
        File.WriteAllText(raidbossPath, incomplete);
        Assert.Equal(CactbotScriptInstallState.Error, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token).State);
        var corruptInstall = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token);
        Assert.False(corruptInstall.Success);
        Assert.Equal(incomplete, File.ReadAllText(raidbossPath));
        Assert.False(CactbotUserScriptInstaller.Uninstall(sirenConfigDir, 47621, token).Success);

        // Duplicate start markers fail closed.
        var duplicate = $"{CactbotTtsBridgeServer.ScriptStartMarker}\n{CactbotTtsBridgeServer.ScriptStartMarker}\n{CactbotTtsBridgeServer.ScriptEndMarker}\n";
        File.WriteAllText(raidbossPath, duplicate);
        Assert.Equal(CactbotScriptInstallState.Error, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token).State);
        Assert.False(CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token).Success);

        // Legacy manual snippet detected and auto-install refused to prevent duplicate callouts.
        const string legacy = "// Siren local TTS bridge for Cactbot + IINACT\nheaders: { 'X-Siren-Token': 'old' }\n";
        File.WriteAllText(raidbossPath, legacy);
        Assert.Equal(CactbotScriptInstallState.InstalledLegacyManual, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token).State);
        var legacyRes = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token);
        Assert.False(legacyRes.Success);
        Assert.Equal(legacy, File.ReadAllText(raidbossPath));
        Assert.DoesNotContain(token, legacyRes.Message, StringComparison.Ordinal);

        // Invalid token containing CR/LF never leaks in error message.
        var badToken = $"bad-{token}\r\nInjected: 1";
        var badTokenRes = CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, badToken);
        Assert.False(badTokenRes.Success);
        Assert.DoesNotContain(token, badTokenRes.Message, StringComparison.Ordinal);

        // Symlinked raidboss.js (live and dangling) and symlinked directory rejected on Unix.
        if (!OperatingSystem.IsWindows())
        {
            var victimPath = Path.Combine(rootDir, "victim.js");
            File.WriteAllText(victimPath, "// untouched\n");
            File.Delete(raidbossPath);
            File.CreateSymbolicLink(raidbossPath, victimPath);

            var symInspect = CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token);
            Assert.Equal(CactbotScriptInstallState.Error, symInspect.State);
            Assert.False(CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token).Success);
            Assert.False(CactbotUserScriptInstaller.Uninstall(sirenConfigDir, 47621, token).Success);
            Assert.Equal("// untouched\n", File.ReadAllText(victimPath));
            Assert.DoesNotContain(token, symInspect.Message, StringComparison.Ordinal);

            // Dangling symlink.
            File.Delete(raidbossPath);
            File.CreateSymbolicLink(raidbossPath, Path.Combine(rootDir, "does-not-exist.js"));
            Assert.Equal(CactbotScriptInstallState.Error, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token).State);
            Assert.False(CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token).Success);
            Assert.False(CactbotUserScriptInstaller.Uninstall(sirenConfigDir, 47621, token).Success);

            // Symlinked cactbot_user directory.
            var realTargetDir = Path.Combine(rootDir, "real-target");
            Directory.CreateDirectory(realTargetDir);
            Directory.Delete(userDir, recursive: true);
            Directory.CreateSymbolicLink(userDir, realTargetDir);

            Assert.Equal(CactbotScriptInstallState.Error, CactbotUserScriptInstaller.InspectInstallation(sirenConfigDir, 47621, token).State);
            Assert.False(CactbotUserScriptInstaller.InstallOrUpdate(sirenConfigDir, 47621, token).Success);
            Assert.False(CactbotUserScriptInstaller.Uninstall(sirenConfigDir, 47621, token).Success);
        }
    }

    private void WriteOverlayConfig(string cactbotUserDir)
    {
        var json = JsonSerializer.Serialize(new
        {
            EventSourceConfigs = new
            {
                CactbotESConfig = new
                {
                    OverlayData = new
                    {
                        options = new
                        {
                            general = new
                            {
                                CactbotUserDirectory = cactbotUserDir,
                            },
                        },
                    },
                },
            },
        });
        File.WriteAllText(Path.Combine(iinactConfigDir, "RainbowMage.OverlayPlugin.config.json"), json, Encoding.UTF8);
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
