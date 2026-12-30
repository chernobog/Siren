namespace Siren.Core.Audio;

public enum AudioContainerFormat
{
    Wav = 0,
    Mp3 = 1,
    RawPcm = 2,
}

public sealed record AudioPayload(
    byte[] Data,
    AudioContainerFormat Format,
    int SampleRate = 0,
    int Channels = 0,
    int BitsPerSample = 0);

public sealed record AudioPlaybackOptions(
    int OutputDeviceNumber = -1,
    float Volume = 1.0f,
    bool QueueSpeech = false);

public sealed record AudioOutputDeviceInfo(
    int DeviceNumber,
    string Name);
