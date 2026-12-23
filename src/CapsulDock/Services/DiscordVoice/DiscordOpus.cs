using System;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;

namespace CapsulDock.Services.DiscordVoice;

/// <summary>Голос одного человека: пакеты Opus из Discord → PCM 16 кГц моно, как ждут Vosk и Gemini.</summary>
public sealed class DiscordVoiceDecoder
{
    public const int SampleRate = 16000;
    private const int FrameSamples = SampleRate / 50; // Discord шлёт по 20 мс
    private readonly IOpusDecoder _decoder = OpusCodecFactory.CreateDecoder(SampleRate, 1);
    private readonly short[] _pcm = new short[SampleRate * 120 / 1000 * 4]; // кадр до 120 мс и до трёх потерянных
    private ushort? _last;

    /// <summary>Пакет → PCM. Пропавшие в сети кадры (до трёх) достраивает сам кодек; старые и повторные пакеты — пусто.</summary>
    public byte[] Decode(ReadOnlySpan<byte> packet, ushort sequence)
    {
        int done = 0;
        if (_last is ushort last)
        {
            short step = (short)(sequence - last);
            if (step <= 0 && step > -50) return Array.Empty<byte>(); // дальше 50 назад — собеседник переподключился
            for (int lost = 1; lost < step && step <= 4; lost++)
                done += _decoder.Decode(ReadOnlySpan<byte>.Empty, _pcm.AsSpan(done), FrameSamples, false);
        }
        _last = sequence;
        done += _decoder.Decode(packet, _pcm.AsSpan(done), SampleRate * 120 / 1000, false);
        return MemoryMarshal.AsBytes(_pcm.AsSpan(0, done)).ToArray();
    }
}

/// <summary>Голос Капсулки: PCM 24 кГц моно из Gemini → пакеты Opus по 20 мс.</summary>
public sealed class DiscordVoiceEncoder
{
    public const int SampleRate = 24000;
    public const int FrameBytes = SampleRate / 50 * 2; // 20 мс, 16 бит
    private readonly IOpusEncoder _encoder = OpusCodecFactory.CreateEncoder(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
    private readonly byte[] _packet = new byte[1275];

    public DiscordVoiceEncoder() => _encoder.Bitrate = 64000;

    /// <summary>Кадр ровно в <see cref="FrameBytes"/> байт. Результат живёт до следующего вызова.</summary>
    public ReadOnlyMemory<byte> Encode(ReadOnlySpan<byte> pcm)
    {
        int n = _encoder.Encode(MemoryMarshal.Cast<byte, short>(pcm), SampleRate / 50, _packet, _packet.Length);
        return _packet.AsMemory(0, n);
    }
}
