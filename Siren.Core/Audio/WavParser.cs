using System.Buffers.Binary;

namespace Siren.Core.Audio;

public sealed record ParsedWav(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    bool IsIeeeFloat,
    int DataOffset,
    int DataLength,
    byte[] RawBytes)
{
    public ReadOnlyMemory<byte> PcmData => RawBytes.AsMemory(DataOffset, DataLength);
}

public static class WavParser
{
    public const int MaxAudioBytes = 16 * 1024 * 1024;
    private const ushort FormatPcm = 1;
    private const ushort FormatIeeeFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    private static readonly byte[] SubFormatPcm =
    [
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00,
        0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    private static readonly byte[] SubFormatIeeeFloat =
    [
        0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00,
        0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    public static ParsedWav Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length > MaxAudioBytes)
        {
            throw new InvalidDataException($"WAV payload exceeds maximum allowed size of {MaxAudioBytes} bytes.");
        }

        if (bytes.Length < 44)
        {
            throw new InvalidDataException("WAV data is truncated (fewer than 44 bytes).");
        }

        var span = bytes.AsSpan();
        if (!span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Invalid WAV header (expected RIFF/WAVE).");
        }

        var declaredRiffSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        if (declaredRiffSize < 4 || (long)declaredRiffSize + 8L > bytes.Length)
        {
            throw new InvalidDataException("WAV RIFF chunk size is invalid or exceeds payload length.");
        }

        var hasFmt = false;
        var hasData = false;
        var isFloat = false;
        var channels = 0;
        var sampleRate = 0;
        var bitsPerSample = 0;
        var dataOffset = 0;
        var dataLength = 0;

        long offset = 12;
        long riffEnd = (long)declaredRiffSize + 8L;

        while (offset + 8L <= riffEnd)
        {
            var chunkId = span.Slice((int)offset, 4);
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice((int)offset + 4, 4));
            var payloadStart = offset + 8L;
            var payloadEnd = payloadStart + chunkSize;

            if (payloadEnd > riffEnd || payloadEnd > bytes.Length)
            {
                throw new InvalidDataException("WAV sub-chunk size exceeds container bounds.");
            }

            if (chunkId.SequenceEqual("fmt "u8))
            {
                if (chunkSize < 16)
                {
                    throw new InvalidDataException("WAV fmt chunk is too short.");
                }

                var fmt = span.Slice((int)payloadStart, (int)chunkSize);
                var audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[..2]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(2, 2));
                var sampleRateU32 = BinaryPrimitives.ReadUInt32LittleEndian(fmt.Slice(4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(14, 2));

                if (audioFormat == FormatExtensible)
                {
                    if (chunkSize < 40)
                    {
                        throw new InvalidDataException("WAV extensible fmt chunk is truncated.");
                    }

                    var subFormat = fmt.Slice(24, 16);
                    if (subFormat.SequenceEqual(SubFormatPcm))
                    {
                        isFloat = false;
                    }
                    else if (subFormat.SequenceEqual(SubFormatIeeeFloat))
                    {
                        isFloat = true;
                    }
                    else
                    {
                        throw new InvalidDataException("Unsupported WAV extensible sub-format.");
                    }
                }
                else if (audioFormat == FormatPcm)
                {
                    isFloat = false;
                }
                else if (audioFormat == FormatIeeeFloat)
                {
                    isFloat = true;
                }
                else
                {
                    throw new InvalidDataException($"Unsupported WAV audio format tag: {audioFormat}.");
                }

                if (channels is < 1 or > 2)
                {
                    throw new InvalidDataException($"Unsupported WAV channel count: {channels}.");
                }

                if (sampleRateU32 is < 8000 or > 192000)
                {
                    throw new InvalidDataException($"Unsupported WAV sample rate: {sampleRateU32}.");
                }

                if (isFloat)
                {
                    if (bitsPerSample != 32)
                    {
                        throw new InvalidDataException($"Unsupported IEEE float bit depth: {bitsPerSample}.");
                    }
                }
                else if (bitsPerSample is not (8 or 16 or 24 or 32))
                {
                    throw new InvalidDataException($"Unsupported PCM bit depth: {bitsPerSample}.");
                }

                sampleRate = (int)sampleRateU32;
                hasFmt = true;
            }
            else if (chunkId.SequenceEqual("data"u8))
            {
                if (!hasFmt)
                {
                    throw new InvalidDataException("WAV data chunk encountered before fmt chunk.");
                }

                if (chunkSize > MaxAudioBytes)
                {
                    throw new InvalidDataException("WAV data chunk exceeds maximum allowed size.");
                }

                dataOffset = (int)payloadStart;
                dataLength = (int)chunkSize;
                hasData = true;
                break;
            }

            // RIFF chunks are padded to even byte boundaries.
            offset = payloadEnd + (chunkSize & 1);
        }

        if (!hasFmt || !hasData)
        {
            throw new InvalidDataException("WAV payload is missing required fmt or data chunk.");
        }

        var frameSize = channels * (bitsPerSample / 8);
        if (frameSize <= 0 || dataLength % frameSize != 0)
        {
            throw new InvalidDataException("WAV data length is not aligned to sample frame size.");
        }

        return new ParsedWav(sampleRate, channels, bitsPerSample, isFloat, dataOffset, dataLength, bytes);
    }

    public static byte[] WrapPcmAsWav(ReadOnlySpan<byte> pcmBytes, int sampleRate, int channels, int bitsPerSample)
    {
        if (sampleRate is < 8000 or > 192000)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be between 8000 and 192000 Hz.");
        }

        if (channels is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "Channels must be 1 or 2.");
        }

        if (bitsPerSample is not (8 or 16 or 24 or 32))
        {
            throw new ArgumentOutOfRangeException(nameof(bitsPerSample), "Bits per sample must be 8, 16, 24, or 32.");
        }

        if (pcmBytes.Length > MaxAudioBytes - 44)
        {
            throw new InvalidDataException("PCM payload exceeds maximum allowed WAV size.");
        }

        var blockAlign = (ushort)(channels * (bitsPerSample / 8));
        var byteRate = (uint)(sampleRate * blockAlign);
        var dataSize = (uint)pcmBytes.Length;
        var output = new byte[44 + pcmBytes.Length];
        var span = output.AsSpan();

        "RIFF"u8.CopyTo(span[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), 36u + dataSize);
        "WAVE"u8.CopyTo(span.Slice(8, 4));

        "fmt "u8.CopyTo(span.Slice(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), 16u);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(20, 2), FormatPcm);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(22, 2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(24, 4), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(28, 4), byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(32, 2), blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(34, 2), (ushort)bitsPerSample);

        "data"u8.CopyTo(span.Slice(36, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(40, 4), dataSize);
        pcmBytes.CopyTo(span[44..]);

        return output;
    }
}
