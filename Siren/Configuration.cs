using System.Security.Cryptography;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Siren.Core.Config;
using Siren.Core.Security;

namespace Siren;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public SirenSettings Settings { get; set; } = new();

    public static Configuration Load(
        IDalamudPluginInterface pluginInterface,
        SecretStore secretStore,
        IPluginLog log)
    {
        var config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Settings ??= new SirenSettings();

        // Migrate any legacy plaintext secrets out of Siren.json into the encrypted secret store immediately.
        var legacySecrets = SirenSecrets.ExtractFrom(config.Settings);
        if (legacySecrets.HasAnySecret())
        {
            try
            {
                secretStore.Save(legacySecrets);
                var scrubbed = new Configuration
                {
                    Version = config.Version,
                    Settings = config.Settings.WithoutSecrets(),
                };
                pluginInterface.SavePluginConfig(scrubbed);
                log.Information("Migrated legacy plaintext TTS credentials into encrypted siren.secrets.json.");
            }
            catch (Exception ex)
            {
                log.Warning("Failed to migrate legacy plaintext credentials to encrypted store: {Message}", TextSanitizer.SanitizeText(ex.Message));
            }

            return config;
        }

        try
        {
            var secrets = secretStore.Load();
            secrets.ApplyTo(config.Settings);
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException or UnauthorizedAccessException)
        {
            log.Warning("Unable to load encrypted secrets from siren.secrets.json: {Message}", TextSanitizer.SanitizeText(ex.Message));
        }

        return config;
    }

    public void Save(SecretStore secretStore, IPluginLog log)
    {
        try
        {
            secretStore.Save(SirenSecrets.ExtractFrom(Settings));
        }
        catch (Exception ex)
        {
            log.Warning("Failed to save encrypted secrets to siren.secrets.json: {Message}", TextSanitizer.SanitizeText(ex.Message));
        }

        var scrubbed = new Configuration
        {
            Version = Version,
            Settings = Settings.WithoutSecrets(),
        };
        Plugin.PluginInterface.SavePluginConfig(scrubbed);
    }

    public void Save()
    {
        var scrubbed = new Configuration
        {
            Version = Version,
            Settings = Settings.WithoutSecrets(),
        };
        Plugin.PluginInterface.SavePluginConfig(scrubbed);
    }
}
