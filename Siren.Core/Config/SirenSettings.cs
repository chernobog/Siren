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
    public string ModelName { get; set; } = "gemini-2.5-flash-tts";
    public string StylePrompt { get; set; } = string.Empty;
    public string AudioEncoding { get; set; } = "LINEAR16";
    public float SpeakingRate { get; set; } = 1.0f;
    public float Pitch { get; set; } = 0.0f;
    public bool UseSeparateCastBarProfile { get; set; }
    public string CastBarStylePrompt { get; set; } = string.Empty;
    public float CastBarSpeakingRate { get; set; } = 1.0f;
    public float CastBarPitch { get; set; } = 0.0f;
    public bool UseSsmlForClassicVoices { get; set; }
    public string SsmlEmphasisLevel { get; set; } = "moderate";
    public int SsmlTrailingBreakMs { get; set; }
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
    public string VoiceId { get; set; } = string.Empty;
    public string ModelId { get; set; } = "eleven_flash_v2_5";
    public string OutputFormat { get; set; } = "mp3_44100_128";
    public float Stability { get; set; } = 0.5f;
    public float SimilarityBoost { get; set; } = 0.75f;
    public float Speed { get; set; } = 1.0f;
}

public sealed class CactbotBridgeConfig
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 47621;
    public string AuthToken { get; set; } = string.Empty;
    public string ExtraAllowedOrigin { get; set; } = string.Empty;
    public string CustomUserDirectory { get; set; } = string.Empty;
    public bool PreemptCastCallouts { get; set; } = true;
    public int CastLeadDelayMilliseconds { get; set; } = 150;
    public bool SuppressCastCalloutsWhileCactbotActive { get; set; }
    public int CactbotSuppressWindowMilliseconds { get; set; } = 2500;
}

public sealed class TtsNormalizationRule
{
    public bool Enabled { get; set; } = true;
    public string Pattern { get; set; } = string.Empty;
    public string Replacement { get; set; } = string.Empty;
    public bool IsRegex { get; set; }
    public bool CaseSensitive { get; set; } = true;
    public bool WholeWord { get; set; } = true;
}

public sealed class TtsNormalizationConfig
{
    public bool Enabled { get; set; } = true;
    public bool EnableAcronymPreset { get; set; } = true;
    public bool EnableDirectionPreset { get; set; } = true;
    public bool EnableSymbolPreset { get; set; } = true;
    public bool UseConjunctions { get; set; } = true;
    public bool TrackUnhandledCactbotTerms { get; set; } = true;
    public List<string> IgnoredTerms { get; set; } = [];
    public List<TtsNormalizationRule> CustomRules { get; set; } = [];

    public TtsNormalizationConfig Clone() => new()
    {
        Enabled = Enabled,
        EnableAcronymPreset = EnableAcronymPreset,
        EnableDirectionPreset = EnableDirectionPreset,
        EnableSymbolPreset = EnableSymbolPreset,
        UseConjunctions = UseConjunctions,
        TrackUnhandledCactbotTerms = TrackUnhandledCactbotTerms,
        IgnoredTerms = [.. IgnoredTerms],
        CustomRules = CustomRules.Select(r => new TtsNormalizationRule
        {
            Enabled = r.Enabled,
            Pattern = r.Pattern,
            Replacement = r.Replacement,
            IsRegex = r.IsRegex,
            CaseSensitive = r.CaseSensitive,
            WholeWord = r.WholeWord,
        }).ToList(),
    };
}

public sealed class SirenSettings
{
    public static readonly IReadOnlyList<string> DefaultVariantPunctuationSuffixes =
    [
        ".",
        "!",
        "...",
        "!!!",
        "..",
        "!!",
    ];

    // General tracking
    public bool Enabled { get; set; } = true;
    public bool AnnounceEnemyCasts { get; set; } = true;
    public bool CombatOnly { get; set; }
    public bool IgnoreUntargetable { get; set; } = true;
    public bool AnnounceInterruptibleOnly { get; set; }
    public float MinCastTimeSeconds { get; set; }
    public float MinRemainingCastSecondsToSpeak { get; set; } = 0.75f;
    public int DebounceMilliseconds { get; set; } = 350;

    // Duty & zone filters
    public bool MuteInOpenWorld { get; set; }
    public bool MuteInDungeons { get; set; }
    public bool MuteInTrials { get; set; }
    public bool MuteInRaids { get; set; }
    public bool MuteInUltimates { get; set; }
    public bool MuteInDeepAndVariantDungeons { get; set; }
    public bool MuteInFieldOperations { get; set; }
    public bool MuteInPvP { get; set; }
    public bool MuteInHighEndDutiesOnly { get; set; }
    public List<uint> MutedTerritoryIds { get; set; } = [];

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
    public TtsNormalizationConfig Normalization { get; set; } = new();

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
    public int CalloutSeparationMilliseconds { get; set; } = 350;
    public bool EnableDiskCache { get; set; } = true;
    public int MaxDiskCacheMegabytes { get; set; } = 100;
    public int CacheVariantsPerPhrase { get; set; } = 1;
    public bool BackgroundWarmExtraVariants { get; set; } = true;
    public bool UsePunctuationInflectionVariants { get; set; }
    public List<string> VariantPunctuationSuffixes { get; set; } = [.. DefaultVariantPunctuationSuffixes];
    public int RequestTimeoutSeconds { get; set; } = 15;

    // IPC & Cactbot / IINACT bridge
    public bool EnableIpc { get; set; } = true;
    public CactbotBridgeConfig CactbotBridge { get; set; } = new();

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

    public SirenSettings Clone() => new()
    {
        Enabled = Enabled,
        AnnounceEnemyCasts = AnnounceEnemyCasts,
        CombatOnly = CombatOnly,
        IgnoreUntargetable = IgnoreUntargetable,
        AnnounceInterruptibleOnly = AnnounceInterruptibleOnly,
        MinCastTimeSeconds = MinCastTimeSeconds,
        MinRemainingCastSecondsToSpeak = MinRemainingCastSecondsToSpeak,
        DebounceMilliseconds = DebounceMilliseconds,
        MuteInOpenWorld = MuteInOpenWorld,
        MuteInDungeons = MuteInDungeons,
        MuteInTrials = MuteInTrials,
        MuteInRaids = MuteInRaids,
        MuteInUltimates = MuteInUltimates,
        MuteInDeepAndVariantDungeons = MuteInDeepAndVariantDungeons,
        MuteInFieldOperations = MuteInFieldOperations,
        MuteInPvP = MuteInPvP,
        MuteInHighEndDutiesOnly = MuteInHighEndDutiesOnly,
        MutedTerritoryIds = [.. MutedTerritoryIds],
        WatchTarget = WatchTarget,
        WatchFocusTarget = WatchFocusTarget,
        WatchTargetOfTarget = WatchTargetOfTarget,
        WatchBosses = WatchBosses,
        BossHpMultiplier = BossHpMultiplier,
        BossMinAbsoluteHp = BossMinAbsoluteHp,
        CalloutTemplate = CalloutTemplate,
        InterruptPrefix = InterruptPrefix,
        PhysicalPrefix = PhysicalPrefix,
        MagicPrefix = MagicPrefix,
        UnaspectedPrefix = UnaspectedPrefix,
        IncludeDamageTypePrefix = IncludeDamageTypePrefix,
        IncludeInterruptPrefix = IncludeInterruptPrefix,
        AnnounceUnknownActions = AnnounceUnknownActions,
        DictionaryRules = DictionaryRules.Select(r => new DictionaryRule
        {
            Enabled = r.Enabled,
            MatchKind = r.MatchKind,
            Pattern = r.Pattern,
            Replacement = r.Replacement,
            Mute = r.Mute,
        }).ToList(),
        Normalization = Normalization.Clone(),
        ActiveProvider = ActiveProvider,
        OpenAi = new OpenAiTtsConfig
        {
            BaseUrl = OpenAi.BaseUrl,
            ApiKey = OpenAi.ApiKey,
            Model = OpenAi.Model,
            Voice = OpenAi.Voice,
            Speed = OpenAi.Speed,
            ResponseFormat = OpenAi.ResponseFormat,
            AllowInsecureLocalHttp = OpenAi.AllowInsecureLocalHttp,
            AllowInsecureLanHttp = OpenAi.AllowInsecureLanHttp,
        },
        Voicevox = new VoicevoxTtsConfig
        {
            BaseUrl = Voicevox.BaseUrl,
            SpeakerId = Voicevox.SpeakerId,
            SpeedScale = Voicevox.SpeedScale,
            PitchScale = Voicevox.PitchScale,
            IntonationScale = Voicevox.IntonationScale,
            VolumeScale = Voicevox.VolumeScale,
            AllowInsecureLocalHttp = Voicevox.AllowInsecureLocalHttp,
            AllowInsecureLanHttp = Voicevox.AllowInsecureLanHttp,
        },
        GoogleCloud = new GoogleCloudTtsConfig
        {
            ApiKey = GoogleCloud.ApiKey,
            BearerToken = GoogleCloud.BearerToken,
            LanguageCode = GoogleCloud.LanguageCode,
            VoiceName = GoogleCloud.VoiceName,
            ModelName = GoogleCloud.ModelName,
            StylePrompt = GoogleCloud.StylePrompt,
            AudioEncoding = GoogleCloud.AudioEncoding,
            SpeakingRate = GoogleCloud.SpeakingRate,
            Pitch = GoogleCloud.Pitch,
            UseSeparateCastBarProfile = GoogleCloud.UseSeparateCastBarProfile,
            CastBarStylePrompt = GoogleCloud.CastBarStylePrompt,
            CastBarSpeakingRate = GoogleCloud.CastBarSpeakingRate,
            CastBarPitch = GoogleCloud.CastBarPitch,
            UseSsmlForClassicVoices = GoogleCloud.UseSsmlForClassicVoices,
            SsmlEmphasisLevel = GoogleCloud.SsmlEmphasisLevel,
            SsmlTrailingBreakMs = GoogleCloud.SsmlTrailingBreakMs,
        },
        AmazonPolly = new AmazonPollyTtsConfig
        {
            Region = AmazonPolly.Region,
            AccessKeyId = AmazonPolly.AccessKeyId,
            SecretAccessKey = AmazonPolly.SecretAccessKey,
            SessionToken = AmazonPolly.SessionToken,
            VoiceId = AmazonPolly.VoiceId,
            Engine = AmazonPolly.Engine,
            LanguageCode = AmazonPolly.LanguageCode,
            OutputFormat = AmazonPolly.OutputFormat,
            SampleRate = AmazonPolly.SampleRate,
        },
        AzureSpeech = new AzureSpeechTtsConfig
        {
            Region = AzureSpeech.Region,
            SubscriptionKey = AzureSpeech.SubscriptionKey,
            VoiceName = AzureSpeech.VoiceName,
            Language = AzureSpeech.Language,
            OutputFormat = AzureSpeech.OutputFormat,
            ProsodyRate = AzureSpeech.ProsodyRate,
            ProsodyPitch = AzureSpeech.ProsodyPitch,
        },
        ElevenLabs = new ElevenLabsTtsConfig
        {
            ApiKey = ElevenLabs.ApiKey,
            VoiceId = ElevenLabs.VoiceId,
            ModelId = ElevenLabs.ModelId,
            OutputFormat = ElevenLabs.OutputFormat,
            Stability = ElevenLabs.Stability,
            SimilarityBoost = ElevenLabs.SimilarityBoost,
            Speed = ElevenLabs.Speed,
        },
        OutputDeviceNumber = OutputDeviceNumber,
        Volume = Volume,
        QueueSpeech = QueueSpeech,
        CalloutSeparationMilliseconds = CalloutSeparationMilliseconds,
        EnableDiskCache = EnableDiskCache,
        MaxDiskCacheMegabytes = MaxDiskCacheMegabytes,
        CacheVariantsPerPhrase = CacheVariantsPerPhrase,
        BackgroundWarmExtraVariants = BackgroundWarmExtraVariants,
        UsePunctuationInflectionVariants = UsePunctuationInflectionVariants,
        VariantPunctuationSuffixes = [.. VariantPunctuationSuffixes],
        RequestTimeoutSeconds = RequestTimeoutSeconds,
        EnableIpc = EnableIpc,
        CactbotBridge = new CactbotBridgeConfig
        {
            Enabled = CactbotBridge.Enabled,
            Port = CactbotBridge.Port,
            AuthToken = CactbotBridge.AuthToken,
            ExtraAllowedOrigin = CactbotBridge.ExtraAllowedOrigin,
            CustomUserDirectory = CactbotBridge.CustomUserDirectory,
            PreemptCastCallouts = CactbotBridge.PreemptCastCallouts,
            CastLeadDelayMilliseconds = CactbotBridge.CastLeadDelayMilliseconds,
            SuppressCastCalloutsWhileCactbotActive = CactbotBridge.SuppressCastCalloutsWhileCactbotActive,
            CactbotSuppressWindowMilliseconds = CactbotBridge.CactbotSuppressWindowMilliseconds,
        },
        OverlayEnabled = OverlayEnabled,
        OverlayLocked = OverlayLocked,
        OverlayPreviewDummy = OverlayPreviewDummy,
        OverlayShowIcon = OverlayShowIcon,
        OverlayShowDamageType = OverlayShowDamageType,
        OverlayShowRemainingTime = OverlayShowRemainingTime,
        OverlayScale = OverlayScale,
        OverlayOpacity = OverlayOpacity,
        OverlayMaxBars = OverlayMaxBars,
    };

    public SirenSettings WithoutSecrets()
    {
        var copy = Clone();
        copy.OpenAi.ApiKey = string.Empty;
        copy.GoogleCloud.ApiKey = string.Empty;
        copy.GoogleCloud.BearerToken = string.Empty;
        copy.AmazonPolly.AccessKeyId = string.Empty;
        copy.AmazonPolly.SecretAccessKey = string.Empty;
        copy.AmazonPolly.SessionToken = string.Empty;
        copy.AzureSpeech.SubscriptionKey = string.Empty;
        copy.ElevenLabs.ApiKey = string.Empty;
        copy.CactbotBridge.AuthToken = string.Empty;
        return copy;
    }
}
