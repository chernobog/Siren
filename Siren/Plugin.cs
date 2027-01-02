using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Siren.Audio;
using Siren.Core.Audio;
using Siren.Core.Config;
using Siren.Core.Ipc;
using Siren.Core.Security;
using Siren.Core.Tracking;
using Siren.Core.Tts;
using Siren.Game;
using Siren.Ipc;
using Siren.Security;
using Siren.Windows;

namespace Siren;

public sealed class Plugin : IDalamudPlugin
{
    private const string PrimaryCommand = "/siren";
    private const string AliasCommand = "/sirentts";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly SecretStore secretStore;
    private readonly Configuration configuration;
    private readonly CastTracker tracker;
    private readonly DalamudCastSource castSource;
    private readonly HttpClient httpClient;
    private readonly WaveOutAudioPlayer audioPlayer;
    private readonly GoogleCloudUsageTracker usageTracker;
    private readonly TtsOrchestrator orchestrator;
    private readonly CactbotTtsBridgeServer cactbotBridge;
    private readonly SirenIpc ipc;
    private readonly CancellationTokenSource shutdownCts = new();
    private readonly WindowSystem windowSystem = new("Siren");
    private readonly ConfigWindow configWindow;
    private readonly CastOverlayWindow overlayWindow;

    private volatile string? lastStatus;

    public Plugin()
    {
        var configDir = PluginInterface.GetPluginConfigDirectory();
        secretStore = new SecretStore(configDir, new DpapiSecretProtector());
        configuration = Configuration.Load(PluginInterface, secretStore, Log);
        tracker = new CastTracker();
        castSource = new DalamudCastSource(ClientState, Condition, TargetManager, ObjectTable, DataManager);

        httpClient = SafeHttpClientFactory.Create("Siren/0.1");

        var voicevoxProvider = new VoicevoxTtsProvider(httpClient);
        var googleCloudProvider = new GoogleCloudTtsProvider(httpClient);
        ITtsProvider[] providers =
        [
            new OpenAiCompatibleTtsProvider(httpClient),
            voicevoxProvider,
            googleCloudProvider,
            new AmazonPollyTtsProvider(httpClient),
            new AzureSpeechTtsProvider(httpClient),
            new ElevenLabsTtsProvider(httpClient),
        ];

        var cacheDir = Path.Combine(configDir, "tts-cache");
        var diskCache = new AudioDiskCache(cacheDir);
        audioPlayer = new WaveOutAudioPlayer();

        try
        {
            usageTracker = new GoogleCloudUsageTracker(configDir);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Warning("Refusing to load/persist siren.usage.json (using in-memory tracker): {Message}", TextSanitizer.SanitizeText(ex.Message));
            usageTracker = new GoogleCloudUsageTracker();
        }

        var effectivePack = CactbotNormalizationPack.LoadEffective(configDir);
        var textNormalizer = new TextNormalizer(effectivePack);
        var termObserver = new CactbotTermObserver(effectivePack);
        var packUpdater = new CactbotNormalizationPackUpdater(httpClient, configDir);

        orchestrator = new TtsOrchestrator(
            providers,
            diskCache,
            audioPlayer,
            usageTracker,
            textNormalizer: textNormalizer,
            termObserver: termObserver);

        cactbotBridge = new CactbotTtsBridgeServer(text =>
        {
            if (!configuration.Settings.Enabled)
            {
                return;
            }

            QueueSpeak(new SpeakRequest(text, SpeechPriority.High, FromCactbot: true), "Cactbot");
        });
        ApplyCactbotBridgeConfig();

        ipc = new SirenIpc(
            PluginInterface,
            () => configuration.Settings.Enabled && configuration.Settings.EnableIpc,
            new TokenBucketRateLimiter(capacity: 10, refillPerSecond: 5.0),
            text => QueueSpeak(new SpeakRequest(text, SpeechPriority.High)));

        configWindow = new ConfigWindow(
            configuration,
            configDir,
            SaveConfiguration,
            tracker,
            orchestrator,
            audioPlayer,
            voicevoxProvider,
            googleCloudProvider,
            usageTracker,
            cactbotBridge,
            packUpdater,
            termObserver,
            castSource.GetCurrentZoneContext,
            ApplyCactbotBridgeConfig,
            text => QueueSpeak(new SpeakRequest(text, SpeechPriority.High)),
            () => lastStatus,
            msg => lastStatus = msg);

        overlayWindow = new CastOverlayWindow(configuration.Settings, tracker, TextureProvider);

        windowSystem.AddWindow(configWindow);
        windowSystem.AddWindow(overlayWindow);

        var commandInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Siren settings. Subcommands: toggle, casts, stop, speak <text>",
        };
        CommandManager.AddHandler(PrimaryCommand, commandInfo);
        CommandManager.AddHandler(AliasCommand, commandInfo);

        Framework.Update += OnFrameworkUpdate;
        ClientState.TerritoryChanged += OnTerritoryChanged;
        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleConfigUi;

        Log.Information("Siren initialized.");
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleConfigUi;
        Framework.Update -= OnFrameworkUpdate;
        ClientState.TerritoryChanged -= OnTerritoryChanged;

        CommandManager.RemoveHandler(PrimaryCommand);
        CommandManager.RemoveHandler(AliasCommand);

        ipc.Dispose();

        shutdownCts.Cancel();
        windowSystem.RemoveAllWindows();
        configWindow.Dispose();
        overlayWindow.Dispose();
        cactbotBridge.Dispose();
        orchestrator.Dispose();
        usageTracker.Dispose();
        audioPlayer.Dispose();
        httpClient.Dispose();
        shutdownCts.Dispose();
    }

    private void SaveConfiguration() => configuration.Save(secretStore, Log);

    private void ApplyCactbotBridgeConfig()
    {
        var cfg = configuration.Settings.CactbotBridge;
        if (!cfg.Enabled)
        {
            cactbotBridge.Stop();
            return;
        }

        if (string.IsNullOrWhiteSpace(cfg.AuthToken))
        {
            cfg.AuthToken = CactbotTtsBridgeServer.GenerateAuthToken();
            SaveConfiguration();
        }

        if (!cactbotBridge.Start(cfg.Port, cfg.AuthToken, cfg.ExtraAllowedOrigin))
        {
            Log.Warning("Cactbot TTS bridge failed to start: {Message}", TextSanitizer.SanitizeText(cactbotBridge.LastError));
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        var settings = configuration.Settings;
        var announceCasts = settings.Enabled && settings.AnnounceEnemyCasts;
        if (!announceCasts && !settings.OverlayEnabled)
        {
            return;
        }

        var zone = castSource.GetCurrentZoneContext();
        var zoneMuted = !announceCasts || ZoneFilterEvaluator.IsCastTrackingMuted(zone, settings, out _);
        if (zoneMuted && !settings.OverlayEnabled)
        {
            return;
        }

        var snapshots = castSource.CollectSnapshots(settings);
        var events = tracker.Update(snapshots, settings, DateTimeOffset.UtcNow, cactbotBridge.LastMessageUtc);

        if (zoneMuted)
        {
            return;
        }

        foreach (var ev in events)
        {
            if (ev.WasMuted || string.IsNullOrWhiteSpace(ev.FormattedText))
            {
                continue;
            }

            var minRemain = Math.Clamp(settings.MinRemainingCastSecondsToSpeak, 0f, 5.0f);
            var remainingSec = Math.Max(0f, ev.Snapshot.TotalCastTime - ev.Snapshot.CurrentCastTime);
            if (remainingSec < minRemain)
            {
                continue;
            }

            var expiresAt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(remainingSec - minRemain);
            var leadDelay = cactbotBridge.IsListening && settings.CactbotBridge.CastLeadDelayMilliseconds > 0
                ? TimeSpan.FromMilliseconds(Math.Clamp(settings.CactbotBridge.CastLeadDelayMilliseconds, 0, 1000))
                : TimeSpan.Zero;
            var entityId = ev.Snapshot.EntityId;
            var actionId = ev.Snapshot.ActionId;

            QueueSpeak(new SpeakRequest(
                ev.FormattedText,
                SpeechPriority.Normal,
                leadDelay,
                expiresAt,
                () => tracker.IsCastStillActive(entityId, actionId, minRemain)));
        }
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        tracker.Reset();
    }

    private void QueueSpeak(SpeakRequest request, string? sourceLabel = null)
    {
        var bounded = TextSanitizer.TruncateTtsText(request.Text);
        if (string.IsNullOrEmpty(bounded))
        {
            return;
        }

        // Snapshot settings on caller thread so background synthesis never sees torn UI mutations.
        var settingsSnapshot = configuration.Settings.Clone();
        var token = shutdownCts.Token;
        var boundedRequest = request with { Text = bounded };

        _ = Task.Run(async () =>
        {
            try
            {
                var outcome = await orchestrator.SpeakAsync(boundedRequest, settingsSnapshot, token).ConfigureAwait(false);
                if (outcome == SpeakOutcome.Played)
                {
                    if (settingsSnapshot.ActiveProvider == TtsProviderType.GoogleCloud)
                    {
                        configWindow.NotifyGoogleCloudAuthenticated();
                    }

                    lastStatus = sourceLabel is null ? $"Spoke: {bounded}" : $"{sourceLabel}: {bounded}";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Normal shutdown cancellation.
            }
            catch (Exception ex)
            {
                var safeMessage = TextSanitizer.SanitizeError(
                    ex.Message,
                    settingsSnapshot.OpenAi.ApiKey,
                    settingsSnapshot.GoogleCloud.ApiKey,
                    settingsSnapshot.GoogleCloud.BearerToken,
                    settingsSnapshot.AmazonPolly.AccessKeyId,
                    settingsSnapshot.AmazonPolly.SecretAccessKey,
                    settingsSnapshot.AmazonPolly.SessionToken,
                    settingsSnapshot.AzureSpeech.SubscriptionKey,
                    settingsSnapshot.ElevenLabs.ApiKey,
                    settingsSnapshot.CactbotBridge.AuthToken);

                lastStatus = $"TTS error: {safeMessage}";
                Log.Warning("TTS playback failed: {Message}", safeMessage);
            }
        }, token);
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            ToggleConfigUi();
            return;
        }

        if (trimmed.Equals("toggle", StringComparison.OrdinalIgnoreCase))
        {
            configuration.Settings.Enabled = !configuration.Settings.Enabled;
            SaveConfiguration();
            lastStatus = configuration.Settings.Enabled
                ? (configuration.Settings.AnnounceEnemyCasts ? "Enabled" : "Enabled (TTS service only)")
                : "Paused";
            return;
        }

        if (trimmed.Equals("casts", StringComparison.OrdinalIgnoreCase))
        {
            configuration.Settings.AnnounceEnemyCasts = !configuration.Settings.AnnounceEnemyCasts;
            if (!configuration.Settings.AnnounceEnemyCasts && !configuration.Settings.OverlayEnabled)
            {
                tracker.Reset();
            }

            SaveConfiguration();
            lastStatus = configuration.Settings.AnnounceEnemyCasts
                ? "Enemy cast-bar callouts enabled"
                : "Enemy cast-bar callouts disabled (TTS service only)";
            return;
        }

        if (trimmed.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            orchestrator.StopAll();
            lastStatus = "Stopped active audio";
            return;
        }

        if (trimmed.StartsWith("speak ", StringComparison.OrdinalIgnoreCase))
        {
            var phrase = TextSanitizer.TruncateTtsText(trimmed[6..]);
            if (!string.IsNullOrEmpty(phrase))
            {
                QueueSpeak(new SpeakRequest(phrase, SpeechPriority.High));
            }

            return;
        }

        ToggleConfigUi();
    }

    private void ToggleConfigUi() => configWindow.Toggle();
}
