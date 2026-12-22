using System;
using NAudio.Wave;
using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

public class VoiceOutputTests
{
    /// <summary>Постоянный сигнал 0,5 — как голос Fish Audio: 24 кГц, моно.</summary>
    private sealed class Constant : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(24000, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            Array.Fill(buffer, 0.5f, offset, count);
            return count;
        }
    }

    [Theory]
    [InlineData(24000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void VoiceIsStereoAtDeviceRate(int deviceRate)
    {
        ISampleProvider sp = VoiceOutput.ToStereo(new Constant(), deviceRate);

        Assert.Equal(2, sp.WaveFormat.Channels);
        Assert.Equal(deviceRate, sp.WaveFormat.SampleRate);
        Assert.Equal(WaveFormatEncoding.IeeeFloat, sp.WaveFormat.Encoding);
    }

    [Fact]
    public void VoiceIsHeardInBothChannels()
    {
        ISampleProvider sp = VoiceOutput.ToStereo(new Constant(), 48000);
        var buffer = new float[4800];
        int read = sp.Read(buffer, 0, buffer.Length);

        Assert.True(read > 2000);
        int i = read / 2 & ~1;
        Assert.InRange(buffer[i], 0.4f, 0.6f);
        Assert.InRange(buffer[i + 1], 0.4f, 0.6f);
    }
}
