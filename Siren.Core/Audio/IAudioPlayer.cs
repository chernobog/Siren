namespace Siren.Core.Audio;

public interface IAudioPlayer : IDisposable
{
    Task PlayAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct = default);

    IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices();

    void StopAll();
}
