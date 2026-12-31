using System.Security.Cryptography;
using System.Text.Json;
using Siren.Core.Config;

namespace Siren.Core.Security;

public interface ISecretProtector
{
    string SchemeId { get; }

    byte[] Protect(ReadOnlySpan<byte> plaintext);

    byte[] Unprotect(ReadOnlySpan<byte> ciphertext);
}

public sealed class SirenSecrets
{
    public string OpenAiApiKey { get; set; } = string.Empty;
    public string GoogleCloudApiKey { get; set; } = string.Empty;
    public string GoogleCloudBearerToken { get; set; } = string.Empty;
    public string AmazonPollyAccessKeyId { get; set; } = string.Empty;
    public string AmazonPollySecretAccessKey { get; set; } = string.Empty;
    public string AmazonPollySessionToken { get; set; } = string.Empty;
    public string AzureSpeechSubscriptionKey { get; set; } = string.Empty;
    public string ElevenLabsApiKey { get; set; } = string.Empty;
    public string CactbotBridgeAuthToken { get; set; } = string.Empty;

    public bool HasAnySecret() =>
        !string.IsNullOrEmpty(OpenAiApiKey)
        || !string.IsNullOrEmpty(GoogleCloudApiKey)
        || !string.IsNullOrEmpty(GoogleCloudBearerToken)
        || !string.IsNullOrEmpty(AmazonPollyAccessKeyId)
        || !string.IsNullOrEmpty(AmazonPollySecretAccessKey)
        || !string.IsNullOrEmpty(AmazonPollySessionToken)
        || !string.IsNullOrEmpty(AzureSpeechSubscriptionKey)
        || !string.IsNullOrEmpty(ElevenLabsApiKey)
        || !string.IsNullOrEmpty(CactbotBridgeAuthToken);

    public static SirenSecrets ExtractFrom(SirenSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new SirenSecrets
        {
            OpenAiApiKey = settings.OpenAi.ApiKey,
            GoogleCloudApiKey = settings.GoogleCloud.ApiKey,
            GoogleCloudBearerToken = settings.GoogleCloud.BearerToken,
            AmazonPollyAccessKeyId = settings.AmazonPolly.AccessKeyId,
            AmazonPollySecretAccessKey = settings.AmazonPolly.SecretAccessKey,
            AmazonPollySessionToken = settings.AmazonPolly.SessionToken,
            AzureSpeechSubscriptionKey = settings.AzureSpeech.SubscriptionKey,
            ElevenLabsApiKey = settings.ElevenLabs.ApiKey,
            CactbotBridgeAuthToken = settings.CactbotBridge.AuthToken,
        };
    }

    public void ApplyTo(SirenSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.OpenAi.ApiKey = OpenAiApiKey;
        settings.GoogleCloud.ApiKey = GoogleCloudApiKey;
        settings.GoogleCloud.BearerToken = GoogleCloudBearerToken;
        settings.AmazonPolly.AccessKeyId = AmazonPollyAccessKeyId;
        settings.AmazonPolly.SecretAccessKey = AmazonPollySecretAccessKey;
        settings.AmazonPolly.SessionToken = AmazonPollySessionToken;
        settings.AzureSpeech.SubscriptionKey = AzureSpeechSubscriptionKey;
        settings.ElevenLabs.ApiKey = ElevenLabsApiKey;
        settings.CactbotBridge.AuthToken = CactbotBridgeAuthToken;
    }
}

public sealed class SecretStore
{
    public const int MaxSecretFileBytes = 256 * 1024;
    private const int EnvelopeVersion = 1;

    private readonly string directoryPath;
    private readonly string fileName;
    private readonly ISecretProtector protector;

    public SecretStore(string directoryPath, ISecretProtector protector, string fileName = "siren.secrets.json")
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("Directory path must not be empty.", nameof(directoryPath));
        }

        SafeFileHelper.ValidateSinglePathSegment(fileName);
        this.directoryPath = Path.GetFullPath(directoryPath);
        this.fileName = fileName;
        this.protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    public void Save(SirenSecrets secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        SafeFileHelper.CreatePrivateDirectory(directoryPath);
        var fullPath = SafeFileHelper.ResolveContainedPath(directoryPath, fileName);
        SafeFileHelper.EnsureNotSymlink(fullPath);

        if (!secrets.HasAnySecret())
        {
            SafeFileHelper.TryDeleteFile(fullPath);
            return;
        }

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(secrets);
        try
        {
            var ciphertext = protector.Protect(plaintext);
            var envelope = new SecretEnvelope
            {
                Version = EnvelopeVersion,
                Scheme = protector.SchemeId,
                Payload = Convert.ToBase64String(ciphertext),
            };
            var envelopeBytes = JsonSerializer.SerializeToUtf8Bytes(envelope);
            SafeFileHelper.AtomicWriteBytes(fullPath, envelopeBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public SirenSecrets Load()
    {
        SafeFileHelper.EnsureDirectoryNotSymlink(directoryPath);
        var fullPath = SafeFileHelper.ResolveContainedPath(directoryPath, fileName);
        SafeFileHelper.EnsureNotSymlink(fullPath);

        if (!File.Exists(fullPath))
        {
            return new SirenSecrets();
        }

        var envelopeBytes = SafeFileHelper.ReadBytesBounded(fullPath, MaxSecretFileBytes);
        SecretEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<SecretEnvelope>(envelopeBytes);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Secret store file contains invalid JSON.", ex);
        }

        if (envelope is null
            || envelope.Version != EnvelopeVersion
            || !string.Equals(envelope.Scheme, protector.SchemeId, StringComparison.Ordinal)
            || string.IsNullOrEmpty(envelope.Payload))
        {
            throw new InvalidDataException("Secret store envelope version, scheme, or payload is invalid.");
        }

        byte[] ciphertext;
        try
        {
            ciphertext = Convert.FromBase64String(envelope.Payload);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("Secret store payload is not valid base64.", ex);
        }

        var plaintext = protector.Unprotect(ciphertext);
        try
        {
            return JsonSerializer.Deserialize<SirenSecrets>(plaintext) ?? new SirenSecrets();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Decrypted secret store payload contains invalid JSON.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private sealed class SecretEnvelope
    {
        public int Version { get; set; }
        public string Scheme { get; set; } = string.Empty;
        public string Payload { get; set; } = string.Empty;
    }
}
