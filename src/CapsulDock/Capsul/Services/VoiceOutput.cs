using System;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WikarIsland.Services;

/// <summary>Windows не открыла устройство вывода звука (сама озвучка при этом исправна).</summary>
public sealed class AudioOutputException : Exception
{
    public AudioOutputException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>В каком виде голос уходит в устройство вывода.</summary>
public static class VoiceOutput
{
    /// <summary>
    /// Моно-голос → стерео float с частотой устройства. Всегда стерео, даже если у устройства 5.1 или 7.1:
    /// больше двух каналов в простом WAVEFORMATEX Windows не принимает (E_INVALIDARG), а стерео
    /// в общем режиме она сама раскладывает по колонкам (WasapiOut открывает поток с AutoConvertPcm).
    /// </summary>
    public static ISampleProvider ToStereo(ISampleProvider mono, int deviceRate)
    {
        ISampleProvider sp = mono;
        if (sp.WaveFormat.SampleRate != deviceRate) sp = new WdlResamplingSampleProvider(sp, deviceRate);
        return new MonoToStereoSampleProvider(sp);
    }
}
