using Siren.Core.Audio;
using Siren.Core.Security;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NLayer.NAudioSupport;

namespace Siren.Audio;

public sealed class WaveOutAudioPlayer : IAudioPlayer
{
    public const int MaxConcurrentPlaybacks = 8;

    private readonly SemaphoreSlim queueGate = new(1, 1);
    private readonly SemaphoreSlim concurrencyGate = new(MaxConcurrentPlaybacks, MaxConcurrentPlaybacks);
    private readonly Lock activeLock = new();
    private readonly HashSet<PlaybackHandle> activeHandles = [];
    private volatile bool disposed;

    public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices()
    {
        var devices = new List<AudioOutputDeviceInfo>
        {
            new(-1, "System Default"),
        };

        try
        {
            var count = WaveOut.DeviceCount;
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var caps = WaveOut.GetCapabilities(i);
                    var name = TextSanitizer.SanitizeText(caps.ProductName);
                    devices.Add(new AudioOutputDeviceInfo(i, string.IsNullOrWhiteSpace(name) ? $"Device {i}" : name));
                }
                catch
                {
                    // Skip devices that fail capability query.
                }
            }
        }
        catch
        {
            // Headless or unavailable audio subsystem: fall back to System Default entry only.
        }

        return devices;
    }

    public async Task PlayAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(disposed, this);

        if (payload.Data.Length == 0)
        {
            return;
        }

        if (options.QueueSpeech)
        {
            await queueGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await PlayWithConcurrencyLimitAsync(payload, options, ct).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    queueGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Player disposed while queued.
                }
            }
        }
        else
        {
            await PlayWithConcurrencyLimitAsync(payload, options, ct).ConfigureAwait(false);
        }
    }

    public void StopAll()
    {
        PlaybackHandle[] snapshot;
        lock (activeLock)
        {
            snapshot = [.. activeHandles];
        }

        foreach (var handle in snapshot)
        {
            handle.Stop();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        StopAll();
        queueGate.Dispose();
        concurrencyGate.Dispose();
    }

    private async Task PlayWithConcurrencyLimitAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct)
    {
        await concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await PlayInternalAsync(payload, options, ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                concurrencyGate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Player disposed while active.
            }
        }
    }

    private async Task PlayInternalAsync(AudioPayload payload, AudioPlaybackOptions options, CancellationToken ct)
    {
        if (disposed)
        {
            return;
        }

        var (backingStream, waveProvider) = CreateWaveProvider(payload);
        var volume = Math.Clamp(options.Volume, 0.0f, 1.5f);
        var sampleProvider = new VolumeSampleProvider(waveProvider.ToSampleProvider())
        {
            Volume = volume,
        };

        var waveOut = new WaveOut
        {
            DeviceNumber = options.OutputDeviceNumber >= -1 ? options.OutputDeviceNumber : -1,
        };

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new PlaybackHandle(waveOut, backingStream, waveProvider as IDisposable, tcs, OnHandleClosed);

        lock (activeLock)
        {
            if (disposed)
            {
                handle.DisposeResources();
                return;
            }

            activeHandles.Add(handle);
        }

        waveOut.PlaybackStopped += handle.OnPlaybackStopped;

        try
        {
            waveOut.Init(sampleProvider);
            waveOut.Play();
        }
        catch
        {
            handle.Stop();
            throw;
        }

        using var reg = ct.Register(static state => ((PlaybackHandle)state!).Stop(), handle);
        await tcs.Task.ConfigureAwait(false);
    }

    private void OnHandleClosed(PlaybackHandle handle)
    {
        lock (activeLock)
        {
            activeHandles.Remove(handle);
        }
    }

    private static (MemoryStream Stream, IWaveProvider Provider) CreateWaveProvider(AudioPayload payload)
    {
        if (payload.Format == AudioContainerFormat.Mp3)
        {
            var mp3Stream = new MemoryStream(payload.Data, writable: false);
            try
            {
                var mp3Reader = new Mp3FileReaderBase(mp3Stream, wf => new Mp3FrameDecompressor(wf));
                return (mp3Stream, mp3Reader);
            }
            catch
            {
                mp3Stream.Dispose();
                throw;
            }
        }

        var rawBytes = payload.Format == AudioContainerFormat.RawPcm
            ? WavParser.WrapPcmAsWav(payload.Data, payload.SampleRate, payload.Channels, payload.BitsPerSample)
            : payload.Data;

        var parsed = WavParser.Parse(rawBytes);
        var waveFormat = parsed.IsIeeeFloat
            ? WaveFormat.CreateIeeeFloatWaveFormat(parsed.SampleRate, parsed.Channels)
            : new WaveFormat(parsed.SampleRate, parsed.BitsPerSample, parsed.Channels);

        var pcmStream = new MemoryStream(parsed.RawBytes, parsed.DataOffset, parsed.DataLength, writable: false);
        var rawStream = new RawSourceWaveStream(pcmStream, waveFormat);
        return (pcmStream, rawStream);
    }

    private sealed class PlaybackHandle(
        WaveOut waveOut,
        MemoryStream backingStream,
        IDisposable? readerDisposable,
        TaskCompletionSource tcs,
        Action<PlaybackHandle> onClosed)
    {
        private int cleanedUp;

        public void OnPlaybackStopped(object? sender, StoppedEventArgs args)
        {
            DisposeResources();
        }

        public void Stop()
        {
            try
            {
                waveOut.Stop();
            }
            catch
            {
                // Device may already be stopped or unplugged.
            }
            finally
            {
                DisposeResources();
            }
        }

        public void DisposeResources()
        {
            if (Interlocked.Exchange(ref cleanedUp, 1) != 0)
            {
                return;
            }

            waveOut.PlaybackStopped -= OnPlaybackStopped;
            onClosed(this);

            try
            {
                waveOut.Dispose();
            }
            catch
            {
                // Ignore disposal errors from audio driver teardown.
            }

            try
            {
                readerDisposable?.Dispose();
            }
            catch
            {
                // Ignore reader disposal errors.
            }

            try
            {
                backingStream.Dispose();
            }
            catch
            {
                // Ignore stream disposal errors.
            }

            tcs.TrySetResult();
        }
    }
}
