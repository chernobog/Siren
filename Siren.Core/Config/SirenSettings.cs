namespace Siren.Core.Config;

public enum TtsProviderType
{
    OpenAiCompatible = 0,
    Voicevox = 1,
    GoogleCloud = 2,
    AmazonPolly = 3,
    AzureSpeech = 4,
    ElevenLabs = 5,
}

public enum DictionaryMatchKind
{
    ActionId = 0,
    ExactName = 1,
    Regex = 2,
}

public sealed class DictionaryRule
{
    public bool Enabled { get; set; } = true;
    public DictionaryMatchKind MatchKind { get; set; } = DictionaryMatchKind.ExactName;
    public string Pattern { get; set; } = string.Empty;
    public string Replacement { get; set; } = string.Empty;
    public bool Mute { get; set; }
}

public sealed class OpenAiTtsConfig
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:8880/v1";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "kokoro";
    public string Voice { get; set; } = "af_heart";
    public float Speed { get; set; } = 1.0f;
    public string ResponseFormat { get; set; } = "wav";
    public bool AllowInsecureLocalHttp { get; set; } = true;
    public bool AllowInsecureLanHttp { get; set; }
}

public sealed class VoicevoxTtsConfig
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:50021";
    public int SpeakerId { get; set; } = 1;
    public float SpeedScale { get; set; } = 1.1f;
    public float PitchScale { get; set; } = 0.0f;
    public float IntonationScale { get; set; } = 1.0f;
    public float VolumeScale { get; set; } = 1.0f;
    public bool AllowInsecureLocalHttp { get; set; } = true;
    public bool AllowInsecureLanHttp { get; set; }
}

public sealed class GoogleCloudTtsConfig
{
    public string ApiKey { get; set; } = string.Empty;
    public string BearerToken { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = "en-US";
    public string VoiceName { get; set; } = "en-US-Neural2-F";
    public string AudioEncoding { get; set; } = "LINEAR16";
    public float SpeakingRate { get; set; } = 1.0f;
    public float Pitch { get; set; } = 0.0f;
}

public sealed class AmazonPollyTtsConfig
{
    public string Region { get; set; } = "us-east-1";
    public string AccessKeyId { get; set; } = string.Empty;
    public string SecretAccessKey { get; set; } = string.Empty;
    public string SessionToken { get; set; } = string.Empty;
    public string VoiceId { get; set; } = "Joanna";
    public string Engine { get; set; } = "neural";
    public string LanguageCode { get; set; } = string.Empty;
    public string OutputFormat { get; set; } = "pcm";
    public int SampleRate { get; set; } = 16000;
}

public sealed class AzureSpeechTtsConfig
{
    public string Region { get; set; } = "eastus";
    public string SubscriptionKey { get; set; } = string.Empty;
    public string VoiceName { get; set; } = "en-US-AriaNeural";
    public string Language { get; set; } = "en-US";
    public string OutputFormat { get; set; } = "riff-24khz-16bit-mono-pcm";
    public string ProsodyRate { get; set; } = "0%";
    public string ProsodyPitch { get; set; } = "0%";
}

public sealed class ElevenLabsTtsConfig
{
    public string ApiKey { get; set; } = string.Empty;
    public string VoiceId { get; set; } = "21m00Tcm4TlvDq8ikWAM";
    public string ModelId { get; set; } = "eleven_turbo_v2_5";
    public string OutputFormat { get; set; } = "mp3_44100_128";
    public float Stability { get; set; } = 0.5f;
    public float SimilarityBoost { get; set; } = 0.75f;
    public float Speed { get; set; } = 1.0f;
}

public sealed class SirenSettings
{
    // General tracking
    public bool Enabled { get; set; } = true;
    public bool CombatOnly { get; set; }
    public float MinCastTimeSeconds { get; set; }
    public int DebounceMilliseconds { get; set; } = 350;

    // Sources
    public bool WatchTarget { get; set; } = true;
    public bool WatchFocusTarget { get; set; } = true;
    public bool WatchTargetOfTarget { get; set; }
    public bool WatchBosses { get; set; } = true;
    public float BossHpMultiplier { get; set; } = 10.0f;
    public uint BossMinAbsoluteHp { get; set; } = 50_000u;

    // Formatting & callouts
    public string CalloutTemplate { get; set; } = "{interrupt}{type}{action}";
    public string InterruptPrefix { get; set; } = "Interrupt, ";
    public string PhysicalPrefix { get; set; } = string.Empty;
    public string MagicPrefix { get; set; } = string.Empty;
    public string UnaspectedPrefix { get; set; } = string.Empty;
    public bool IncludeDamageTypePrefix { get; set; }
    public bool IncludeInterruptPrefix { get; set; } = true;
    public bool AnnounceUnknownActions { get; set; }
    public List<DictionaryRule> DictionaryRules { get; set; } = [];

    // TTS providers
    public TtsProviderType ActiveProvider { get; set; } = TtsProviderType.OpenAiCompatible;
    public OpenAiTtsConfig OpenAi { get; set; } = new();
    public VoicevoxTtsConfig Voicevox { get; set; } = new();
    public GoogleCloudTtsConfig GoogleCloud { get; set; } = new();
    public AmazonPollyTtsConfig AmazonPolly { get; set; } = new();
    public AzureSpeechTtsConfig AzureSpeech { get; set; } = new();
    public ElevenLabsTtsConfig ElevenLabs { get; set; } = new();

    // Audio playback & caching
    public int OutputDeviceNumber { get; set; } = -1;
    public float Volume { get; set; } = 1.0f;
    public bool QueueSpeech { get; set; }
    public bool EnableDiskCache { get; set; } = true;
    public int MaxDiskCacheMegabytes { get; set; } = 100;
    public int RequestTimeoutSeconds { get; set; } = 15;

    // Optional lightweight ImGui overlay (OFF by default since user uses IINACT)
    public bool OverlayEnabled { get; set; }
    public bool OverlayLocked { get; set; }
    public bool OverlayPreviewDummy { get; set; }
    public bool OverlayShowIcon { get; set; } = true;
    public bool OverlayShowDamageType { get; set; } = true;
    public bool OverlayShowRemainingTime { get; set; } = true;
    public float OverlayScale { get; set; } = 1.0f;
    public float OverlayOpacity { get; set; } = 0.85f;
    public int OverlayMaxBars { get; set; } = 4;
}
