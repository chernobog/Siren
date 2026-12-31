using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Siren.Core.Security;

namespace Siren.Core.Ipc;

public enum CactbotScriptInstallState
{
    NotInstalled = 0,
    InstalledUpToDate = 1,
    InstalledOutOfDate = 2,
    InstalledLegacyManual = 3,
    InvalidTarget = 4,
    Error = 5,
}

public sealed record CactbotTargetDirectoryResolution(
    string? TargetDirectory,
    string? TargetFilePath,
    string? HostPathHint,
    bool IinactConfigDetected,
    string SourceDescription,
    string? ErrorMessage = null);

public sealed record CactbotScriptInstallStatus(
    CactbotScriptInstallState State,
    CactbotTargetDirectoryResolution Resolution,
    string Message);

public sealed record CactbotScriptActionResult(
    bool Success,
    string Message,
    CactbotScriptInstallStatus Status);

public static class CactbotUserScriptInstaller
{
    public const string TargetFileName = "raidboss.js";
    public const int MaxExistingFileBytes = 512 * 1024;
    public const int MaxOverlayConfigBytes = 2 * 1024 * 1024;

    private const string OverlayConfigFileName = "RainbowMage.OverlayPlugin.config.json";
    private const string LegacySnippetComment = "// Siren local TTS bridge for Cactbot + IINACT";
    private const string LegacySnippetTokenHeader = "X-Siren-Token";

    public static string? FormatHostPathHint(string? path, bool isWineEnvironment)
    {
        if (!isWineEnvironment || string.IsNullOrEmpty(path))
        {
            return null;
        }

        if (path.StartsWith(@"Z:\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("Z:/", StringComparison.OrdinalIgnoreCase))
        {
            return "/" + path[3..].Replace('\\', '/').TrimStart('/');
        }

        return null;
    }

    public static string TranslatePosixPathForWine(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        if (path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal))
        {
            return @"Z:\" + path.TrimStart('/').Replace('/', '\\');
        }

        return path;
    }

    private static bool IsWinePosixZRootAvailable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // Linux Wine / Proton markers and macOS (XIV on Mac) Wine markers.
        return File.Exists(@"Z:\etc\os-release")
               || (Directory.Exists(@"Z:\home") && Directory.Exists(@"Z:\usr"))
               || File.Exists(@"Z:\System\Library\CoreServices\SystemVersion.plist")
               || (Directory.Exists(@"Z:\Users") && Directory.Exists(@"Z:\Applications"));
    }

    public static CactbotTargetDirectoryResolution ResolveTargetDirectory(
        string sirenConfigDirectory,
        string? customUserDirectory = null,
        bool? treatZDriveAsPosixRoot = null)
    {
        var useWineZ = treatZDriveAsPosixRoot ?? IsWinePosixZRootAvailable();

        if (!string.IsNullOrWhiteSpace(customUserDirectory))
        {
            return ResolveExplicitDirectory(customUserDirectory, useWineZ, "Custom directory override");
        }

        try
        {
            SafeFileHelper.EnsureNotUncPath(sirenConfigDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            return InvalidResolution("Auto-detection", TextSanitizer.SanitizeText(ex.Message));
        }

        if (!Path.IsPathFullyQualified(sirenConfigDirectory))
        {
            return InvalidResolution("Auto-detection", "Siren config directory must be an absolute path.");
        }

        var trimmedSiren = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sirenConfigDirectory));
        var pluginConfigsDir = Path.GetDirectoryName(trimmedSiren);
        if (string.IsNullOrEmpty(pluginConfigsDir))
        {
            return InvalidResolution("Auto-detection", "Could not locate Dalamud pluginConfigs directory.");
        }

        var (iinactDir, iinactDetected) = FindSiblingIinactDirectory(pluginConfigsDir);

        if (iinactDetected)
        {
            var overlayConfigPath = Path.Combine(iinactDir, OverlayConfigFileName);
            var configuredUserDir = TryReadCactbotUserDirectory(overlayConfigPath);
            if (!string.IsNullOrWhiteSpace(configuredUserDir))
            {
                return ResolveExplicitDirectory(
                    configuredUserDir,
                    useWineZ,
                    "Detected from IINACT CactbotUserDirectory setting");
            }
        }

        var userDir = Path.Combine(iinactDir, "cactbot_user");
        try
        {
            var targetFile = SafeFileHelper.ResolveContainedPath(userDir, TargetFileName);
            var source = iinactDetected
                ? "Auto-detected from IINACT plugin config"
                : "Default IINACT plugin config path (IINACT folder not found yet)";
            return new CactbotTargetDirectoryResolution(
                userDir,
                targetFile,
                FormatHostPathHint(targetFile, useWineZ),
                iinactDetected,
                source);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            return InvalidResolution("Auto-detection", TextSanitizer.SanitizeText(ex.Message));
        }
    }

    public static CactbotScriptInstallStatus InspectInstallation(
        string sirenConfigDirectory,
        int port,
        string authToken,
        string? customUserDirectory = null)
    {
        var resolution = ResolveTargetDirectory(sirenConfigDirectory, customUserDirectory);
        if (!string.IsNullOrEmpty(resolution.ErrorMessage)
            || string.IsNullOrEmpty(resolution.TargetDirectory)
            || string.IsNullOrEmpty(resolution.TargetFilePath))
        {
            return new CactbotScriptInstallStatus(
                CactbotScriptInstallState.InvalidTarget,
                resolution,
                resolution.ErrorMessage ?? "Could not resolve a valid cactbot_user target directory.");
        }

        try
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(resolution.TargetDirectory);
            SafeFileHelper.EnsureNotSymlink(resolution.TargetFilePath);

            if (!File.Exists(resolution.TargetFilePath))
            {
                return new CactbotScriptInstallStatus(
                    CactbotScriptInstallState.NotInstalled,
                    resolution,
                    "Not installed yet. Click 'Install / Update raidboss.js' to configure Cactbot automatically.");
            }

            var bytes = SafeFileHelper.ReadBytesBounded(resolution.TargetFilePath, MaxExistingFileBytes);
            var content = Encoding.UTF8.GetString(bytes);

            var hasManagedBlock = TryFindManagedBlock(content, out var blockStart, out var blockEnd, out var markerError);
            if (!string.IsNullOrEmpty(markerError))
            {
                return new CactbotScriptInstallStatus(
                    CactbotScriptInstallState.Error,
                    resolution,
                    markerError);
            }

            if (hasManagedBlock)
            {
                if (string.IsNullOrWhiteSpace(authToken))
                {
                    return new CactbotScriptInstallStatus(
                        CactbotScriptInstallState.InstalledOutOfDate,
                        resolution,
                        "Installed, but no local bridge token is configured yet.");
                }

                var installedBlock = NormalizeLf(content[blockStart..blockEnd]).TrimEnd('\n');
                var expectedBlock = NormalizeLf(CactbotTtsBridgeServer.BuildRaidbossUserScript(port, authToken)).TrimEnd('\n');
                var installedBytes = Encoding.UTF8.GetBytes(installedBlock);
                var expectedBytes = Encoding.UTF8.GetBytes(expectedBlock);

                if (CryptographicOperations.FixedTimeEquals(installedBytes, expectedBytes))
                {
                    return new CactbotScriptInstallStatus(
                        CactbotScriptInstallState.InstalledUpToDate,
                        resolution,
                        "Installed in raidboss.js and up to date with current port & token.");
                }

                return new CactbotScriptInstallStatus(
                    CactbotScriptInstallState.InstalledOutOfDate,
                    resolution,
                    "Installed in raidboss.js, but script, port, or token changed — click 'Install / Update raidboss.js'.");
            }

            if (ContainsLegacyManualSnippet(content))
            {
                return new CactbotScriptInstallStatus(
                    CactbotScriptInstallState.InstalledLegacyManual,
                    resolution,
                    "Found a manually pasted Siren snippet without managed markers. Remove the old snippet before auto-installing to avoid duplicate callouts.");
            }

            return new CactbotScriptInstallStatus(
                CactbotScriptInstallState.NotInstalled,
                resolution,
                "Existing raidboss.js found; your custom code will be preserved when installing.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return new CactbotScriptInstallStatus(
                CactbotScriptInstallState.Error,
                resolution,
                TextSanitizer.SanitizeError(ex.Message, authToken));
        }
    }

    public static CactbotScriptActionResult InstallOrUpdate(
        string sirenConfigDirectory,
        int port,
        string authToken,
        string? customUserDirectory = null)
    {
        var resolution = ResolveTargetDirectory(sirenConfigDirectory, customUserDirectory);
        if (!string.IsNullOrEmpty(resolution.ErrorMessage)
            || string.IsNullOrEmpty(resolution.TargetDirectory)
            || string.IsNullOrEmpty(resolution.TargetFilePath))
        {
            var status = new CactbotScriptInstallStatus(
                CactbotScriptInstallState.InvalidTarget,
                resolution,
                resolution.ErrorMessage ?? "Could not resolve a valid cactbot_user target directory.");
            return new CactbotScriptActionResult(false, status.Message, status);
        }

        string validatedToken;
        try
        {
            if (port is < CactbotTtsBridgeServer.MinPort or > CactbotTtsBridgeServer.MaxPort)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(port),
                    $"Port must be between {CactbotTtsBridgeServer.MinPort} and {CactbotTtsBridgeServer.MaxPort}.");
            }

            if (string.IsNullOrWhiteSpace(authToken))
            {
                throw new ArgumentException("Cactbot bridge token must not be empty.", nameof(authToken));
            }

            validatedToken = TextSanitizer.ValidateHeaderSecret(authToken, "Cactbot bridge token");
        }
        catch (Exception ex) when (ex is ArgumentException)
        {
            var msg = TextSanitizer.SanitizeError(ex.Message, authToken);
            var status = new CactbotScriptInstallStatus(CactbotScriptInstallState.Error, resolution, msg);
            return new CactbotScriptActionResult(false, msg, status);
        }

        try
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(resolution.TargetDirectory);
            SafeFileHelper.EnsureNotSymlink(resolution.TargetFilePath);

            var expectedLf = NormalizeLf(CactbotTtsBridgeServer.BuildRaidbossUserScript(port, validatedToken)).TrimEnd('\n');
            string updatedContent;

            if (File.Exists(resolution.TargetFilePath))
            {
                var existingBytes = SafeFileHelper.ReadBytesBounded(resolution.TargetFilePath, MaxExistingFileBytes);
                var existing = Encoding.UTF8.GetString(existingBytes);
                var newline = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var expectedBlock = newline == "\r\n" ? expectedLf.Replace("\n", "\r\n", StringComparison.Ordinal) : expectedLf;

                var hasManagedBlock = TryFindManagedBlock(existing, out var blockStart, out var blockEnd, out var markerError);
                if (!string.IsNullOrEmpty(markerError))
                {
                    var errStatus = new CactbotScriptInstallStatus(CactbotScriptInstallState.Error, resolution, markerError);
                    return new CactbotScriptActionResult(false, markerError, errStatus);
                }

                if (hasManagedBlock)
                {
                    var prefix = existing[..blockStart];
                    var suffix = existing[blockEnd..];
                    updatedContent = prefix + expectedBlock + suffix;
                    if (!updatedContent.EndsWith('\n'))
                    {
                        updatedContent += newline;
                    }
                }
                else
                {
                    if (ContainsLegacyManualSnippet(existing))
                    {
                        const string legacyMsg = "Found a manually pasted Siren snippet without managed markers. Remove the old snippet before auto-installing to avoid duplicate callouts.";
                        var legacyStatus = new CactbotScriptInstallStatus(CactbotScriptInstallState.InstalledLegacyManual, resolution, legacyMsg);
                        return new CactbotScriptActionResult(false, legacyMsg, legacyStatus);
                    }

                    updatedContent = string.IsNullOrWhiteSpace(existing)
                        ? expectedBlock + newline
                        : existing.TrimEnd('\r', '\n') + newline + newline + expectedBlock + newline;
                }
            }
            else
            {
                updatedContent = expectedLf + "\n";
            }

            SafeFileHelper.AtomicWriteBytes(resolution.TargetFilePath, Encoding.UTF8.GetBytes(updatedContent));

            var refreshed = InspectInstallation(sirenConfigDirectory, port, validatedToken, customUserDirectory);
            return new CactbotScriptActionResult(
                true,
                "Installed/updated Siren bridge in raidboss.js. Reload your Cactbot overlay to apply.",
                refreshed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            var msg = TextSanitizer.SanitizeError(ex.Message, validatedToken);
            var status = new CactbotScriptInstallStatus(CactbotScriptInstallState.Error, resolution, msg);
            return new CactbotScriptActionResult(false, msg, status);
        }
    }

    public static CactbotScriptActionResult Uninstall(
        string sirenConfigDirectory,
        int port,
        string authToken,
        string? customUserDirectory = null)
    {
        var resolution = ResolveTargetDirectory(sirenConfigDirectory, customUserDirectory);
        if (!string.IsNullOrEmpty(resolution.ErrorMessage)
            || string.IsNullOrEmpty(resolution.TargetDirectory)
            || string.IsNullOrEmpty(resolution.TargetFilePath))
        {
            var status = new CactbotScriptInstallStatus(
                CactbotScriptInstallState.InvalidTarget,
                resolution,
                resolution.ErrorMessage ?? "Could not resolve a valid cactbot_user target directory.");
            return new CactbotScriptActionResult(false, status.Message, status);
        }

        try
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(resolution.TargetDirectory);
            SafeFileHelper.EnsureNotSymlink(resolution.TargetFilePath);

            if (!File.Exists(resolution.TargetFilePath))
            {
                var missingStatus = InspectInstallation(sirenConfigDirectory, port, authToken, customUserDirectory);
                return new CactbotScriptActionResult(true, "raidboss.js does not exist (nothing to remove).", missingStatus);
            }

            var existingBytes = SafeFileHelper.ReadBytesBounded(resolution.TargetFilePath, MaxExistingFileBytes);
            var existing = Encoding.UTF8.GetString(existingBytes);
            var newline = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            var hasManagedBlock = TryFindManagedBlock(existing, out var blockStart, out var blockEnd, out var markerError);
            if (!string.IsNullOrEmpty(markerError))
            {
                var errStatus = new CactbotScriptInstallStatus(CactbotScriptInstallState.Error, resolution, markerError);
                return new CactbotScriptActionResult(false, markerError, errStatus);
            }

            if (!hasManagedBlock)
            {
                const string notFoundMsg = "No Siren-managed block found in raidboss.js (file left untouched).";
                var currentStatus = InspectInstallation(sirenConfigDirectory, port, authToken, customUserDirectory);
                return new CactbotScriptActionResult(false, notFoundMsg, currentStatus);
            }

            var before = existing[..blockStart].TrimEnd('\r', '\n');
            var after = existing[blockEnd..].TrimStart('\r', '\n');

            if (string.IsNullOrWhiteSpace(before) && string.IsNullOrWhiteSpace(after))
            {
                SafeFileHelper.EnsureNotSymlink(resolution.TargetFilePath);
                File.Delete(resolution.TargetFilePath);
                var deletedStatus = InspectInstallation(sirenConfigDirectory, port, authToken, customUserDirectory);
                return new CactbotScriptActionResult(true, "Removed Siren bridge and deleted empty raidboss.js.", deletedStatus);
            }

            string merged;
            if (string.IsNullOrWhiteSpace(before))
            {
                merged = after.TrimEnd('\r', '\n') + newline;
            }
            else if (string.IsNullOrWhiteSpace(after))
            {
                merged = before + newline;
            }
            else
            {
                merged = before + newline + newline + after.TrimEnd('\r', '\n') + newline;
            }

            SafeFileHelper.AtomicWriteBytes(resolution.TargetFilePath, Encoding.UTF8.GetBytes(merged));
            var refreshed = InspectInstallation(sirenConfigDirectory, port, authToken, customUserDirectory);
            return new CactbotScriptActionResult(
                true,
                "Removed Siren bridge from raidboss.js (your other custom code was preserved).",
                refreshed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            var msg = TextSanitizer.SanitizeError(ex.Message, authToken);
            var status = new CactbotScriptInstallStatus(CactbotScriptInstallState.Error, resolution, msg);
            return new CactbotScriptActionResult(false, msg, status);
        }
    }

    private static CactbotTargetDirectoryResolution ResolveExplicitDirectory(
        string rawPath,
        bool useWineZ,
        string sourceDescription)
    {
        var candidate = rawPath.Trim();
        try
        {
            SafeFileHelper.EnsureNotUncPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            return InvalidResolution(sourceDescription, TextSanitizer.SanitizeText(ex.Message));
        }

        if (candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidResolution(
                sourceDescription,
                sourceDescription.Contains("CactbotUserDirectory", StringComparison.Ordinal)
                    ? "Cactbot is configured with a remote HTTP user directory; local raidboss.js installation is not supported."
                    : "Remote HTTP URLs cannot be written locally.");
        }

        if (candidate.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var fileUri)
                || !fileUri.IsFile
                || fileUri.IsUnc)
            {
                return InvalidResolution(sourceDescription, "Invalid or unsupported file:// directory URI.");
            }

            candidate = fileUri.LocalPath;
            try
            {
                SafeFileHelper.EnsureNotUncPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
            {
                return InvalidResolution(sourceDescription, TextSanitizer.SanitizeText(ex.Message));
            }
        }

        if (useWineZ && OperatingSystem.IsWindows()
            && candidate.StartsWith('/')
            && !candidate.StartsWith("//", StringComparison.Ordinal))
        {
            candidate = TranslatePosixPathForWine(candidate);
        }

        if (!Path.IsPathFullyQualified(candidate))
        {
            return InvalidResolution(sourceDescription, "Custom directory must be an absolute path.");
        }

        try
        {
            var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            var targetFile = SafeFileHelper.ResolveContainedPath(fullDir, TargetFileName);
            return new CactbotTargetDirectoryResolution(
                fullDir,
                targetFile,
                FormatHostPathHint(targetFile, useWineZ),
                Directory.Exists(fullDir),
                sourceDescription);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        {
            return InvalidResolution(sourceDescription, TextSanitizer.SanitizeText(ex.Message));
        }
    }

    private static (string DirectoryPath, bool Exists) FindSiblingIinactDirectory(string pluginConfigsDir)
    {
        var exact = Path.Combine(pluginConfigsDir, "IINACT");
        if (Directory.Exists(exact))
        {
            return (exact, true);
        }

        if (Directory.Exists(pluginConfigsDir))
        {
            try
            {
                string? iinactExMatch = null;
                foreach (var dir in Directory.EnumerateDirectories(pluginConfigsDir))
                {
                    var name = Path.GetFileName(dir);
                    if (string.Equals(name, "IINACT", StringComparison.OrdinalIgnoreCase))
                    {
                        return (dir, true);
                    }

                    if (iinactExMatch is null && string.Equals(name, "IINACTEx", StringComparison.OrdinalIgnoreCase))
                    {
                        iinactExMatch = dir;
                    }
                }

                if (iinactExMatch is not null)
                {
                    return (iinactExMatch, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fall back to default path.
            }
        }

        return (exact, false);
    }

    private static string? TryReadCactbotUserDirectory(string overlayConfigPath)
    {
        try
        {
            if (!File.Exists(overlayConfigPath))
            {
                return null;
            }

            var bytes = SafeFileHelper.ReadBytesBounded(overlayConfigPath, MaxOverlayConfigBytes);
            ReadOnlyMemory<byte> jsonPayload = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
                ? bytes.AsMemory(3)
                : bytes.AsMemory();
            using var doc = JsonDocument.Parse(jsonPayload);
            if (!doc.RootElement.TryGetProperty("EventSourceConfigs", out var esConfigs)
                || esConfigs.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!esConfigs.TryGetProperty("CactbotESConfig", out var cactbotCfg)
                || cactbotCfg.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!cactbotCfg.TryGetProperty("OverlayData", out var overlayData)
                || overlayData.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!overlayData.TryGetProperty("options", out var options)
                || options.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!options.TryGetProperty("general", out var general)
                || general.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!general.TryGetProperty("CactbotUserDirectory", out var userDirProp)
                || userDirProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var raw = userDirProp.GetString();
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private static bool TryFindManagedBlock(
        string content,
        out int blockStart,
        out int blockEnd,
        out string? errorMessage)
    {
        blockStart = -1;
        blockEnd = -1;
        errorMessage = null;

        var firstStart = content.IndexOf(CactbotTtsBridgeServer.ScriptStartMarker, StringComparison.Ordinal);
        var firstEnd = content.IndexOf(CactbotTtsBridgeServer.ScriptEndMarker, StringComparison.Ordinal);

        if (firstStart < 0 && firstEnd < 0)
        {
            return false;
        }

        if (firstStart < 0 || firstEnd < 0 || firstEnd < firstStart)
        {
            errorMessage = "Existing raidboss.js has an incomplete or duplicate Siren marker block; remove it manually before installing.";
            return false;
        }

        var secondStart = content.IndexOf(
            CactbotTtsBridgeServer.ScriptStartMarker,
            firstStart + CactbotTtsBridgeServer.ScriptStartMarker.Length,
            StringComparison.Ordinal);
        var secondEnd = content.IndexOf(
            CactbotTtsBridgeServer.ScriptEndMarker,
            firstEnd + CactbotTtsBridgeServer.ScriptEndMarker.Length,
            StringComparison.Ordinal);

        if (secondStart >= 0 || secondEnd >= 0)
        {
            errorMessage = "Existing raidboss.js has an incomplete or duplicate Siren marker block; remove it manually before installing.";
            return false;
        }

        var lineStart = content.LastIndexOf('\n', firstStart);
        blockStart = lineStart < 0 ? 0 : lineStart + 1;

        var lineEnd = content.IndexOf('\n', firstEnd + CactbotTtsBridgeServer.ScriptEndMarker.Length);
        if (lineEnd < 0)
        {
            blockEnd = content.Length;
        }
        else
        {
            blockEnd = lineEnd > 0 && content[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
        }

        return true;
    }

    private static bool ContainsLegacyManualSnippet(string content) =>
        content.Contains(LegacySnippetTokenHeader, StringComparison.Ordinal)
        || content.Contains(LegacySnippetComment, StringComparison.Ordinal);

    private static string NormalizeLf(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static CactbotTargetDirectoryResolution InvalidResolution(string sourceDescription, string errorMessage) =>
        new(null, null, null, false, sourceDescription, errorMessage);
}
