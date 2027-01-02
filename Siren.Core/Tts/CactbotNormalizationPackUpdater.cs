using System.Text;
using Siren.Core.Security;

namespace Siren.Core.Tts;

public sealed record PackUpdateResult(
    bool Success,
    bool Updated,
    string Message,
    CactbotNormalizationPack ActivePack);

public sealed class CactbotNormalizationPackUpdater
{
    public const string CacheFileName = "siren.cactbot-pack.json";
    public const string DefaultPackUrl = "https://raw.githubusercontent.com/chernobog/Siren/main/data/cactbot-normalization.json";
    private const string AllowedHost = "raw.githubusercontent.com";
    private const string AllowedPath = "/chernobog/Siren/main/data/cactbot-normalization.json";

    private readonly HttpClient httpClient;
    private readonly string configDirectory;

    public CactbotNormalizationPackUpdater(HttpClient httpClient, string configDirectory)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.configDirectory = configDirectory ?? throw new ArgumentNullException(nameof(configDirectory));
    }

    public async Task<PackUpdateResult> CheckAndUpdateAsync(
        CactbotNormalizationPack currentPack,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(currentPack);

        if (!IsAllowedPackUri(DefaultPackUrl))
        {
            return new PackUpdateResult(false, false, "Pack URL failed allowlist validation.", currentPack);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        string json;
        try
        {
            using var response = await httpClient.GetAsync(DefaultPackUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is Uri finalUri && !IsAllowedPackUri(finalUri.AbsoluteUri))
            {
                return new PackUpdateResult(false, false, "Pack response redirected to a disallowed host.", currentPack);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new PackUpdateResult(false, false, $"Pack update check failed (HTTP {(int)response.StatusCode}).", currentPack);
            }

            if (response.Content.Headers.ContentLength is long cl && cl > CactbotNormalizationPack.MaxPackBytes)
            {
                return new PackUpdateResult(false, false, "Remote pack exceeded maximum allowed size (128 KB).", currentPack);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var bytes = await SafeFileHelper.ReadStreamBoundedAsync(stream, CactbotNormalizationPack.MaxPackBytes, cts.Token).ConfigureAwait(false);
            json = Encoding.UTF8.GetString(bytes);
        }
        catch (OperationCanceledException)
        {
            return new PackUpdateResult(false, false, "Pack update check timed out.", currentPack);
        }
        catch (Exception ex)
        {
            return new PackUpdateResult(false, false, $"Pack update check failed: {TextSanitizer.SanitizeText(ex.Message)}", currentPack);
        }

        if (!CactbotNormalizationPack.TryParse(json, out var remotePack, out var error) || remotePack is null)
        {
            return new PackUpdateResult(false, false, $"Rejected invalid remote pack: {error}", currentPack);
        }

        var embedded = CactbotNormalizationPack.LoadEmbedded();
        if (remotePack.PackVersion < embedded.PackVersion)
        {
            return new PackUpdateResult(
                false,
                false,
                $"Ignored remote pack v{remotePack.PackVersion} (older than bundled v{embedded.PackVersion}).",
                currentPack);
        }

        if (remotePack.PackVersion == currentPack.PackVersion
            && string.Equals(remotePack.OutputsSha, currentPack.OutputsSha, StringComparison.Ordinal))
        {
            return new PackUpdateResult(
                true,
                false,
                $"Already up to date (pack v{currentPack.PackVersion}, Cactbot {currentPack.CactbotTag}).",
                currentPack);
        }

        try
        {
            SafeFileHelper.EnsureDirectoryNotSymlink(configDirectory);
            var destPath = SafeFileHelper.ResolveContainedPath(configDirectory, CacheFileName);
            SafeFileHelper.AtomicWriteBytes(destPath, Encoding.UTF8.GetBytes(json));
        }
        catch (Exception ex)
        {
            return new PackUpdateResult(false, false, $"Could not save updated pack: {TextSanitizer.SanitizeText(ex.Message)}", currentPack);
        }

        return new PackUpdateResult(
            true,
            true,
            $"Updated normalization pack to v{remotePack.PackVersion} (Cactbot {remotePack.CactbotTag}).",
            remotePack);
    }

    public static bool IsAllowedPackUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
               && string.Equals(uri.Host, AllowedHost, StringComparison.OrdinalIgnoreCase)
               && string.Equals(uri.AbsolutePath, AllowedPath, StringComparison.Ordinal)
               && string.IsNullOrEmpty(uri.Query)
               && string.IsNullOrEmpty(uri.Fragment);
    }
}
