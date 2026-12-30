using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Siren.Core.Security;

namespace Siren.Ipc;

public sealed class SirenIpc : IDisposable
{
    public const int IpcApiVersion = 1;
    public const string SpeakChannel = "Siren.Speak";
    public const string VersionChannel = "Siren.Version";

    private readonly ICallGateProvider<string, object?> speakProvider;
    private readonly ICallGateProvider<int> versionProvider;

    public SirenIpc(
        IDalamudPluginInterface pluginInterface,
        Func<bool> isIpcEnabled,
        TokenBucketRateLimiter rateLimiter,
        Action<string> onSpeak)
    {
        speakProvider = pluginInterface.GetIpcProvider<string, object?>(SpeakChannel);
        versionProvider = pluginInterface.GetIpcProvider<int>(VersionChannel);

        speakProvider.RegisterAction(rawText =>
        {
            if (!isIpcEnabled() || !rateLimiter.TryAcquire())
            {
                return;
            }

            var bounded = TextSanitizer.TruncateTtsText(rawText);
            if (!string.IsNullOrEmpty(bounded))
            {
                onSpeak(bounded);
            }
        });

        versionProvider.RegisterFunc(() => IpcApiVersion);
    }

    public void Dispose()
    {
        speakProvider.UnregisterAction();
        versionProvider.UnregisterFunc();
    }
}
