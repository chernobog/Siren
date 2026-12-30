using Siren.Core.Audio;
using Siren.Core.Config;

namespace Siren.Core.Tts;

public interface ITtsProvider
{
    TtsProviderType Type { get; }

    string GetCacheKey(SirenSettings settings);

    Task<AudioPayload> SynthesizeAsync(
        string text,
        SirenSettings settings,
        CancellationToken ct = default);
}
