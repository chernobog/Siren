using Siren.Core.Security;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace Siren.Ipc;

public sealed class SirenIpc : IDisposable
{
    public const int IpcApiVersion = 1;
    public const string SpeakChannel = "Siren.Speak";
    public const string VersionChannel = "Siren.Version";

    private readonly ICallGateProvider<string, object?> speakProvider;
    private readonly ICallGateProvider<int> versionProvider;

    public SirenIpc(IDalamudPluginInterface pluginInterface, Action<string> onSpeak)
    {
        speakProvider = pluginInterface.GetIpcProvider<string, object?>(SpeakChannel);
        versionProvider = pluginInterface.GetIpcProvider<int>(VersionChannel);

        speakProvider.RegisterAction(rawText =>
        {
            var sanitized = TextSanitizer.SanitizeText(rawText).Trim();
            if (!string.IsNullOrEmpty(sanitized))
            {
                onSpeak(sanitized);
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
