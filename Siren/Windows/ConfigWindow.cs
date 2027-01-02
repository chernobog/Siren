using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Ipc;
using Siren.Core.Models;
using Siren.Core.Security;
using Siren.Core.Tracking;
using Siren.Core.Tts;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Siren.Windows;

public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly string[] ProviderLabels =
    [
        "OpenAI-Compatible (OpenAI / Kokoro / Piper)",
        "VOICEVOX / AivisSpeech / SHAREVOX",
        "Google Cloud Text-to-Speech",
        "Amazon Polly (AWS SigV4)",
        "Azure AI Speech",
        "ElevenLabs",
    ];

    private static readonly string[] MatchKindLabels = ["Action ID", "Exact Name", "Regex"];
    private static readonly string[] OpenAiFormats = ["wav", "mp3"];
    private static readonly string[] GoogleEncodings = ["LINEAR16", "MP3"];
    private static readonly string[] PollyFormats = ["pcm", "mp3"];
    private static readonly string[] PollyEngines = ["neural", "standard", "generative", "long-form"];
    private static readonly string[] ElevenFormats = ["mp3_44100_128", "mp3_44100_192", "pcm_24000", "pcm_22050", "pcm_16000"];

    private readonly Configuration configuration;
    private readonly string pluginConfigDir;
    private readonly Action saveConfig;
    private readonly CastTracker tracker;
    private readonly TtsOrchestrator orchestrator;
    private readonly IAudioPlayer audioPlayer;
    private readonly VoicevoxTtsProvider voicevoxProvider;
    private readonly GoogleCloudTtsProvider googleCloudProvider;
    private readonly GoogleCloudUsageTracker googleUsageTracker;
    private readonly CactbotTtsBridgeServer cactbotBridge;
    private readonly CactbotNormalizationPackUpdater packUpdater;
    private readonly CactbotTermObserver termObserver;
    private readonly Func<ZoneContext> getCurrentZone;
    private readonly Action applyCactbotBridge;
    private readonly Action<string> speakCallback;
    private readonly Func<string?> getLastStatus;
    private readonly Action<string> setStatus;
    private readonly CancellationTokenSource disposeCts = new();
    private readonly object googleFetchLock = new();

    private CancellationTokenSource? activeGoogleFetchCts;
    private IReadOnlyList<AudioOutputDeviceInfo> cachedDevices;
    private long cachedDiskSizeBytes;
    private string testText = "Tank buster incoming";
    private string variantSuffixCsv = string.Empty;
    private int testVariantCursor;
    private volatile string variantActionMessage = string.Empty;
    private volatile bool variantActionIsError;
    private string importPath = string.Empty;
    private string importMessage = string.Empty;
    private string cactbotCopyMessage = string.Empty;
    private CactbotScriptInstallStatus? cachedCactbotInstallStatus;
    private CactbotHealthReport? cachedHealthReport;
    private bool cactbotActionIsError;
    private string pronunciationPreviewInput = "AoE => Go NE or N/S, dodge KB!";
    private string newNormPattern = string.Empty;
    private string newNormReplacement = string.Empty;
    private bool newNormIsRegex;
    private bool newNormCaseSensitive = true;
    private bool newNormWholeWord = true;
    private string newNormError = string.Empty;
    private volatile string packUpdateMessage = string.Empty;
    private volatile bool packUpdateIsError;
    private volatile bool isCheckingPackUpdate;
    private volatile string speakerFetchMessage = string.Empty;
    private volatile bool isFetchingSpeakers;
    private volatile IReadOnlyList<VoicevoxSpeakerInfo> voicevoxSpeakers = [];
    private volatile IReadOnlyList<GoogleCloudVoiceInfo> googleVoices = [];
    private volatile IReadOnlyList<string> googleLanguages = [];
    private volatile string googleVoiceFetchMessage = string.Empty;
    private volatile bool isFetchingGoogleVoices;
    private volatile string? lastGoogleFetchFingerprint;
    private int googleFetchGeneration;
    private string googleVoiceFilter = string.Empty;
    private bool googleManualVoiceEntry;
    private bool googleFreeTierOnly;
    private IReadOnlyList<GoogleCloudVoiceInfo>? cachedGoogleVoicesRef;
    private string? cachedGoogleLang;
    private string? cachedGoogleFilter;
    private bool cachedGoogleFreeTierOnly;
    private IReadOnlyList<GoogleCloudVoiceInfo> cachedFilteredGoogleVoices = [];
    private int newRuleMatchKind = (int)DictionaryMatchKind.ExactName;
    private string newRulePattern = string.Empty;
    private string newRuleReplacement = string.Empty;
    private bool newRuleMute;
    private string newRuleError = string.Empty;

    public ConfigWindow(
        Configuration configuration,
        string pluginConfigDir,
        Action saveConfig,
        CastTracker tracker,
        TtsOrchestrator orchestrator,
        IAudioPlayer audioPlayer,
        VoicevoxTtsProvider voicevoxProvider,
        GoogleCloudTtsProvider googleCloudProvider,
        GoogleCloudUsageTracker googleUsageTracker,
        CactbotTtsBridgeServer cactbotBridge,
        CactbotNormalizationPackUpdater packUpdater,
        CactbotTermObserver termObserver,
        Func<ZoneContext> getCurrentZone,
        Action applyCactbotBridge,
        Action<string> speakCallback,
        Func<string?> getLastStatus,
        Action<string> setStatus)
        : base("Siren Settings###SirenConfig")
    {
        this.configuration = configuration;
        this.pluginConfigDir = pluginConfigDir;
        this.saveConfig = saveConfig;
        this.tracker = tracker;
        this.orchestrator = orchestrator;
        this.audioPlayer = audioPlayer;
        this.voicevoxProvider = voicevoxProvider;
        this.googleCloudProvider = googleCloudProvider;
        this.googleUsageTracker = googleUsageTracker;
        this.cactbotBridge = cactbotBridge;
        this.packUpdater = packUpdater;
        this.termObserver = termObserver;
        this.getCurrentZone = getCurrentZone;
        this.applyCactbotBridge = applyCactbotBridge;
        this.speakCallback = speakCallback;
        this.getLastStatus = getLastStatus;
        this.setStatus = setStatus;
        this.variantSuffixCsv = string.Join(", ", TextNormalizer.SanitizeSuffixList(configuration.Settings.VariantPunctuationSuffixes));

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(640, 520),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(760, 600);
        SizeCondition = ImGuiCond.FirstUseEver;

        cachedDevices = audioPlayer.GetOutputDevices();
        cachedDiskSizeBytes = orchestrator.GetCacheSizeBytes();
    }

    public void Dispose()
    {
        CancellationTokenSource? googleCts;
        lock (googleFetchLock)
        {
            googleCts = activeGoogleFetchCts;
            activeGoogleFetchCts = null;
        }

        if (googleCts is not null)
        {
            googleCts.Cancel();
            googleCts.Dispose();
        }

        disposeCts.Cancel();
        disposeCts.Dispose();
    }

    public void NotifyGoogleCloudAuthenticated()
    {
        if (googleVoices.Count == 0 && !isFetchingGoogleVoices)
        {
            lastGoogleFetchFingerprint = null;
        }
    }

    public override void Draw()
    {
        var s = configuration.Settings;

        var enabled = s.Enabled;
        if (ImGui.Checkbox("Enable Siren", ref enabled))
        {
            s.Enabled = enabled;
            saveConfig();
        }

        ImGui.SameLine();
        if (ImGui.Button("Stop All Audio"))
        {
            orchestrator.StopAll();
        }

        var status = getLastStatus();
        var cleanStatus = string.IsNullOrEmpty(status) ? string.Empty : TextSanitizer.SanitizeText(status);
        var hasStatus = !string.IsNullOrEmpty(cleanStatus);

        if (hasStatus)
        {
            ImGui.SameLine();
            if (ImGui.Button("Copy Status"))
            {
                ImGui.SetClipboardText(cleanStatus);
            }

            ImGui.SameLine();
            if (ImGui.Button("Dismiss"))
            {
                setStatus(string.Empty);
                hasStatus = false;
            }
        }

        if (hasStatus)
        {
            var isError = cleanStatus.StartsWith("TTS error:", StringComparison.OrdinalIgnoreCase);
            var textColor = isError
                ? new Vector4(1.0f, 0.45f, 0.40f, 1.0f)
                : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];

            using (ImRaii.PushColor(ImGuiCol.Text, textColor))
            {
                ImGui.TextWrapped(cleanStatus);
            }
        }

        if (!s.AnnounceEnemyCasts)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(0.38f, 0.88f, 0.56f, 1.0f)))
            {
                ImGui.TextWrapped(s.CactbotBridge.Enabled
                    ? "Mode: Cactbot / TTS service only (enemy cast-bar callouts disabled)."
                    : "Mode: TTS service only (enemy cast-bar callouts disabled). Enable the Cactbot bridge in the Cactbot / IINACT tab to receive Cactbot callouts.");
            }
        }

        ImGui.Separator();

        using var tabBar = ImRaii.TabBar("SirenTabs");
        if (!tabBar.Success)
        {
            return;
        }

        using (var trackingTab = ImRaii.TabItem("Tracking"))
        {
            if (trackingTab.Success)
            {
                DrawTrackingTab(s);
            }
        }

        using (var dictTab = ImRaii.TabItem("Callouts & Dictionary"))
        {
            if (dictTab.Success)
            {
                DrawDictionaryTab(s);
            }
        }

        using (var pronTab = ImRaii.TabItem("Pronunciation"))
        {
            if (pronTab.Success)
            {
                DrawPronunciationTab(s);
            }
        }

        using (var ttsTab = ImRaii.TabItem("TTS Engine"))
        {
            if (ttsTab.Success)
            {
                DrawTtsTab(s);
            }
        }

        using (var cactbotTab = ImRaii.TabItem("Cactbot / IINACT"))
        {
            if (cactbotTab.Success)
            {
                DrawCactbotTab(s);
            }
        }

        using (var overlayTab = ImRaii.TabItem("Overlay"))
        {
            if (overlayTab.Success)
            {
                DrawOverlayTab(s);
            }
        }
    }

    private void DrawTrackingTab(SirenSettings s)
    {
        var changed = false;

        var announceCasts = s.AnnounceEnemyCasts;
        if (ImGui.Checkbox("Enable enemy cast-bar callouts", ref announceCasts))
        {
            s.AnnounceEnemyCasts = announceCasts;
            if (!s.AnnounceEnemyCasts && !s.OverlayEnabled)
            {
                tracker.Reset();
            }

            changed = true;
        }

        if (!s.AnnounceEnemyCasts)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1.0f, 0.82f, 0.40f, 1.0f)))
            {
                ImGui.TextWrapped(s.OverlayEnabled
                    ? "Enemy cast-bar callouts are disabled (TTS-service / Cactbot-only mode). The cast-bar overlay still uses Watch Sources below."
                    : "Enemy cast-bar callouts are disabled (TTS-service / Cactbot-only mode). Cactbot bridge, IPC, and Test Speak remain active.");
            }
        }

        using (ImRaii.Disabled(!s.AnnounceEnemyCasts))
        {
            var combatOnly = s.CombatOnly;
            if (ImGui.Checkbox("Announce only while in combat", ref combatOnly))
            {
                s.CombatOnly = combatOnly;
                changed = true;
            }

            var ignoreUntargetable = s.IgnoreUntargetable;
            if (ImGui.Checkbox("Ignore untargetable enemies / objects / NPCs", ref ignoreUntargetable))
            {
                s.IgnoreUntargetable = ignoreUntargetable;
                changed = true;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Skips casts from untargetable actors (invisible helper NPCs, props, phase objects).\nNote: A few raids cast real mechanics from untargetable helper actors; uncheck if you want those back.");
            }

            var interruptibleOnly = s.AnnounceInterruptibleOnly;
            if (ImGui.Checkbox("Announce interruptible casts only", ref interruptibleOnly))
            {
                s.AnnounceInterruptibleOnly = interruptibleOnly;
                changed = true;
            }
        }

        using (ImRaii.Disabled(!s.AnnounceEnemyCasts && !s.OverlayEnabled))
        {
            ImGui.TextUnformatted("Watch Sources:");
            var wt = s.WatchTarget;
            if (ImGui.Checkbox("Target", ref wt))
            {
                s.WatchTarget = wt;
                changed = true;
            }

            ImGui.SameLine();
            var wft = s.WatchFocusTarget;
            if (ImGui.Checkbox("Focus Target", ref wft))
            {
                s.WatchFocusTarget = wft;
                changed = true;
            }

            ImGui.SameLine();
            var wtot = s.WatchTargetOfTarget;
            if (ImGui.Checkbox("Target of Target", ref wtot))
            {
                s.WatchTargetOfTarget = wtot;
                changed = true;
            }

            ImGui.SameLine();
            var wb = s.WatchBosses;
            if (ImGui.Checkbox("Auto-detected Bosses", ref wb))
            {
                s.WatchBosses = wb;
                changed = true;
            }

            if (s.WatchBosses)
            {
                var mult = s.BossHpMultiplier;
                if (ImGui.SliderFloat("Boss HP multiplier (x player HP)", ref mult, 1.0f, 50.0f, "%.1fx"))
                {
                    s.BossHpMultiplier = mult;
                    changed = true;
                }

                var minHp = (int)Math.Min(int.MaxValue, s.BossMinAbsoluteHp);
                if (ImGui.InputInt("Boss minimum absolute HP", ref minHp, 10_000, 50_000))
                {
                    s.BossMinAbsoluteHp = (uint)Math.Max(0, minHp);
                    changed = true;
                }
            }
        }

        using (ImRaii.Disabled(!s.AnnounceEnemyCasts))
        {
            var minCast = s.MinCastTimeSeconds;
            if (ImGui.SliderFloat("Minimum cast time (seconds)", ref minCast, 0.0f, 10.0f, "%.1fs"))
            {
                s.MinCastTimeSeconds = minCast;
                changed = true;
            }

            var debounce = s.DebounceMilliseconds;
            if (ImGui.SliderInt("Debounce window (ms)", ref debounce, 0, 2000))
            {
                s.DebounceMilliseconds = debounce;
                changed = true;
            }
        }

        var enableIpc = s.EnableIpc;
        if (ImGui.Checkbox("Allow third-party plugin IPC (Siren.Speak)", ref enableIpc))
        {
            s.EnableIpc = enableIpc;
            changed = true;
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Duty & Zone Filters");

        using (ImRaii.Disabled(!s.AnnounceEnemyCasts))
        {
            var zone = getCurrentZone();
            var isZoneMuted = ZoneFilterEvaluator.IsCastTrackingMuted(zone, s, out var muteReason);
            var zoneLabel = zone.TerritoryId == 0
                ? "Current zone: (not logged in / unknown)"
                : $"Current zone: {TextSanitizer.SanitizeText(zone.ZoneName)} [{ZoneContext.GetCategoryLabel(zone.Category)}{(zone.IsHighEndDuty ? " - High-End" : string.Empty)}] (ID {zone.TerritoryId})";
            ImGui.TextWrapped(isZoneMuted ? $"{zoneLabel} -- MUTED ({muteReason})" : zoneLabel);

            if (zone.TerritoryId != 0)
            {
                var isThisZoneListed = s.MutedTerritoryIds.Contains(zone.TerritoryId);
                if (ImGui.SmallButton(isThisZoneListed ? "Unmute Current Zone" : "Mute Current Zone"))
                {
                    if (isThisZoneListed)
                    {
                        s.MutedTerritoryIds.Remove(zone.TerritoryId);
                    }
                    else
                    {
                        s.MutedTerritoryIds.Add(zone.TerritoryId);
                    }

                    changed = true;
                }

                ImGui.SameLine();
            }

            if (ImGui.SmallButton("Cactbot Preset (Mute Trials/Raids/Ultimates)"))
            {
                ZoneFilterEvaluator.ApplyCactbotDutyPreset(s);
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Clear Duty Filters"))
            {
                ZoneFilterEvaluator.ClearDutyFilters(s);
                changed = true;
            }

            var muteHighEnd = s.MuteInHighEndDutiesOnly;
            if (ImGui.Checkbox("Mute in High-End Duties (Extreme / Savage / Ultimate)", ref muteHighEnd))
            {
                s.MuteInHighEndDutiesOnly = muteHighEnd;
                changed = true;
            }

            ImGui.TextUnformatted("Mute in:");
            ImGui.SameLine();
            var mOpen = s.MuteInOpenWorld;
            if (ImGui.Checkbox("Open World", ref mOpen)) { s.MuteInOpenWorld = mOpen; changed = true; }
            ImGui.SameLine();
            var mDun = s.MuteInDungeons;
            if (ImGui.Checkbox("Dungeons", ref mDun)) { s.MuteInDungeons = mDun; changed = true; }
            ImGui.SameLine();
            var mTri = s.MuteInTrials;
            if (ImGui.Checkbox("Trials", ref mTri)) { s.MuteInTrials = mTri; changed = true; }
            ImGui.SameLine();
            var mRaid = s.MuteInRaids;
            if (ImGui.Checkbox("Raids", ref mRaid)) { s.MuteInRaids = mRaid; changed = true; }

            var mUlt = s.MuteInUltimates;
            if (ImGui.Checkbox("Ultimates", ref mUlt)) { s.MuteInUltimates = mUlt; changed = true; }
            ImGui.SameLine();
            var mDeep = s.MuteInDeepAndVariantDungeons;
            if (ImGui.Checkbox("Deep/Variant", ref mDeep)) { s.MuteInDeepAndVariantDungeons = mDeep; changed = true; }
            ImGui.SameLine();
            var mField = s.MuteInFieldOperations;
            if (ImGui.Checkbox("Field Ops", ref mField)) { s.MuteInFieldOperations = mField; changed = true; }
            ImGui.SameLine();
            var mPvp = s.MuteInPvP;
            if (ImGui.Checkbox("PvP", ref mPvp)) { s.MuteInPvP = mPvp; changed = true; }

            if (s.MutedTerritoryIds.Count > 0)
            {
                using var tree = ImRaii.TreeNode($"Muted Zone IDs ({s.MutedTerritoryIds.Count})##MutedZones");
                if (tree.Success)
                {
                    uint? removeZoneId = null;
                    for (var i = 0; i < s.MutedTerritoryIds.Count; i++)
                    {
                        var tid = s.MutedTerritoryIds[i];
                        using (ImRaii.PushId(i))
                        {
                            ImGui.TextUnformatted($"Territory ID: {tid}");
                            ImGui.SameLine();
                            if (ImGui.SmallButton("X"))
                            {
                                removeZoneId = tid;
                            }
                        }
                    }

                    if (removeZoneId is uint toRemove)
                    {
                        s.MutedTerritoryIds.Remove(toRemove);
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            saveConfig();
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Recent Casts");
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear##RecentCasts"))
        {
            tracker.ClearRecentCasts();
        }

        using var table = ImRaii.Table("RecentCastsTable", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp, new Vector2(0, 240));
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Action (ID)", ImGuiTableColumnFlags.WidthStretch, 2.0f);
        ImGui.TableSetupColumn("Caster", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Sources", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 175f);
        ImGui.TableHeadersRow();

        var rowIdx = 0;
        foreach (var ev in tracker.RecentCasts)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted($"{TextSanitizer.SanitizeText(ev.Snapshot.ActionName)} ({ev.Snapshot.ActionId})");

            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted(TextSanitizer.SanitizeText(ev.Snapshot.CasterName));

            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted(ev.Snapshot.Sources.ToString());

            ImGui.TableSetColumnIndex(3);
            ImGui.TextUnformatted(ev.WasMuted
                ? $"Muted: {TextSanitizer.SanitizeText(ev.MuteReason)}"
                : TextSanitizer.SanitizeText(ev.FormattedText));

            ImGui.TableSetColumnIndex(4);
            using (ImRaii.PushId(rowIdx++))
            {
                if (ImGui.SmallButton("Mute"))
                {
                    AddOrUpdateActionIdMute(s, ev.Snapshot.ActionId);
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Override"))
                {
                    newRuleMatchKind = (int)DictionaryMatchKind.ActionId;
                    newRulePattern = ev.Snapshot.ActionId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    newRuleReplacement = ev.Snapshot.ActionName;
                    newRuleMute = false;
                    setStatus($"Pre-filled override for Action #{ev.Snapshot.ActionId} in Callouts & Dictionary.");
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Speak"))
                {
                    var text = string.IsNullOrWhiteSpace(ev.FormattedText) ? ev.Snapshot.ActionName : ev.FormattedText;
                    speakCallback(text);
                }
            }
        }
    }

    private void DrawDictionaryTab(SirenSettings s)
    {
        var changed = false;

        var template = s.CalloutTemplate;
        if (ImGui.InputText("Callout template", ref template, 256))
        {
            s.CalloutTemplate = template;
            changed = true;
        }
        ImGui.TextDisabled("Tokens: {interrupt}  {type}  {action}  {caster}  {target}");

        var incInterrupt = s.IncludeInterruptPrefix;
        if (ImGui.Checkbox("Include interrupt prefix", ref incInterrupt))
        {
            s.IncludeInterruptPrefix = incInterrupt;
            changed = true;
        }

        if (s.IncludeInterruptPrefix)
        {
            var intPrefix = s.InterruptPrefix;
            if (ImGui.InputText("Interrupt prefix", ref intPrefix, 64))
            {
                s.InterruptPrefix = intPrefix;
                changed = true;
            }
        }

        var incType = s.IncludeDamageTypePrefix;
        if (ImGui.Checkbox("Include damage type prefix", ref incType))
        {
            s.IncludeDamageTypePrefix = incType;
            changed = true;
        }

        if (s.IncludeDamageTypePrefix)
        {
            var phys = s.PhysicalPrefix;
            if (ImGui.InputText("Physical prefix", ref phys, 64))
            {
                s.PhysicalPrefix = phys;
                changed = true;
            }

            var mag = s.MagicPrefix;
            if (ImGui.InputText("Magic prefix", ref mag, 64))
            {
                s.MagicPrefix = mag;
                changed = true;
            }

            var una = s.UnaspectedPrefix;
            if (ImGui.InputText("Unaspected prefix", ref una, 64))
            {
                s.UnaspectedPrefix = una;
                changed = true;
            }
        }

        var announceUnknown = s.AnnounceUnknownActions;
        if (ImGui.Checkbox("Announce actions containing 'Unknown' or empty names", ref announceUnknown))
        {
            s.AnnounceUnknownActions = announceUnknown;
            changed = true;
        }

        if (changed)
        {
            saveConfig();
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Import ACT.UltraScouter TTSDictionary.*.txt:");
        ImGui.InputText("File path##ImportDict", ref importPath, 512);
        ImGui.SameLine();
        if (ImGui.Button("Import##ImportDict"))
        {
            try
            {
                var imported = UltraScouterDictionaryImporter.ImportFromFile(importPath);
                s.DictionaryRules.AddRange(imported);
                saveConfig();
                importMessage = $"Imported {imported.Count} rules.";
            }
            catch (Exception ex)
            {
                importMessage = $"Import failed: {TextSanitizer.SanitizeText(ex.Message)}";
            }
        }

        if (!string.IsNullOrEmpty(importMessage))
        {
            var isImportErr = importMessage.StartsWith("Import failed:", StringComparison.OrdinalIgnoreCase);
            var color = isImportErr
                ? new Vector4(1f, 0.45f, 0.40f, 1f)
                : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            using (ImRaii.PushColor(ImGuiCol.Text, color))
            {
                ImGui.TextWrapped(importMessage);
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Add Dictionary / Mute Rule");
        ImGui.SetNextItemWidth(130);
        ImGui.Combo("Match##NewRule", ref newRuleMatchKind, MatchKindLabels, MatchKindLabels.Length);
        ImGui.InputText("Pattern (ID / name / regex)##NewRule", ref newRulePattern, 256);
        ImGui.InputText("Replacement (empty = mute)##NewRule", ref newRuleReplacement, 256);
        ImGui.Checkbox("Mute##NewRule", ref newRuleMute);
        ImGui.SameLine();
        if (ImGui.Button("Add Rule"))
        {
            var matchKind = (DictionaryMatchKind)newRuleMatchKind;
            if (string.IsNullOrWhiteSpace(newRulePattern))
            {
                newRuleError = "Pattern cannot be empty.";
            }
            else if (matchKind == DictionaryMatchKind.Regex && !CalloutFormatter.TryValidateRegex(newRulePattern, out var regexErr))
            {
                newRuleError = regexErr ?? "Invalid regex.";
            }
            else
            {
                s.DictionaryRules.Add(new DictionaryRule
                {
                    Enabled = true,
                    MatchKind = matchKind,
                    Pattern = newRulePattern.Trim(),
                    Replacement = newRuleReplacement.Trim(),
                    Mute = newRuleMute || string.IsNullOrWhiteSpace(newRuleReplacement),
                });
                newRulePattern = string.Empty;
                newRuleReplacement = string.Empty;
                newRuleMute = false;
                newRuleError = string.Empty;
                saveConfig();
            }
        }

        if (!string.IsNullOrEmpty(newRuleError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f)))
            {
                ImGui.TextWrapped(newRuleError);
            }
        }

        ImGui.TextDisabled("Priority: Action ID -> Exact Name -> Regex");

        using var table = ImRaii.Table("DictionaryRulesTable", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp, new Vector2(0, 200));
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 34f);
        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthFixed, 90f);
        ImGui.TableSetupColumn("Pattern", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Replacement / Mute", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Order / Del", ImGuiTableColumnFlags.WidthFixed, 105f);
        ImGui.TableHeadersRow();

        var removeIdx = -1;
        var swapA = -1;
        var swapB = -1;

        for (var i = 0; i < s.DictionaryRules.Count; i++)
        {
            var rule = s.DictionaryRules[i];
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow();

            ImGui.TableSetColumnIndex(0);
            var ruleEnabled = rule.Enabled;
            if (ImGui.Checkbox("##On", ref ruleEnabled))
            {
                rule.Enabled = ruleEnabled;
                saveConfig();
            }

            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted(MatchKindLabels[(int)rule.MatchKind]);

            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted(TextSanitizer.SanitizeText(rule.Pattern));

            ImGui.TableSetColumnIndex(3);
            ImGui.TextUnformatted(rule.Mute || string.IsNullOrWhiteSpace(rule.Replacement)
                ? "[MUTED]"
                : TextSanitizer.SanitizeText(rule.Replacement));

            ImGui.TableSetColumnIndex(4);
            if (ImGui.SmallButton("^") && i > 0)
            {
                swapA = i;
                swapB = i - 1;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("v") && i + 1 < s.DictionaryRules.Count)
            {
                swapA = i;
                swapB = i + 1;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("X"))
            {
                removeIdx = i;
            }
        }

        if (swapA >= 0 && swapB >= 0)
        {
            (s.DictionaryRules[swapA], s.DictionaryRules[swapB]) = (s.DictionaryRules[swapB], s.DictionaryRules[swapA]);
            saveConfig();
        }
        else if (removeIdx >= 0)
        {
            s.DictionaryRules.RemoveAt(removeIdx);
            saveConfig();
        }
    }

    private void DrawTtsTab(SirenSettings s)
    {
        var providerIdx = (int)s.ActiveProvider;
        if (ImGui.Combo("TTS Provider", ref providerIdx, ProviderLabels, ProviderLabels.Length))
        {
            s.ActiveProvider = (TtsProviderType)providerIdx;
            saveConfig();
        }

        ImGui.TextDisabled("API keys are stored encrypted separately in siren.secrets.json (never in Siren.json).");
        ImGui.Separator();

        var changed = s.ActiveProvider switch
        {
            TtsProviderType.OpenAiCompatible => DrawOpenAiConfig(s.OpenAi),
            TtsProviderType.Voicevox => DrawVoicevoxConfig(s.Voicevox),
            TtsProviderType.GoogleCloud => DrawGoogleCloudConfig(s.GoogleCloud),
            TtsProviderType.AmazonPolly => DrawAmazonPollyConfig(s.AmazonPolly),
            TtsProviderType.AzureSpeech => DrawAzureSpeechConfig(s.AzureSpeech),
            TtsProviderType.ElevenLabs => DrawElevenLabsConfig(s.ElevenLabs),
            _ => false,
        };

        ImGui.Separator();
        ImGui.TextUnformatted("Audio Playback & Cache");

        var currentDeviceIdx = 0;
        var deviceNames = new string[cachedDevices.Count];
        for (var i = 0; i < cachedDevices.Count; i++)
        {
            deviceNames[i] = cachedDevices[i].Name;
            if (cachedDevices[i].DeviceNumber == s.OutputDeviceNumber)
            {
                currentDeviceIdx = i;
            }
        }

        ImGui.SetNextItemWidth(360);
        if (ImGui.Combo("Output device", ref currentDeviceIdx, deviceNames, deviceNames.Length))
        {
            s.OutputDeviceNumber = cachedDevices[currentDeviceIdx].DeviceNumber;
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.Button("Refresh##Devices"))
        {
            cachedDevices = audioPlayer.GetOutputDevices();
        }

        var volume = s.Volume;
        if (ImGui.SliderFloat("Volume", ref volume, 0.0f, 1.5f, "%.2f"))
        {
            s.Volume = volume;
            changed = true;
        }

        var queue = s.QueueSpeech;
        if (ImGui.Checkbox("Queue speech sequentially (instead of overlapping)", ref queue))
        {
            s.QueueSpeech = queue;
            changed = true;
        }

        var sepMs = s.CalloutSeparationMilliseconds;
        if (ImGui.SliderInt("Callout separation gap (ms)##TtsSeparation", ref sepMs, 0, 1500))
        {
            s.CalloutSeparationMilliseconds = sepMs;
            changed = true;
        }

        var diskCache = s.EnableDiskCache;
        if (ImGui.Checkbox("Enable disk audio cache (SHA-256 keyed)", ref diskCache))
        {
            s.EnableDiskCache = diskCache;
            changed = true;
        }

        if (s.EnableDiskCache)
        {
            var maxMb = s.MaxDiskCacheMegabytes;
            if (ImGui.SliderInt("Max disk cache (MB)", ref maxMb, 10, 1024))
            {
                s.MaxDiskCacheMegabytes = maxMb;
                changed = true;
            }

            var variants = Math.Clamp(s.CacheVariantsPerPhrase, 1, AudioDiskCache.MaxVariants);
            if (ImGui.SliderInt("Inflection variants cached per phrase", ref variants, 1, AudioDiskCache.MaxVariants))
            {
                s.CacheVariantsPerPhrase = variants;
                changed = true;
            }

            if (s.CacheVariantsPerPhrase > 1)
            {
                var bgWarm = s.BackgroundWarmExtraVariants;
                if (ImGui.Checkbox("Warm extra variants in the background", ref bgWarm))
                {
                    s.BackgroundWarmExtraVariants = bgWarm;
                    changed = true;
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("Checked: plays a cached take immediately and quietly synthesizes the next missing take in the background.\nUnchecked: synthesizes extra takes strictly on demand (no background API calls).");
                }
            }

            var punctVars = s.UsePunctuationInflectionVariants;
            if (ImGui.Checkbox("Vary inflection with trailing punctuation", ref punctVars))
            {
                s.UsePunctuationInflectionVariants = punctVars;
                changed = true;
            }

            if (s.UsePunctuationInflectionVariants)
            {
                if (ImGui.InputText("Variant punctuation suffixes (comma-separated)", ref variantSuffixCsv, 128))
                {
                    s.VariantPunctuationSuffixes = TextNormalizer.ParseSuffixCsv(variantSuffixCsv);
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    variantSuffixCsv = string.Join(", ", TextNormalizer.SanitizeSuffixList(s.VariantPunctuationSuffixes));
                }

                ImGui.TextDisabled("Allowed characters: . ! ? … (replaces existing trailing punctuation so takes don't stack).");
            }

            if (s.CacheVariantsPerPhrase > 1)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
                {
                    ImGui.TextWrapped($"Cold-cache cost note: {s.CacheVariantsPerPhrase} variants can make up to {s.CacheVariantsPerPhrase}x API calls per phrase until slots fill; once cached, playback is free. Trailing punctuation lets both deterministic and generative voices vary inflection.");
                }
            }

            ImGui.TextDisabled($"Current cache size: {Interlocked.Read(ref cachedDiskSizeBytes) / (1024.0 * 1024.0):0.00} MB");
            ImGui.SameLine();
            if (ImGui.SmallButton("Refresh##Cache"))
            {
                Interlocked.Exchange(ref cachedDiskSizeBytes, orchestrator.GetCacheSizeBytes());
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Clear Cache"))
            {
                orchestrator.ClearCache();
                Interlocked.Exchange(ref cachedDiskSizeBytes, orchestrator.GetCacheSizeBytes());
            }
        }

        if (changed)
        {
            saveConfig();
        }

        ImGui.Separator();
        ImGui.InputText("Test phrase", ref testText, 256);
        ImGui.SameLine();
        if (ImGui.Button("Test Speak"))
        {
            if (!string.IsNullOrWhiteSpace(testText))
            {
                speakCallback(testText);
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Test Next Variant"))
        {
            if (!string.IsNullOrWhiteSpace(testText))
            {
                var count = Math.Clamp(s.CacheVariantsPerPhrase, 1, AudioDiskCache.MaxVariants);
                var idx = testVariantCursor % Math.Max(1, count);
                testVariantCursor = (idx + 1) % Math.Max(1, count);
                StartPlaySpecificVariant(testText, idx, s.Clone());
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(orchestrator.LastSpokenTake is null))
        {
            if (ImGui.Button("Re-roll Last Take"))
            {
                StartRerollLastTake(s.Clone());
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Stop All##TtsTab"))
        {
            orchestrator.StopAll();
        }

        if (!string.IsNullOrEmpty(variantActionMessage))
        {
            var col = variantActionIsError
                ? new Vector4(1.0f, 0.45f, 0.40f, 1.0f)
                : new Vector4(0.38f, 0.88f, 0.56f, 1.0f);
            using (ImRaii.PushColor(ImGuiCol.Text, col))
            {
                ImGui.TextWrapped(variantActionMessage);
            }
        }
    }

    private static bool DrawOpenAiConfig(OpenAiTtsConfig cfg)
    {
        var changed = false;

        ImGui.TextDisabled("Presets:");
        ImGui.SameLine();
        if (ImGui.SmallButton("Kokoro-FastAPI"))
        {
            cfg.BaseUrl = "http://127.0.0.1:8880/v1";
            cfg.Model = "kokoro";
            cfg.Voice = "af_heart";
            cfg.ResponseFormat = "wav";
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("Speaches / Piper"))
        {
            cfg.BaseUrl = "http://127.0.0.1:8000/v1";
            cfg.Model = "speaches-ai/Kokoro-82M-v1.0-ONNX";
            cfg.Voice = "af_heart";
            cfg.ResponseFormat = "wav";
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("OpenAI (legacy)"))
        {
            cfg.BaseUrl = "https://api.openai.com/v1";
            cfg.Model = "gpt-4o-mini-tts";
            cfg.Voice = "alloy";
            cfg.ResponseFormat = "wav";
            changed = true;
        }

        if (cfg.BaseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1.0f, 0.82f, 0.40f, 1.0f)))
            {
                ImGui.TextWrapped("Warning: OpenAI deprecates and shuts down /v1/audio/speech models (gpt-4o-mini-tts, tts-1, tts-1-hd) on Jan 6, 2027. Prefer a self-hosted server (Kokoro-FastAPI, Speaches) or another cloud provider.");
            }
        }

        var url = cfg.BaseUrl;
        if (ImGui.InputText("Base URL", ref url, 256)) { cfg.BaseUrl = url; changed = true; }
        var key = cfg.ApiKey;
        if (ImGui.InputText("API Key (optional for local)", ref key, 256, ImGuiInputTextFlags.Password)) { cfg.ApiKey = key; changed = true; }
        var model = cfg.Model;
        if (ImGui.InputText("Model", ref model, 128)) { cfg.Model = model; changed = true; }
        var voice = cfg.Voice;
        if (ImGui.InputText("Voice", ref voice, 128)) { cfg.Voice = voice; changed = true; }
        var speed = cfg.Speed;
        if (ImGui.SliderFloat("Speed", ref speed, 0.25f, 4.0f, "%.2f")) { cfg.Speed = speed; changed = true; }
        var fmtIdx = string.Equals(cfg.ResponseFormat, "mp3", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (ImGui.Combo("Format", ref fmtIdx, OpenAiFormats, OpenAiFormats.Length)) { cfg.ResponseFormat = OpenAiFormats[fmtIdx]; changed = true; }
        var localHttp = cfg.AllowInsecureLocalHttp;
        if (ImGui.Checkbox("Allow HTTP for localhost / loopback", ref localHttp)) { cfg.AllowInsecureLocalHttp = localHttp; changed = true; }
        var lanHttp = cfg.AllowInsecureLanHttp;
        if (ImGui.Checkbox("Allow HTTP for non-loopback LAN hosts (insecure)", ref lanHttp)) { cfg.AllowInsecureLanHttp = lanHttp; changed = true; }
        return changed;
    }

    private bool DrawVoicevoxConfig(VoicevoxTtsConfig cfg)
    {
        var changed = false;

        ImGui.TextDisabled("Presets:");
        ImGui.SameLine();
        if (ImGui.SmallButton("VOICEVOX (50021)")) { cfg.BaseUrl = "http://127.0.0.1:50021"; changed = true; }
        ImGui.SameLine();
        if (ImGui.SmallButton("AivisSpeech (10101)")) { cfg.BaseUrl = "http://127.0.0.1:10101"; changed = true; }
        ImGui.SameLine();
        if (ImGui.SmallButton("SHAREVOX (50025)")) { cfg.BaseUrl = "http://127.0.0.1:50025"; changed = true; }

        ImGui.TextDisabled("Supports VOICEVOX-compatible /speakers + /audio_query + /synthesis engines (COEIROINK v2 requires a compatibility bridge).");

        var url = cfg.BaseUrl;
        if (ImGui.InputText("Base URL", ref url, 256)) { cfg.BaseUrl = url; changed = true; }
        var speakerId = cfg.SpeakerId;
        if (ImGui.InputInt("Speaker ID", ref speakerId)) { cfg.SpeakerId = Math.Max(0, speakerId); changed = true; }

        ImGui.SameLine();
        using (ImRaii.Disabled(isFetchingSpeakers))
        {
            if (ImGui.Button(isFetchingSpeakers ? "Fetching..." : "Fetch Speakers"))
            {
                FetchVoicevoxSpeakersAsync(cfg);
            }
        }

        var fetchMsg = speakerFetchMessage;
        if (!string.IsNullOrEmpty(fetchMsg))
        {
            var isFetchErr = fetchMsg.StartsWith("Failed:", StringComparison.OrdinalIgnoreCase);
            var color = isFetchErr
                ? new Vector4(1f, 0.45f, 0.40f, 1f)
                : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            using (ImRaii.PushColor(ImGuiCol.Text, color))
            {
                ImGui.TextWrapped(fetchMsg);
            }
        }

        var speakersSnapshot = voicevoxSpeakers;
        if (speakersSnapshot.Count > 0)
        {
            var options = speakersSnapshot
                .SelectMany(sp => sp.Styles.Select(st => (Id: st.Id, Label: $"{sp.Name} - {st.Name} ({st.Id})")))
                .ToArray();

            var labels = options.Select(o => o.Label).ToArray();
            var idx = Array.FindIndex(options, o => o.Id == cfg.SpeakerId);
            if (idx < 0)
            {
                idx = 0;
            }

            if (ImGui.Combo("Speaker List", ref idx, labels, labels.Length))
            {
                cfg.SpeakerId = options[idx].Id;
                changed = true;
            }
        }

        var speed = cfg.SpeedScale;
        if (ImGui.SliderFloat("Speed scale", ref speed, 0.5f, 2.0f, "%.2f")) { cfg.SpeedScale = speed; changed = true; }
        var pitch = cfg.PitchScale;
        if (ImGui.SliderFloat("Pitch scale", ref pitch, -0.15f, 0.15f, "%.3f")) { cfg.PitchScale = pitch; changed = true; }
        var intonation = cfg.IntonationScale;
        if (ImGui.SliderFloat("Intonation scale", ref intonation, 0.0f, 2.0f, "%.2f")) { cfg.IntonationScale = intonation; changed = true; }
        var vol = cfg.VolumeScale;
        if (ImGui.SliderFloat("Volume scale", ref vol, 0.0f, 2.0f, "%.2f")) { cfg.VolumeScale = vol; changed = true; }
        var localHttp = cfg.AllowInsecureLocalHttp;
        if (ImGui.Checkbox("Allow HTTP for localhost / loopback##VV", ref localHttp)) { cfg.AllowInsecureLocalHttp = localHttp; changed = true; }
        var lanHttp = cfg.AllowInsecureLanHttp;
        if (ImGui.Checkbox("Allow HTTP for non-loopback LAN hosts (insecure)##VV", ref lanHttp)) { cfg.AllowInsecureLanHttp = lanHttp; changed = true; }
        return changed;
    }

    private void FetchVoicevoxSpeakersAsync(VoicevoxTtsConfig cfg)
    {
        isFetchingSpeakers = true;
        speakerFetchMessage = "Loading speakers...";
        var snapshot = new VoicevoxTtsConfig
        {
            BaseUrl = cfg.BaseUrl,
            AllowInsecureLocalHttp = cfg.AllowInsecureLocalHttp,
            AllowInsecureLanHttp = cfg.AllowInsecureLanHttp,
        };

        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                var list = await voicevoxProvider.FetchSpeakersAsync(snapshot, cts.Token).ConfigureAwait(false);
                voicevoxSpeakers = list;
                speakerFetchMessage = $"Loaded {list.Count} speakers.";
            }
            catch (OperationCanceledException) when (disposeCts.IsCancellationRequested)
            {
                // Normal plugin unload.
            }
            catch (Exception ex)
            {
                speakerFetchMessage = $"Failed: {TextSanitizer.SanitizeError(ex.Message)}";
            }
            finally
            {
                isFetchingSpeakers = false;
            }
        });
    }

    private bool DrawGoogleCloudConfig(GoogleCloudTtsConfig cfg)
    {
        var changed = false;
        var apiKey = cfg.ApiKey;
        if (ImGui.InputText("API Key (X-Goog-Api-Key)", ref apiKey, 256, ImGuiInputTextFlags.Password))
        {
            cfg.ApiKey = apiKey;
            changed = true;
        }
        var apiKeyActive = ImGui.IsItemActive();
        var apiKeyCommitted = ImGui.IsItemDeactivatedAfterEdit();

        var bearer = cfg.BearerToken;
        if (ImGui.InputText("OAuth Bearer Token (optional)", ref bearer, 512, ImGuiInputTextFlags.Password))
        {
            cfg.BearerToken = bearer;
            changed = true;
        }
        var bearerActive = ImGui.IsItemActive();
        var bearerCommitted = ImGui.IsItemDeactivatedAfterEdit();

        var hasCreds = !string.IsNullOrWhiteSpace(cfg.ApiKey) || !string.IsNullOrWhiteSpace(cfg.BearerToken);
        if (!hasCreds)
        {
            CancelAndClearGoogleVoices();
        }
        else if (!apiKeyActive && !bearerActive)
        {
            var fingerprint = ComputeGoogleAuthFingerprint(cfg);
            if (!string.Equals(lastGoogleFetchFingerprint, fingerprint, StringComparison.Ordinal)
                || ((apiKeyCommitted || bearerCommitted) && googleVoices.Count == 0 && !isFetchingGoogleVoices))
            {
                FetchGoogleVoicesAsync(cfg, fingerprint);
            }
        }

        var voicesSnapshot = googleVoices;
        var languagesSnapshot = googleLanguages;
        var fetchMsg = googleVoiceFetchMessage;

        using (ImRaii.Disabled(isFetchingGoogleVoices || !hasCreds))
        {
            var buttonLabel = isFetchingGoogleVoices
                ? "Fetching Voices..."
                : voicesSnapshot.Count > 0 ? "Refresh Voices" : "Fetch Voices";
            if (ImGui.Button(buttonLabel))
            {
                FetchGoogleVoicesAsync(cfg, ComputeGoogleAuthFingerprint(cfg));
            }
        }

        if (voicesSnapshot.Count > 0)
        {
            ImGui.SameLine();
            ImGui.Checkbox("Manual entry##GoogleManual", ref googleManualVoiceEntry);
            ImGui.SameLine();
            ImGui.Checkbox("Free-tier only##GoogleFreeOnly", ref googleFreeTierOnly);
        }

        if (!string.IsNullOrEmpty(fetchMsg))
        {
            var isFetchErr = fetchMsg.StartsWith("Failed:", StringComparison.OrdinalIgnoreCase);
            var color = isFetchErr
                ? new Vector4(1f, 0.45f, 0.40f, 1f)
                : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            using (ImRaii.PushColor(ImGuiCol.Text, color))
            {
                ImGui.TextWrapped(fetchMsg);
            }
        }

        if (voicesSnapshot.Count > 0 && !googleManualVoiceEntry)
        {
            var langPreview = string.IsNullOrWhiteSpace(cfg.LanguageCode) ? "(Select language)" : cfg.LanguageCode;
            using (var langCombo = ImRaii.Combo("Language Code", langPreview))
            {
                if (langCombo.Success)
                {
                    for (var i = 0; i < languagesSnapshot.Count; i++)
                    {
                        var langCode = languagesSnapshot[i];
                        var isSelected = string.Equals(cfg.LanguageCode.Trim(), langCode, StringComparison.OrdinalIgnoreCase);
                        using (ImRaii.PushId(i))
                        {
                            if (ImGui.Selectable(langCode, isSelected))
                            {
                                cfg.LanguageCode = langCode;
                                changed = true;
                                googleVoiceFilter = string.Empty;

                                var langVoices = GoogleCloudTtsProvider.FilterVoicesByLanguage(voicesSnapshot, langCode);
                                var currentMatches = langVoices.Any(v =>
                                    string.Equals(v.Name, cfg.VoiceName.Trim(), StringComparison.OrdinalIgnoreCase));
                                if (!currentMatches)
                                {
                                    var defaultVoice = GoogleCloudTtsProvider.SelectDefaultVoiceForLanguage(voicesSnapshot, langCode);
                                    if (defaultVoice is not null)
                                    {
                                        cfg.VoiceName = defaultVoice.Name;
                                    }
                                }
                            }
                        }

                        if (isSelected)
                        {
                            ImGui.SetItemDefaultFocus();
                        }
                    }
                }
            }

            ImGui.InputText("Filter voices##GoogleVoiceFilter", ref googleVoiceFilter, 64);
            if (!string.IsNullOrEmpty(googleVoiceFilter))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear##GoogleVoiceFilter"))
                {
                    googleVoiceFilter = string.Empty;
                }
            }

            if (!ReferenceEquals(cachedGoogleVoicesRef, voicesSnapshot)
                || !string.Equals(cachedGoogleLang, cfg.LanguageCode, StringComparison.Ordinal)
                || !string.Equals(cachedGoogleFilter, googleVoiceFilter, StringComparison.Ordinal)
                || cachedGoogleFreeTierOnly != googleFreeTierOnly)
            {
                cachedGoogleVoicesRef = voicesSnapshot;
                cachedGoogleLang = cfg.LanguageCode;
                cachedGoogleFilter = googleVoiceFilter;
                cachedGoogleFreeTierOnly = googleFreeTierOnly;
                cachedFilteredGoogleVoices = GoogleCloudTtsProvider.FilterVoicesByLanguage(
                    voicesSnapshot,
                    cfg.LanguageCode,
                    googleVoiceFilter,
                    googleFreeTierOnly);
            }

            var matchedVoice = voicesSnapshot.FirstOrDefault(v =>
                string.Equals(v.Name, cfg.VoiceName.Trim(), StringComparison.OrdinalIgnoreCase));
            var voicePreview = matchedVoice is not null
                ? GoogleCloudTtsProvider.FormatVoiceDisplayLabel(matchedVoice)
                : string.IsNullOrWhiteSpace(cfg.VoiceName) ? "(Select voice)" : TextSanitizer.SanitizeText(cfg.VoiceName);

            using (var voiceCombo = ImRaii.Combo("Voice Name", voicePreview))
            {
                if (voiceCombo.Success)
                {
                    if (cachedFilteredGoogleVoices.Count == 0)
                    {
                        ImGui.TextDisabled("No matching voices for this language/filter.");
                    }
                    else
                    {
                        for (var i = 0; i < cachedFilteredGoogleVoices.Count; i++)
                        {
                            var voiceInfo = cachedFilteredGoogleVoices[i];
                            var isSelected = string.Equals(cfg.VoiceName.Trim(), voiceInfo.Name, StringComparison.OrdinalIgnoreCase);
                            using (ImRaii.PushId(i))
                            {
                                if (ImGui.Selectable(GoogleCloudTtsProvider.FormatVoiceDisplayLabel(voiceInfo), isSelected))
                                {
                                    cfg.VoiceName = voiceInfo.Name;
                                    changed = true;
                                    if (string.IsNullOrWhiteSpace(cfg.LanguageCode) && voiceInfo.LanguageCodes.Count > 0)
                                    {
                                        cfg.LanguageCode = voiceInfo.LanguageCodes[0];
                                    }
                                }
                            }

                            if (isSelected)
                            {
                                ImGui.SetItemDefaultFocus();
                            }
                        }
                    }
                }
            }
        }
        else
        {
            var lang = cfg.LanguageCode;
            if (ImGui.InputText("Language Code", ref lang, 32)) { cfg.LanguageCode = lang; changed = true; }
            var voice = cfg.VoiceName;
            if (ImGui.InputText("Voice Name", ref voice, 128)) { cfg.VoiceName = voice; changed = true; }
        }

        var isGeminiVoice = GoogleCloudTtsProvider.RequiresModelName(cfg.VoiceName);
        if (!string.IsNullOrWhiteSpace(cfg.VoiceName))
        {
            var pricing = GoogleCloudTtsProvider.GetPricingInfo(cfg.VoiceName, cfg.ModelName);
            var pricingColor = !pricing.HasFreeTier || pricing.Family == "Studio"
                ? new Vector4(1.0f, 0.82f, 0.40f, 1.0f)
                : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            using (ImRaii.PushColor(ImGuiCol.Text, pricingColor))
            {
                ImGui.TextWrapped($"{pricing.Summary} (Ref. pricing; Google's voice API does not return live rates - verify on cloud.google.com/text-to-speech/pricing)");
            }
        }

        if (isGeminiVoice)
        {
            var effectiveModel = string.IsNullOrWhiteSpace(cfg.ModelName)
                ? GoogleCloudTtsProvider.DefaultGeminiModelName
                : cfg.ModelName.Trim();
            using (var modelCombo = ImRaii.Combo("Gemini Model", GoogleCloudTtsProvider.FormatGeminiModelOption(effectiveModel)))
            {
                if (modelCombo.Success)
                {
                    for (var i = 0; i < GoogleCloudTtsProvider.GeminiTtsModels.Count; i++)
                    {
                        var model = GoogleCloudTtsProvider.GeminiTtsModels[i];
                        var isSelected = string.Equals(effectiveModel, model, StringComparison.OrdinalIgnoreCase);
                        using (ImRaii.PushId(i))
                        {
                            if (ImGui.Selectable(GoogleCloudTtsProvider.FormatGeminiModelOption(model), isSelected))
                            {
                                cfg.ModelName = model;
                                changed = true;
                            }
                        }

                        if (isSelected)
                        {
                            ImGui.SetItemDefaultFocus();
                        }
                    }
                }
            }

            var prompt = cfg.StylePrompt;
            if (ImGui.InputText("Style Prompt (optional)##GooglePrompt", ref prompt, 256))
            {
                cfg.StylePrompt = prompt;
                changed = true;
            }

            ImGui.TextDisabled("Tone presets:");
            for (var p = 0; p < GoogleCloudTtsProvider.TonePresets.Count; p++)
            {
                var (label, presetPrompt) = GoogleCloudTtsProvider.TonePresets[p];
                ImGui.SameLine();
                if (ImGui.SmallButton($"{label}##GoogleTone{p}"))
                {
                    cfg.StylePrompt = presetPrompt;
                    changed = true;
                }
            }

            using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
            {
                ImGui.TextWrapped("Gemini-TTS uses token billing (no free tier) and may require OAuth + roles/aiplatform.user if an API key is rejected.");
            }

            if (voicesSnapshot.Count > 0)
            {
                var freeEquiv = GoogleCloudTtsProvider.FindFreeTierEquivalentVoice(voicesSnapshot, cfg.LanguageCode, cfg.VoiceName);
                if (freeEquiv is not null && ImGui.SmallButton($"Use {freeEquiv} instead (1M free/mo)"))
                {
                    cfg.VoiceName = freeEquiv;
                    changed = true;
                }
            }
        }

        var encIdx = string.Equals(cfg.AudioEncoding, "MP3", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (ImGui.Combo("Audio Encoding", ref encIdx, GoogleEncodings, GoogleEncodings.Length)) { cfg.AudioEncoding = GoogleEncodings[encIdx]; changed = true; }
        var rate = cfg.SpeakingRate;
        if (ImGui.SliderFloat("Speaking Rate", ref rate, 0.25f, 4.0f, "%.2f")) { cfg.SpeakingRate = rate; changed = true; }
        var pitch = cfg.Pitch;
        if (ImGui.SliderFloat("Pitch (semitones)", ref pitch, -20.0f, 20.0f, "%.1f")) { cfg.Pitch = pitch; changed = true; }

        if ((isGeminiVoice
             || cfg.VoiceName.Contains("Chirp", StringComparison.OrdinalIgnoreCase)
             || cfg.VoiceName.Contains("Journey", StringComparison.OrdinalIgnoreCase)
             || cfg.VoiceName.Contains("Studio", StringComparison.OrdinalIgnoreCase))
            && MathF.Abs(cfg.Pitch) >= 0.001f)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
            {
                ImGui.TextWrapped("Note: Chirp / Journey / Studio voices do not support pitch adjustment; keep Pitch at 0.0.");
            }
        }

        var supportsSsml = GoogleCloudTtsProvider.SupportsSsml(cfg.VoiceName);
        if (supportsSsml)
        {
            var useSsml = cfg.UseSsmlForClassicVoices;
            if (ImGui.Checkbox("Wrap classic voice text in SSML (emphasis / prosody / trailing break)", ref useSsml))
            {
                cfg.UseSsmlForClassicVoices = useSsml;
                changed = true;
            }

            if (cfg.UseSsmlForClassicVoices)
            {
                var emphLevels = GoogleCloudTtsProvider.SsmlEmphasisLevels.ToArray();
                var emphIdx = Math.Max(0, Array.FindIndex(emphLevels, e => string.Equals(e, cfg.SsmlEmphasisLevel, StringComparison.OrdinalIgnoreCase)));
                if (ImGui.Combo("SSML Emphasis", ref emphIdx, emphLevels, emphLevels.Length))
                {
                    cfg.SsmlEmphasisLevel = emphLevels[emphIdx];
                    changed = true;
                }

                var breakMs = cfg.SsmlTrailingBreakMs;
                if (ImGui.SliderInt("SSML Trailing Break (ms)", ref breakMs, 0, 500))
                {
                    cfg.SsmlTrailingBreakMs = breakMs;
                    changed = true;
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(cfg.VoiceName))
        {
            ImGui.TextDisabled("SSML is skipped automatically for Gemini / Chirp / Journey / Studio voices (not supported by Google).");
        }

        var useCastProfile = cfg.UseSeparateCastBarProfile;
        if (ImGui.Checkbox("Use separate delivery profile for enemy cast-bar callouts", ref useCastProfile))
        {
            cfg.UseSeparateCastBarProfile = useCastProfile;
            changed = true;
        }

        if (cfg.UseSeparateCastBarProfile)
        {
            using var indent = ImRaii.PushIndent();
            ImGui.TextDisabled("Applies to Siren enemy cast-bar callouts; Cactbot / Test Speak / IPC use the main settings above.");

            if (isGeminiVoice)
            {
                var castPrompt = cfg.CastBarStylePrompt;
                if (ImGui.InputText("Cast-Bar Style Prompt##GoogleCastPrompt", ref castPrompt, 256))
                {
                    cfg.CastBarStylePrompt = castPrompt;
                    changed = true;
                }

                ImGui.TextDisabled("Presets:");
                for (var p = 0; p < GoogleCloudTtsProvider.TonePresets.Count; p++)
                {
                    var (label, presetPrompt) = GoogleCloudTtsProvider.TonePresets[p];
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"{label}##GoogleCastTone{p}"))
                    {
                        cfg.CastBarStylePrompt = presetPrompt;
                        changed = true;
                    }
                }
            }

            var castRate = cfg.CastBarSpeakingRate;
            if (ImGui.SliderFloat("Cast-Bar Speaking Rate", ref castRate, 0.25f, 4.0f, "%.2f"))
            {
                cfg.CastBarSpeakingRate = castRate;
                changed = true;
            }

            var castPitch = cfg.CastBarPitch;
            if (ImGui.SliderFloat("Cast-Bar Pitch (semitones)", ref castPitch, -20.0f, 20.0f, "%.1f"))
            {
                cfg.CastBarPitch = castPitch;
                changed = true;
            }
        }

        DrawGoogleCloudUsageSection(cfg);

        return changed;
    }

    private void DrawGoogleCloudUsageSection(GoogleCloudTtsConfig cfg)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var snapshot = googleUsageTracker.GetSnapshot();

        ImGui.Spacing();
        ImGui.TextUnformatted($"Monthly Usage Estimate ({snapshot.MonthKey} UTC)");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reset##GoogleUsage"))
        {
            googleUsageTracker.ResetCurrentMonth();
            snapshot = googleUsageTracker.GetSnapshot();
        }

        var activeTier = GoogleCloudUsageTracker.ClassifyTier(cfg.VoiceName, cfg.ModelName);
        var activeUsage = snapshot.GetTier(activeTier);

        if (activeUsage.HasFreeTier)
        {
            var barColor = activeUsage.FreeTierFraction switch
            {
                < 0.75f => new Vector4(0.26f, 0.68f, 0.45f, 1.0f),
                < 0.95f => new Vector4(0.95f, 0.72f, 0.22f, 1.0f),
                _ => new Vector4(0.92f, 0.30f, 0.28f, 1.0f),
            };

            var overlay = activeUsage.OverageCharacters > 0
                ? string.Create(inv, $"{activeUsage.DisplayName}: {activeUsage.Characters:N0} / {activeUsage.FreeLimitCharacters:N0} (OVER by {activeUsage.OverageCharacters:N0} - est. ${activeUsage.EstimatedCostUsd:0.00})")
                : string.Create(inv, $"{activeUsage.DisplayName}: {activeUsage.Characters:N0} / {activeUsage.FreeLimitCharacters:N0} free chars ({activeUsage.FreeTierPercent:0.##}%)");

            using (ImRaii.PushColor(ImGuiCol.PlotHistogram, barColor))
            {
                ImGui.ProgressBar(activeUsage.FreeTierFraction, new Vector2(-1, 0), overlay);
            }

            ImGui.TextWrapped(string.Create(
                inv,
                $"{activeUsage.RemainingFreeCharacters:N0} free chars left | Est. month cost: ${snapshot.TotalEstimatedCostUsd:0.00} | Cache saved: {snapshot.CacheSavedRequests:N0} calls ({snapshot.CacheSavedCharacters:N0} chars)"));
        }
        else if (activeTier is GoogleCloudBillingTier.GeminiFlash or GoogleCloudBillingTier.GeminiPro)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1.0f, 0.82f, 0.40f, 1.0f)))
            {
                ImGui.TextWrapped(string.Create(
                    inv,
                    $"{activeUsage.DisplayName}: {activeUsage.Requests:N0} reqs (~{activeUsage.EstimatedInputTokens:N0} in / ~{activeUsage.EstimatedOutputAudioTokens:N0} audio out tok) - est. ${activeUsage.EstimatedCostUsd:0.00} (no free tier)."));
            }

            ImGui.TextWrapped(string.Create(
                inv,
                $"Est. month cost: ${snapshot.TotalEstimatedCostUsd:0.00} | Cache saved: {snapshot.CacheSavedRequests:N0} calls ({snapshot.CacheSavedCharacters:N0} chars)"));
        }
        else
        {
            ImGui.TextWrapped(string.Create(
                inv,
                $"{activeUsage.DisplayName}: {activeUsage.Characters:N0} chars ({activeUsage.Requests:N0} reqs) | Est. month cost: ${snapshot.TotalEstimatedCostUsd:0.00} | Cache saved: {snapshot.CacheSavedRequests:N0} calls"));
        }

        var hasOtherTierUsage = snapshot.Tiers.Values.Any(t => t.Tier != activeTier && t.Requests > 0);
        if (hasOtherTierUsage)
        {
            using var tree = ImRaii.TreeNode("Breakdown by tier (this month)##GoogleUsageBreakdown");
            if (tree.Success)
            {
                foreach (var tierUsage in snapshot.Tiers.Values.OrderBy(t => t.Tier))
                {
                    if (tierUsage.Requests <= 0)
                    {
                        continue;
                    }

                    var line = tierUsage.HasFreeTier
                        ? string.Create(inv, $"{tierUsage.DisplayName}: {tierUsage.Characters:N0} / {tierUsage.FreeLimitCharacters:N0} chars ({tierUsage.FreeTierPercent:0.##}%, {tierUsage.Requests:N0} reqs) - est. ${tierUsage.EstimatedCostUsd:0.00}")
                        : tierUsage.Tier is GoogleCloudBillingTier.GeminiFlash or GoogleCloudBillingTier.GeminiPro
                            ? string.Create(inv, $"{tierUsage.DisplayName}: {tierUsage.Requests:N0} reqs (~{tierUsage.EstimatedInputTokens:N0} in / ~{tierUsage.EstimatedOutputAudioTokens:N0} audio out tok) - est. ${tierUsage.EstimatedCostUsd:0.00}")
                            : string.Create(inv, $"{tierUsage.DisplayName}: {tierUsage.Characters:N0} chars ({tierUsage.Requests:N0} reqs)");

                    ImGui.TextWrapped(line);
                }
            }
        }

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped("Local Siren estimate only (excludes other apps on this GCP project; resets monthly UTC).");
        }
    }

    private void CancelAndClearGoogleVoices()
    {
        CancellationTokenSource? previous;
        lock (googleFetchLock)
        {
            previous = activeGoogleFetchCts;
            activeGoogleFetchCts = null;
        }

        if (previous is not null)
        {
            previous.Cancel();
            previous.Dispose();
        }

        if (isFetchingGoogleVoices || lastGoogleFetchFingerprint is not null || googleVoices.Count > 0 || googleVoiceFetchMessage.Length > 0)
        {
            Interlocked.Increment(ref googleFetchGeneration);
            isFetchingGoogleVoices = false;
            lastGoogleFetchFingerprint = null;
            googleVoices = [];
            googleLanguages = [];
            googleVoiceFetchMessage = string.Empty;
        }
    }

    private static string ComputeGoogleAuthFingerprint(GoogleCloudTtsConfig cfg)
    {
        var input = $"{cfg.BearerToken.Trim()}\0{cfg.ApiKey.Trim()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private void FetchGoogleVoicesAsync(GoogleCloudTtsConfig cfg, string authFingerprint)
    {
        var snapshot = new GoogleCloudTtsConfig
        {
            ApiKey = cfg.ApiKey,
            BearerToken = cfg.BearerToken,
        };

        var generation = Interlocked.Increment(ref googleFetchGeneration);
        CancellationTokenSource linkedCts;
        lock (googleFetchLock)
        {
            if (disposeCts.IsCancellationRequested)
            {
                return;
            }

            activeGoogleFetchCts?.Cancel();
            activeGoogleFetchCts?.Dispose();
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(disposeCts.Token);
            linkedCts.CancelAfter(TimeSpan.FromSeconds(15));
            activeGoogleFetchCts = linkedCts;
        }

        lastGoogleFetchFingerprint = authFingerprint;
        isFetchingGoogleVoices = true;
        googleVoiceFetchMessage = "Loading Google Cloud voices...";

        var fetchToken = linkedCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var list = await googleCloudProvider.FetchVoicesAsync(snapshot, fetchToken).ConfigureAwait(false);
                var languages = GoogleCloudTtsProvider.ExtractLanguageCodes(list);
                if (Volatile.Read(ref googleFetchGeneration) == generation)
                {
                    googleVoices = list;
                    googleLanguages = languages;
                    googleVoiceFetchMessage = $"Loaded {list.Count} voices across {languages.Count} languages.";
                }
            }
            catch (OperationCanceledException)
            {
                if (!disposeCts.IsCancellationRequested && Volatile.Read(ref googleFetchGeneration) == generation)
                {
                    googleVoiceFetchMessage = "Failed: Voice list request timed out.";
                }
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref googleFetchGeneration) == generation)
                {
                    googleVoiceFetchMessage = $"Failed: {TextSanitizer.SanitizeError(ex.Message, snapshot.ApiKey, snapshot.BearerToken)}";
                }
            }
            finally
            {
                if (Volatile.Read(ref googleFetchGeneration) == generation)
                {
                    isFetchingGoogleVoices = false;
                }
            }
        });
    }

    private static bool DrawAmazonPollyConfig(AmazonPollyTtsConfig cfg)
    {
        var changed = false;
        var region = cfg.Region;
        if (ImGui.InputText("AWS Region", ref region, 64)) { cfg.Region = region; changed = true; }
        var ak = cfg.AccessKeyId;
        if (ImGui.InputText("Access Key ID", ref ak, 128, ImGuiInputTextFlags.Password)) { cfg.AccessKeyId = ak; changed = true; }
        var sk = cfg.SecretAccessKey;
        if (ImGui.InputText("Secret Access Key", ref sk, 256, ImGuiInputTextFlags.Password)) { cfg.SecretAccessKey = sk; changed = true; }
        var st = cfg.SessionToken;
        if (ImGui.InputText("Session Token (optional)", ref st, 1024, ImGuiInputTextFlags.Password)) { cfg.SessionToken = st; changed = true; }
        var voice = cfg.VoiceId;
        if (ImGui.InputText("Voice ID", ref voice, 64)) { cfg.VoiceId = voice; changed = true; }
        var engineIdx = Math.Max(0, Array.FindIndex(PollyEngines, e => string.Equals(e, cfg.Engine, StringComparison.OrdinalIgnoreCase)));
        if (ImGui.Combo("Engine", ref engineIdx, PollyEngines, PollyEngines.Length)) { cfg.Engine = PollyEngines[engineIdx]; changed = true; }
        var lang = cfg.LanguageCode;
        if (ImGui.InputText("Language Code (optional)", ref lang, 32)) { cfg.LanguageCode = lang; changed = true; }
        var fmtIdx = string.Equals(cfg.OutputFormat, "mp3", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (ImGui.Combo("Output Format", ref fmtIdx, PollyFormats, PollyFormats.Length)) { cfg.OutputFormat = PollyFormats[fmtIdx]; changed = true; }
        var sr = cfg.SampleRate;
        if (ImGui.InputInt("Sample Rate (PCM: 8000/16000)", ref sr)) { cfg.SampleRate = sr; changed = true; }
        return changed;
    }

    private static bool DrawAzureSpeechConfig(AzureSpeechTtsConfig cfg)
    {
        var changed = false;
        var region = cfg.Region;
        if (ImGui.InputText("Azure Region", ref region, 64)) { cfg.Region = region; changed = true; }
        var key = cfg.SubscriptionKey;
        if (ImGui.InputText("Subscription Key", ref key, 256, ImGuiInputTextFlags.Password)) { cfg.SubscriptionKey = key; changed = true; }
        var lang = cfg.Language;
        if (ImGui.InputText("Language", ref lang, 32)) { cfg.Language = lang; changed = true; }
        var voice = cfg.VoiceName;
        if (ImGui.InputText("Voice Name", ref voice, 128)) { cfg.VoiceName = voice; changed = true; }
        var outFmt = cfg.OutputFormat;
        if (ImGui.InputText("Output Format", ref outFmt, 64)) { cfg.OutputFormat = outFmt; changed = true; }
        var rate = cfg.ProsodyRate;
        if (ImGui.InputText("Prosody Rate (e.g. +10%)", ref rate, 32)) { cfg.ProsodyRate = rate; changed = true; }
        var pitch = cfg.ProsodyPitch;
        if (ImGui.InputText("Prosody Pitch (e.g. 0%)", ref pitch, 32)) { cfg.ProsodyPitch = pitch; changed = true; }
        return changed;
    }

    private static bool DrawElevenLabsConfig(ElevenLabsTtsConfig cfg)
    {
        var changed = false;
        var key = cfg.ApiKey;
        if (ImGui.InputText("API Key (xi-api-key)", ref key, 256, ImGuiInputTextFlags.Password)) { cfg.ApiKey = key; changed = true; }
        var voiceId = cfg.VoiceId;
        if (ImGui.InputText("Voice ID", ref voiceId, 128)) { cfg.VoiceId = voiceId; changed = true; }
        ImGui.TextDisabled("Copy a Voice ID from ElevenLabs My Voices or Voice Library (legacy Default voices expire Dec 31, 2026; Voice Library API access requires a paid plan).");
        var modelId = cfg.ModelId;
        if (ImGui.InputText("Model ID", ref modelId, 128)) { cfg.ModelId = modelId; changed = true; }
        var fmtIdx = Math.Max(0, Array.FindIndex(ElevenFormats, f => string.Equals(f, cfg.OutputFormat, StringComparison.OrdinalIgnoreCase)));
        if (ImGui.Combo("Output Format", ref fmtIdx, ElevenFormats, ElevenFormats.Length)) { cfg.OutputFormat = ElevenFormats[fmtIdx]; changed = true; }
        ImGui.TextDisabled("Format notes: mp3_44100_192 requires Creator+; pcm_* formats are auto-wrapped to WAV.");
        var stability = cfg.Stability;
        if (ImGui.SliderFloat("Stability", ref stability, 0.0f, 1.0f, "%.2f")) { cfg.Stability = stability; changed = true; }
        var sim = cfg.SimilarityBoost;
        if (ImGui.SliderFloat("Similarity Boost", ref sim, 0.0f, 1.0f, "%.2f")) { cfg.SimilarityBoost = sim; changed = true; }
        var speed = cfg.Speed;
        if (ImGui.SliderFloat("Speed", ref speed, 0.7f, 1.2f, "%.2f")) { cfg.Speed = speed; changed = true; }
        return changed;
    }

    private void DrawOverlayTab(SirenSettings s)
    {
        var changed = false;
        ImGui.TextDisabled("Optional lightweight ImGui cast bar. Off by default (e.g., if using IINACT overlays).");

        var enabled = s.OverlayEnabled;
        if (ImGui.Checkbox("Enable cast-bar overlay", ref enabled)) { s.OverlayEnabled = enabled; changed = true; }
        var locked = s.OverlayLocked;
        if (ImGui.Checkbox("Lock overlay position (click-through)", ref locked)) { s.OverlayLocked = locked; changed = true; }
        var preview = s.OverlayPreviewDummy;
        if (ImGui.Checkbox("Show preview bars", ref preview)) { s.OverlayPreviewDummy = preview; changed = true; }
        var showIcon = s.OverlayShowIcon;
        if (ImGui.Checkbox("Show action icon", ref showIcon)) { s.OverlayShowIcon = showIcon; changed = true; }
        var showType = s.OverlayShowDamageType;
        if (ImGui.Checkbox("Show damage type & interrupt tag", ref showType)) { s.OverlayShowDamageType = showType; changed = true; }
        var showRemain = s.OverlayShowRemainingTime;
        if (ImGui.Checkbox("Show remaining time", ref showRemain)) { s.OverlayShowRemainingTime = showRemain; changed = true; }
        var scale = s.OverlayScale;
        if (ImGui.SliderFloat("Scale", ref scale, 0.6f, 2.0f, "%.2fx")) { s.OverlayScale = scale; changed = true; }
        var opacity = s.OverlayOpacity;
        if (ImGui.SliderFloat("Background opacity", ref opacity, 0.1f, 1.0f, "%.2f")) { s.OverlayOpacity = opacity; changed = true; }
        var maxBars = s.OverlayMaxBars;
        if (ImGui.SliderInt("Max simultaneous bars", ref maxBars, 1, 12)) { s.OverlayMaxBars = maxBars; changed = true; }

        if (changed)
        {
            saveConfig();
        }
    }

    private void RefreshCactbotInstallStatus(CactbotBridgeConfig cfg)
    {
        cachedCactbotInstallStatus = CactbotUserScriptInstaller.InspectInstallation(
            pluginConfigDir,
            cfg.Port,
            cfg.AuthToken,
            cfg.CustomUserDirectory);
    }

    private void DrawCactbotTab(SirenSettings s)
    {
        var cfg = s.CactbotBridge;
        var changed = false;

        ImGui.TextWrapped("Routes Cactbot Raidboss TTS (via Options.TransformTts) into Siren so Cactbot shares your configured TTS voice, volume/output device, speech queue, disk cache, and monthly usage estimate.");
        ImGui.Spacing();

        var bridgeEnabled = cfg.Enabled;
        if (ImGui.Checkbox("Enable local Cactbot TTS bridge (127.0.0.1 only)", ref bridgeEnabled))
        {
            cfg.Enabled = bridgeEnabled;
            if (bridgeEnabled && string.IsNullOrWhiteSpace(cfg.AuthToken))
            {
                cfg.AuthToken = CactbotTtsBridgeServer.GenerateAuthToken();
            }

            saveConfig();
            applyCactbotBridge();
            RefreshCactbotInstallStatus(cfg);
        }

        if (cactbotBridge.IsListening)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(0.38f, 0.88f, 0.56f, 1.0f)))
            {
                ImGui.TextWrapped($"Listening on 127.0.0.1:{cactbotBridge.BoundPort} (received {cactbotBridge.ReceivedCount} callouts)");
            }

            if (cactbotBridge.RejectedCount > 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1.0f, 0.82f, 0.40f, 1.0f)))
                {
                    ImGui.TextWrapped($"Rejected {cactbotBridge.RejectedCount} request(s). Last: {cactbotBridge.LastRejectedSummary}");
                    if (!string.IsNullOrEmpty(cactbotBridge.LastRejectedOrigin))
                    {
                        ImGui.TextWrapped("Paste that origin into 'Extra allowed origin' below and click Apply / Restart.");
                    }
                }
            }
        }
        else if (!string.IsNullOrEmpty(cactbotBridge.LastError))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1.0f, 0.45f, 0.40f, 1.0f)))
            {
                ImGui.TextWrapped($"Bridge error: {TextSanitizer.SanitizeText(cactbotBridge.LastError)}");
            }
        }
        else
        {
            ImGui.TextDisabled("Bridge stopped.");
        }

        var ttsOnly = !s.AnnounceEnemyCasts;
        if (ImGui.Checkbox("TTS service only (disable enemy cast-bar callouts)", ref ttsOnly))
        {
            s.AnnounceEnemyCasts = !ttsOnly;
            if (!s.AnnounceEnemyCasts && !s.OverlayEnabled)
            {
                tracker.Reset();
            }

            saveConfig();
        }

        if (!s.AnnounceEnemyCasts)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
            {
                ImGui.TextWrapped(cfg.Enabled
                    ? "Enemy cast-bar callouts are off. Siren acts solely as your TTS engine for Cactbot (plus IPC and Test Speak)."
                    : "Enemy cast-bar callouts are off. Check 'Enable local Cactbot TTS bridge' above to route Cactbot callouts into Siren.");
            }
        }

        var port = cfg.Port;
        ImGui.SetNextItemWidth(160);
        if (ImGui.InputInt("Port (1024-65535)##CactbotPort", ref port))
        {
            cfg.Port = Math.Clamp(port, CactbotTtsBridgeServer.MinPort, CactbotTtsBridgeServer.MaxPort);
            changed = true;
            RefreshCactbotInstallStatus(cfg);
        }

        ImGui.SameLine();
        if (ImGui.Button("Apply / Restart##CactbotBridge"))
        {
            saveConfig();
            applyCactbotBridge();
            RefreshCactbotInstallStatus(cfg);
            cactbotActionIsError = false;
            cactbotCopyMessage = cfg.Enabled && cactbotBridge.IsListening
                ? $"Bridge restarted on 127.0.0.1:{cactbotBridge.BoundPort}."
                : string.Empty;
        }

        var extraOrigin = cfg.ExtraAllowedOrigin;
        if (ImGui.InputText("Extra allowed origin (optional)##CactbotOrigin", ref extraOrigin, 256))
        {
            cfg.ExtraAllowedOrigin = extraOrigin.Trim();
            changed = true;
        }

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped("Allowed by default: proxy.iinact.com, overlayplugin.github.io, quisquous.github.io (http/https), localhost / 127.0.0.1, and file:// overlays (Origin: null). Click Apply / Restart after changing port or origin.");
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Automatic Cactbot Setup (raidboss.js)");

        if (ImGui.Button("Enable Cactbot Setup (1-Click)"))
        {
            cfg.Enabled = true;
            if (string.IsNullOrWhiteSpace(cfg.AuthToken))
            {
                cfg.AuthToken = CactbotTtsBridgeServer.GenerateAuthToken();
            }

            saveConfig();
            applyCactbotBridge();

            var oneClickResult = CactbotUserScriptInstaller.InstallOrUpdate(
                pluginConfigDir,
                cfg.Port,
                cfg.AuthToken,
                cfg.CustomUserDirectory);
            cachedCactbotInstallStatus = oneClickResult.Status;
            cachedHealthReport = CactbotHealthChecker.InspectSiblingConfigs(pluginConfigDir, cfg.Port);
            cactbotActionIsError = !oneClickResult.Success || !cactbotBridge.IsListening;
            cactbotCopyMessage = oneClickResult.Success && cactbotBridge.IsListening
                ? $"1-Click setup complete: bridge listening on 127.0.0.1:{cactbotBridge.BoundPort}. {oneClickResult.Message}"
                : $"Bridge listening: {cactbotBridge.IsListening}. {oneClickResult.Message}";
        }

        ImGui.SameLine();
        ImGui.TextDisabled("(Enables bridge, generates token if missing, starts listener & installs raidboss.js)");

        if (cachedHealthReport is null)
        {
            cachedHealthReport = CactbotHealthChecker.InspectSiblingConfigs(pluginConfigDir, cfg.Port);
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Sibling Plugin Health Checks (Read-Only)");
        ImGui.SameLine();
        if (ImGui.SmallButton("Refresh Checks##CactbotHealth"))
        {
            cachedHealthReport = CactbotHealthChecker.InspectSiblingConfigs(pluginConfigDir, cfg.Port);
        }

        for (var i = 0; i < cachedHealthReport.Items.Count; i++)
        {
            var item = cachedHealthReport.Items[i];
            var healthColor = item.Severity switch
            {
                HealthCheckSeverity.Ok => new Vector4(0.38f, 0.88f, 0.56f, 1.0f),
                HealthCheckSeverity.Warning => new Vector4(0.95f, 0.78f, 0.30f, 1.0f),
                _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
            };

            using (ImRaii.PushColor(ImGuiCol.Text, healthColor))
            {
                ImGui.TextWrapped($"[{item.Component}] {item.Message}");
            }

            if (!string.IsNullOrEmpty(item.FixedUrl))
            {
                if (ImGui.SmallButton($"Copy Fixed URL##HealthFix{i}"))
                {
                    ImGui.SetClipboardText(item.FixedUrl);
                    cactbotActionIsError = false;
                    cactbotCopyMessage = $"Copied fixed URL for '{item.OverlayName ?? "Raidboss"}' to clipboard. Paste it into Browsingway and reload the overlay.";
                }
            }
        }

        ImGui.Spacing();

        if (cachedCactbotInstallStatus is null)
        {
            RefreshCactbotInstallStatus(cfg);
        }

        var installStatus = cachedCactbotInstallStatus!;
        var statusColor = installStatus.State switch
        {
            CactbotScriptInstallState.InstalledUpToDate => new Vector4(0.38f, 0.88f, 0.56f, 1.0f),
            CactbotScriptInstallState.InstalledOutOfDate or CactbotScriptInstallState.InstalledLegacyManual => new Vector4(0.95f, 0.78f, 0.30f, 1.0f),
            CactbotScriptInstallState.InvalidTarget or CactbotScriptInstallState.Error => new Vector4(1.0f, 0.45f, 0.40f, 1.0f),
            _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
        };

        using (ImRaii.PushColor(ImGuiCol.Text, statusColor))
        {
            ImGui.TextWrapped(installStatus.Message);
        }

        if (!string.IsNullOrEmpty(installStatus.Resolution.HostPathHint))
        {
            ImGui.TextWrapped($"Host path: {installStatus.Resolution.HostPathHint}");
            using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
            {
                ImGui.TextWrapped($"Wine path: {installStatus.Resolution.TargetFilePath}");
            }
        }
        else if (!string.IsNullOrEmpty(installStatus.Resolution.TargetFilePath))
        {
            ImGui.TextWrapped($"Target file: {installStatus.Resolution.TargetFilePath}");
        }

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped(installStatus.Resolution.SourceDescription);
        }

        var hasToken = !string.IsNullOrWhiteSpace(cfg.AuthToken);
        var canInstall = hasToken && installStatus.State != CactbotScriptInstallState.InvalidTarget;
        using (ImRaii.Disabled(!canInstall))
        {
            if (ImGui.Button("Install / Update raidboss.js"))
            {
                var result = CactbotUserScriptInstaller.InstallOrUpdate(
                    pluginConfigDir,
                    cfg.Port,
                    cfg.AuthToken,
                    cfg.CustomUserDirectory);
                cachedCactbotInstallStatus = result.Status;
                cactbotCopyMessage = result.Message;
                cactbotActionIsError = !result.Success;
                installStatus = result.Status;
            }
        }

        var canRemove = installStatus.State is CactbotScriptInstallState.InstalledUpToDate or CactbotScriptInstallState.InstalledOutOfDate;
        ImGui.SameLine();
        using (ImRaii.Disabled(!canRemove))
        {
            if (ImGui.Button("Remove from raidboss.js"))
            {
                var result = CactbotUserScriptInstaller.Uninstall(
                    pluginConfigDir,
                    cfg.Port,
                    cfg.AuthToken,
                    cfg.CustomUserDirectory);
                cachedCactbotInstallStatus = result.Status;
                cactbotCopyMessage = result.Message;
                cactbotActionIsError = !result.Success;
                installStatus = result.Status;
            }
        }

        var pathToCopy = installStatus.Resolution.HostPathHint ?? installStatus.Resolution.TargetFilePath;
        ImGui.SameLine();
        using (ImRaii.Disabled(string.IsNullOrEmpty(pathToCopy)))
        {
            if (ImGui.Button("Copy Path##CactbotPath"))
            {
                ImGui.SetClipboardText(pathToCopy!);
                cactbotActionIsError = false;
                cactbotCopyMessage = "Copied raidboss.js path to clipboard.";
            }
        }

        if (ImGui.Button("Regenerate Token"))
        {
            cfg.AuthToken = CactbotTtsBridgeServer.GenerateAuthToken();
            saveConfig();
            applyCactbotBridge();
            RefreshCactbotInstallStatus(cfg);
            cactbotActionIsError = false;
            cactbotCopyMessage = cachedCactbotInstallStatus?.State == CactbotScriptInstallState.InstalledOutOfDate
                ? "Generated a new bridge token. Click 'Install / Update raidboss.js' to update it."
                : "Generated a new bridge token.";
        }

        ImGui.SameLine();
        if (ImGui.Button("Refresh##CactbotInstall"))
        {
            RefreshCactbotInstallStatus(cfg);
        }

        if (!string.IsNullOrEmpty(cactbotCopyMessage))
        {
            var msgColor = cactbotActionIsError
                ? new Vector4(1.0f, 0.45f, 0.40f, 1.0f)
                : new Vector4(0.38f, 0.88f, 0.56f, 1.0f);
            using (ImRaii.PushColor(ImGuiCol.Text, msgColor))
            {
                ImGui.TextWrapped(cactbotCopyMessage);
            }
        }

        var customDir = cfg.CustomUserDirectory;
        if (ImGui.InputText("Custom cactbot_user folder (optional)##CactbotCustomDir", ref customDir, 512))
        {
            cfg.CustomUserDirectory = customDir.Trim();
            changed = true;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            RefreshCactbotInstallStatus(cfg);
        }

        if (!string.IsNullOrEmpty(cfg.CustomUserDirectory))
        {
            ImGui.SameLine();
            if (ImGui.Button("Reset##CactbotCustomDir"))
            {
                cfg.CustomUserDirectory = string.Empty;
                changed = true;
                RefreshCactbotInstallStatus(cfg);
            }
        }

        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped("Leave blank to auto-detect IINACT's cactbot_user folder (accepts Windows, Wine, or Unix /... paths).");
        }

        if (ImGui.CollapsingHeader("Manual Copy & Script Preview"))
        {
            using (ImRaii.Disabled(!hasToken))
            {
                if (ImGui.Button("Copy raidboss.js Snippet"))
                {
                    var snippet = CactbotTtsBridgeServer.BuildRaidbossUserScript(cfg.Port, cfg.AuthToken);
                    ImGui.SetClipboardText(snippet);
                    cactbotActionIsError = false;
                    cactbotCopyMessage = "Copied raidboss.js snippet to clipboard (includes your private local token).";
                }
            }

            var preview = CactbotTtsBridgeServer.BuildRedactedScriptPreview(cfg.Port);
            var previewBytes = Encoding.UTF8.GetBytes(preview + "\0");
            ImGui.TextDisabled("Preview (token hidden; stored encrypted in siren.secrets.json):");
            ImGui.InputTextMultiline("##CactbotSnippetPreview", previewBytes, new Vector2(-1, 155), ImGuiInputTextFlags.ReadOnly);
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Setup Checklist");
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
        {
            ImGui.TextWrapped("1. Click 'Install / Update raidboss.js' above (auto-detects IINACT's cactbot_user folder on Windows, Linux, and macOS).");
            ImGui.TextWrapped("2. Keep 'Force Google TTS' UNCHECKED in IINACT's Text to Speech tab so returning '' silences IINACT's built-in TTS.");
            ImGui.TextWrapped("3. Set Cactbot Raidboss 'Default alert output' to 'Text and TTS' or 'TTS Only', then reload your Cactbot overlay.");
            ImGui.TextWrapped("4. When this bridge is enabled, Siren automatically serializes speech and prioritizes Cactbot callouts over enemy cast-bar callouts.");
            ImGui.TextWrapped($"5. Browsingway users: use Browsingway 2.x (1.7.2 blocks loopback requests in Chromium) and append &SIREN_URL=http://127.0.0.1:{cfg.Port} to your Raidboss Alerts overlay URL.");
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Priority, Separation & Timing");
        ImGui.TextDisabled(s.AnnounceEnemyCasts
            ? "Cactbot callouts always take priority over Siren cast-bar callouts."
            : "Enemy cast-bar callouts are disabled; Callout separation gap still spaces back-to-back Cactbot callouts.");

        var sepMs = s.CalloutSeparationMilliseconds;
        if (ImGui.SliderInt("Callout separation gap (ms)##CactbotSeparation", ref sepMs, 0, 1500))
        {
            s.CalloutSeparationMilliseconds = sepMs;
            changed = true;
        }

        using (ImRaii.Disabled(!s.AnnounceEnemyCasts))
        {
            var preempt = cfg.PreemptCastCallouts;
            if (ImGui.Checkbox("Preempt playing cast-bar callouts when Cactbot speaks", ref preempt))
            {
                cfg.PreemptCastCallouts = preempt;
                changed = true;
            }

            var leadDelayMs = cfg.CastLeadDelayMilliseconds;
            if (ImGui.SliderInt("Cast-bar yield delay when bridge is active (ms)##CactbotLeadDelay", ref leadDelayMs, 0, 1000))
            {
                cfg.CastLeadDelayMilliseconds = leadDelayMs;
                changed = true;
            }

            var minRemainSec = s.MinRemainingCastSecondsToSpeak;
            if (ImGui.SliderFloat("Min remaining cast time to speak (s)##CactbotMinRemain", ref minRemainSec, 0.0f, 5.0f, "%.2fs"))
            {
                s.MinRemainingCastSecondsToSpeak = minRemainSec;
                changed = true;
            }

            var suppress = cfg.SuppressCastCalloutsWhileCactbotActive;
            if (ImGui.Checkbox("Hard-suppress Siren cast callouts right after Cactbot speaks (skip instead of queuing)", ref suppress))
            {
                cfg.SuppressCastCalloutsWhileCactbotActive = suppress;
                changed = true;
            }

            if (cfg.SuppressCastCalloutsWhileCactbotActive)
            {
                var windowMs = cfg.CactbotSuppressWindowMilliseconds;
                if (ImGui.SliderInt("Suppression window (ms)##CactbotSuppress", ref windowMs, 0, 15000))
                {
                    cfg.CactbotSuppressWindowMilliseconds = windowMs;
                    changed = true;
                }
            }

            if (ImGui.Button("Apply Cactbot Duty Preset (Mute Trials / Raids / Ultimates)"))
            {
                ZoneFilterEvaluator.ApplyCactbotDutyPreset(s);
                changed = true;
                cactbotActionIsError = false;
                cactbotCopyMessage = "Muted Siren enemy-cast callouts in Trials, Raids, and Ultimates (Open World & Dungeons stay active).";
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Sets MuteInTrials, MuteInRaids, and MuteInUltimates on Siren's enemy cast-bar callouts only.\nLeaves Open World, Dungeons, and Cactbot's own callouts untouched.\nRedundant when 'TTS service only' is already enabled.");
            }

            ImGui.TextDisabled("Mutes only Siren's enemy cast-bar callouts in Trials, Raids, and Ultimates (keeps Open World, Dungeons, and Cactbot active).");
        }

        if (changed)
        {
            saveConfig();
        }
    }

    private void DrawPronunciationTab(SirenSettings s)
    {
        var norm = s.Normalization;
        var changed = false;

        var enabled = norm.Enabled;
        if (ImGui.Checkbox("Enable TTS pronunciation & abbreviation normalization", ref enabled))
        {
            norm.Enabled = enabled;
            changed = true;
        }

        ImGui.TextDisabled("Applies to BOTH Cactbot callouts and Siren enemy cast-bar callouts before caching, so AOE/AoE/aoe share one cache entry.");

        using (ImRaii.Disabled(!norm.Enabled))
        {
            var acronyms = norm.EnableAcronymPreset;
            if (ImGui.Checkbox("Acronyms preset (AoE -> AOE, KB -> knockback, CW/CCW, TB, LB, HP, DPS, etc.)", ref acronyms))
            {
                norm.EnableAcronymPreset = acronyms;
                changed = true;
            }

            var directions = norm.EnableDirectionPreset;
            if (ImGui.Checkbox("16-point compass directions preset (NE -> northeast, N -> north, NNE, N/S, etc.)", ref directions))
            {
                norm.EnableDirectionPreset = directions;
                changed = true;
            }

            var symbols = norm.EnableSymbolPreset;
            if (ImGui.Checkbox("Arrows & symbols preset (=> -> ', then', strip edge <= / =>, + -> and, /)", ref symbols))
            {
                norm.EnableSymbolPreset = symbols;
                changed = true;
            }

            var conjunctions = norm.UseConjunctions;
            if (ImGui.Checkbox("Use conjunctions for slashed pairs (N/S -> 'north or south' instead of 'north south')", ref conjunctions))
            {
                norm.UseConjunctions = conjunctions;
                changed = true;
            }

            var observe = norm.TrackUnhandledCactbotTerms;
            if (ImGui.Checkbox("Observe unhandled Cactbot abbreviations locally (in-memory only, never uploaded)", ref observe))
            {
                norm.TrackUnhandledCactbotTerms = observe;
                changed = true;
            }

            ImGui.Separator();
            ImGui.TextUnformatted("Live Preview");
            ImGui.InputText("Sample input##NormPreview", ref pronunciationPreviewInput, 256);
            var previewResult = orchestrator.Normalizer.NormalizeWithTrace(pronunciationPreviewInput, norm);
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(0.38f, 0.88f, 0.56f, 1.0f)))
            {
                ImGui.TextWrapped($"Spoken output: {previewResult.Output}");
            }

            if (previewResult.AppliedRules.Count > 0)
            {
                ImGui.TextDisabled($"Rules matched: {string.Join(" | ", previewResult.AppliedRules)}");
            }

            if (ImGui.Button("Test Speak Preview##NormPreview"))
            {
                if (!string.IsNullOrWhiteSpace(pronunciationPreviewInput))
                {
                    speakCallback(pronunciationPreviewInput);
                }
            }

            if (s.UsePunctuationInflectionVariants && s.CacheVariantsPerPhrase > 1)
            {
                ImGui.Spacing();
                ImGui.TextDisabled("Trailing punctuation variant previews:");
                var count = Math.Clamp(s.CacheVariantsPerPhrase, 1, AudioDiskCache.MaxVariants);
                for (var i = 0; i < count; i++)
                {
                    var rendered = TtsOrchestrator.RenderTextForVariant(previewResult.Output, i, s);
                    ImGui.TextDisabled($"  Take {i + 1}: {rendered}");
                }
            }

            ImGui.Separator();
            ImGui.TextUnformatted("Custom Rules (override built-in presets)");
            ImGui.InputText("Match pattern##NewNormPat", ref newNormPattern, TextNormalizer.MaxRuleFieldLength);
            ImGui.InputText("Spoken replacement##NewNormRep", ref newNormReplacement, TextNormalizer.MaxRuleFieldLength);
            ImGui.Checkbox("Regex##NewNormRegex", ref newNormIsRegex);
            ImGui.SameLine();
            ImGui.Checkbox("Case sensitive##NewNormCase", ref newNormCaseSensitive);
            ImGui.SameLine();
            using (ImRaii.Disabled(newNormIsRegex))
            {
                ImGui.Checkbox("Whole word##NewNormWord", ref newNormWholeWord);
            }

            ImGui.SameLine();
            if (ImGui.Button("Add Rule##NewNormAdd"))
            {
                var trimmed = newNormPattern.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    newNormError = "Pattern cannot be empty.";
                }
                else if (norm.CustomRules.Count >= TextNormalizer.MaxCustomRules)
                {
                    newNormError = $"Maximum of {TextNormalizer.MaxCustomRules} custom rules reached.";
                }
                else
                {
                    var candidate = new TtsNormalizationRule
                    {
                        Enabled = true,
                        Pattern = trimmed,
                        Replacement = newNormReplacement,
                        IsRegex = newNormIsRegex,
                        CaseSensitive = newNormCaseSensitive,
                        WholeWord = !newNormIsRegex && newNormWholeWord,
                    };

                    if (candidate.IsRegex && TextNormalizer.TryCompileCustomRule(candidate) is null)
                    {
                        newNormError = "Invalid regular expression.";
                    }
                    else
                    {
                        norm.CustomRules.Add(candidate);
                        newNormPattern = string.Empty;
                        newNormReplacement = string.Empty;
                        newNormError = string.Empty;
                        changed = true;
                    }
                }
            }

            if (!string.IsNullOrEmpty(newNormError))
            {
                using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1.0f, 0.45f, 0.40f, 1.0f)))
                {
                    ImGui.TextWrapped(newNormError);
                }
            }

            for (var i = 0; i < norm.CustomRules.Count; i++)
            {
                using var id = ImRaii.PushId($"normrule_{i}");
                var rule = norm.CustomRules[i];

                var rEnabled = rule.Enabled;
                if (ImGui.Checkbox("##en", ref rEnabled))
                {
                    rule.Enabled = rEnabled;
                    changed = true;
                }

                ImGui.SameLine();
                ImGui.SetNextItemWidth(160);
                var rPat = rule.Pattern;
                if (ImGui.InputText("##pat", ref rPat, TextNormalizer.MaxRuleFieldLength))
                {
                    rule.Pattern = rPat;
                    changed = true;
                }

                ImGui.SameLine();
                ImGui.TextUnformatted("->");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(180);
                var rRep = rule.Replacement;
                if (ImGui.InputText("##rep", ref rRep, TextNormalizer.MaxRuleFieldLength))
                {
                    rule.Replacement = rRep;
                    changed = true;
                }

                ImGui.SameLine();
                ImGui.TextDisabled(rule.IsRegex ? "[rx]" : rule.CaseSensitive ? "[Cs]" : "[ci]");
                ImGui.SameLine();
                using (ImRaii.Disabled(i == 0))
                {
                    if (ImGui.SmallButton("^"))
                    {
                        (norm.CustomRules[i - 1], norm.CustomRules[i]) = (norm.CustomRules[i], norm.CustomRules[i - 1]);
                        changed = true;
                        break;
                    }
                }

                ImGui.SameLine();
                using (ImRaii.Disabled(i == norm.CustomRules.Count - 1))
                {
                    if (ImGui.SmallButton("v"))
                    {
                        (norm.CustomRules[i + 1], norm.CustomRules[i]) = (norm.CustomRules[i], norm.CustomRules[i + 1]);
                        changed = true;
                        break;
                    }
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                {
                    norm.CustomRules.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }

        ImGui.Separator();
        var activePack = orchestrator.Normalizer.ActivePack;
        ImGui.TextUnformatted($"Cactbot Normalization Pack: v{activePack.PackVersion} (Cactbot {activePack.CactbotTag})");
        ImGui.SameLine();
        using (ImRaii.Disabled(isCheckingPackUpdate))
        {
            if (ImGui.Button(isCheckingPackUpdate ? "Checking..." : "Check for Pack Updates"))
            {
                StartPackUpdateCheck();
            }
        }

        if (!string.IsNullOrEmpty(packUpdateMessage))
        {
            var col = packUpdateIsError
                ? new Vector4(1.0f, 0.45f, 0.40f, 1.0f)
                : new Vector4(0.38f, 0.88f, 0.56f, 1.0f);
            using (ImRaii.PushColor(ImGuiCol.Text, col))
            {
                ImGui.TextWrapped(packUpdateMessage);
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Recently Seen Unhandled Terms (Cactbot)");
        var observed = termObserver.GetSnapshot();
        if (observed.Count == 0)
        {
            ImGui.TextDisabled("No unhandled abbreviations observed yet this session.");
        }
        else
        {
            if (ImGui.SmallButton("Clear Observed"))
            {
                termObserver.Clear();
            }

            foreach (var item in observed.Take(30))
            {
                using var id = ImRaii.PushId($"obs_{item.Term}");
                ImGui.TextUnformatted($"{item.Term} ({item.Count}x)");
                ImGui.SameLine();
                if (ImGui.SmallButton("+ Add Rule"))
                {
                    newNormPattern = item.Term;
                    newNormReplacement = string.Empty;
                    newNormIsRegex = false;
                    newNormCaseSensitive = true;
                    newNormWholeWord = true;
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Ignore"))
                {
                    if (!norm.IgnoredTerms.Contains(item.Term, StringComparer.OrdinalIgnoreCase))
                    {
                        norm.IgnoredTerms.Add(item.Term);
                        changed = true;
                    }

                    termObserver.Remove(item.Term);
                }
            }
        }

        if (changed)
        {
            saveConfig();
        }
    }

    private void StartPackUpdateCheck()
    {
        if (isCheckingPackUpdate)
        {
            return;
        }

        isCheckingPackUpdate = true;
        packUpdateIsError = false;
        packUpdateMessage = "Checking GitHub for updated Cactbot normalization pack...";
        var current = orchestrator.Normalizer.ActivePack;

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await packUpdater.CheckAndUpdateAsync(current, disposeCts.Token).ConfigureAwait(false);
                if (result.Updated)
                {
                    orchestrator.Normalizer.UpdatePack(result.ActivePack);
                    termObserver.UpdatePack(result.ActivePack);
                }

                packUpdateIsError = !result.Success;
                packUpdateMessage = result.Message;
            }
            catch (OperationCanceledException)
            {
                packUpdateMessage = string.Empty;
            }
            catch (Exception ex)
            {
                packUpdateIsError = true;
                packUpdateMessage = $"Pack check error: {TextSanitizer.SanitizeText(ex.Message)}";
            }
            finally
            {
                isCheckingPackUpdate = false;
            }
        });
    }

    private void StartPlaySpecificVariant(string text, int variantIndex, SirenSettings settingsSnapshot)
    {
        variantActionIsError = false;
        variantActionMessage = $"Playing take {variantIndex + 1}...";
        _ = Task.Run(async () =>
        {
            try
            {
                var payload = await orchestrator.SynthesizeSpecificVariantAsync(text, settingsSnapshot, variantIndex, disposeCts.Token).ConfigureAwait(false);
                var opts = new AudioPlaybackOptions(
                    settingsSnapshot.OutputDeviceNumber,
                    Math.Clamp(settingsSnapshot.Volume, 0.0f, 1.5f),
                    QueueSpeech: false);
                await audioPlayer.PlayAsync(payload, opts, disposeCts.Token).ConfigureAwait(false);
                variantActionIsError = false;
                variantActionMessage = $"Played take {variantIndex + 1}.";
            }
            catch (OperationCanceledException)
            {
                variantActionMessage = string.Empty;
            }
            catch (Exception ex)
            {
                variantActionIsError = true;
                variantActionMessage = $"Variant playback error: {TextSanitizer.SanitizeText(ex.Message)}";
            }
        });
    }

    private void StartRerollLastTake(SirenSettings settingsSnapshot)
    {
        variantActionIsError = false;
        variantActionMessage = "Re-rolling last take...";
        _ = Task.Run(async () =>
        {
            try
            {
                var payload = await orchestrator.RerollLastTakeAsync(settingsSnapshot, disposeCts.Token).ConfigureAwait(false);
                if (payload is null)
                {
                    variantActionMessage = "No recent take to re-roll.";
                    return;
                }

                var opts = new AudioPlaybackOptions(
                    settingsSnapshot.OutputDeviceNumber,
                    Math.Clamp(settingsSnapshot.Volume, 0.0f, 1.5f),
                    QueueSpeech: false);
                await audioPlayer.PlayAsync(payload, opts, disposeCts.Token).ConfigureAwait(false);
                Interlocked.Exchange(ref cachedDiskSizeBytes, orchestrator.GetCacheSizeBytes());
                variantActionIsError = false;
                variantActionMessage = "Re-rolled and cached a fresh take.";
            }
            catch (OperationCanceledException)
            {
                variantActionMessage = string.Empty;
            }
            catch (Exception ex)
            {
                variantActionIsError = true;
                variantActionMessage = $"Re-roll error: {TextSanitizer.SanitizeText(ex.Message)}";
            }
        });
    }

    private void AddOrUpdateActionIdMute(SirenSettings s, uint actionId)
    {
        var pattern = actionId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var existing = s.DictionaryRules.FirstOrDefault(r =>
            r.MatchKind == DictionaryMatchKind.ActionId && string.Equals(r.Pattern.Trim(), pattern, StringComparison.Ordinal));

        if (existing is not null)
        {
            existing.Enabled = true;
            existing.Mute = true;
            existing.Replacement = string.Empty;
        }
        else
        {
            s.DictionaryRules.Add(new DictionaryRule
            {
                Enabled = true,
                MatchKind = DictionaryMatchKind.ActionId,
                Pattern = pattern,
                Replacement = string.Empty,
                Mute = true,
            });
        }

        saveConfig();
        setStatus($"Muted Action #{actionId}.");
    }
}
