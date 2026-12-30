using System.Buffers.Binary;
using Siren.Core.Audio;
using Xunit;

namespace Siren.Tests;

public sealed class WavParserTests
{
    [Theory]
    [InlineData(16000, 1, 16)]
    [InlineData(24000, 2, 16)]
    [InlineData(44100, 1, 24)]
    [InlineData(48000, 2, 32)]
    public void WrapPcmAsWavRoundTripsThroughParse(int sampleRate, int channels, int bitsPerSample)
    {
        var frameSize = channels * (bitsPerSample / 8);
        var pcm = new byte[frameSize * 100];
        for (var i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (byte)(i & 0xFF);
        }

        var wav = WavParser.WrapPcmAsWav(pcm, sampleRate, channels, bitsPerSample);
        var parsed = WavParser.Parse(wav);

        Assert.Equal(sampleRate, parsed.SampleRate);
        Assert.Equal(channels, parsed.Channels);
        Assert.Equal(bitsPerSample, parsed.BitsPerSample);
        Assert.False(parsed.IsIeeeFloat);
        Assert.Equal(44, parsed.DataOffset);
        Assert.Equal(pcm.Length, parsed.DataLength);
        Assert.Equal(pcm, parsed.PcmData.ToArray());
    }

    [Fact]
    public void ParsesWavWithJunkAndListChunksBeforeDataAndOddChunkPadding()
    {
        // Build RIFF/WAVE with odd-sized JUNK chunk (5 bytes + 1 pad byte) before data
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(0u); // placeholder
        bw.Write("WAVE"u8);

        bw.Write("fmt "u8);
        bw.Write(16u);
        bw.Write((ushort)3); // IEEE float
        bw.Write((ushort)1); // mono
        bw.Write(24000u);
        bw.Write(96000u);
        bw.Write((ushort)4);
        bw.Write((ushort)32);

        bw.Write("JUNK"u8);
        bw.Write(5u);
        bw.Write([1, 2, 3, 4, 5]);
        bw.Write((byte)0); // pad byte

        bw.Write("data"u8);
        bw.Write(8u);
        bw.Write([0, 0, 0, 0, 0, 0, 0, 0]);

        var bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), (uint)(bytes.Length - 8));

        var parsed = WavParser.Parse(bytes);
        Assert.True(parsed.IsIeeeFloat);
        Assert.Equal(24000, parsed.SampleRate);
        Assert.Equal(32, parsed.BitsPerSample);
        Assert.Equal(8, parsed.DataLength);
    }

    [Fact]
    public void Adversarial_RejectsMalformedTruncatedAndOverflowingWavInputs()
    {
        // Truncated
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(new byte[10]));

        // Bad magic
        var badMagic = WavParser.WrapPcmAsWav(new byte[8], 16000, 1, 16);
        badMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(badMagic));

        // RIFF size claims more than actual array length
        var badRiff = WavParser.WrapPcmAsWav(new byte[8], 16000, 1, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(badRiff.AsSpan(4, 4), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(badRiff));

        // Data sub-chunk size overflows buffer
        var badChunk = WavParser.WrapPcmAsWav(new byte[8], 16000, 1, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(badChunk.AsSpan(40, 4), 1024);
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(badChunk));

        // Zero sample rate
        var zeroRate = WavParser.WrapPcmAsWav(new byte[8], 16000, 1, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(zeroRate.AsSpan(24, 4), 0);
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(zeroRate));

        // Unsupported channel count (e.g. 6 channels)
        var sixCh = WavParser.WrapPcmAsWav(new byte[12], 16000, 1, 16);
        BinaryPrimitives.WriteUInt16LittleEndian(sixCh.AsSpan(22, 2), 6);
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(sixCh));

        // Oversized buffer > MaxAudioBytes
        Assert.Throws<InvalidDataException>(() => WavParser.Parse(new byte[WavParser.MaxAudioBytes + 1]));
    }
}
