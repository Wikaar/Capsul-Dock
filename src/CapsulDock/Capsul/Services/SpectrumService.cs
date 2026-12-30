using System;
using System.Collections.Generic;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

namespace WikarIsland.Services;

/// <summary>
/// Настоящий визуализатор: слушаем то, что играет в колонках (WASAPI loopback), считаем БПФ
/// и раскладываем по нескольким полосам — от басов к верхам. Работает только пока играет музыка.
/// </summary>
public sealed class SpectrumService : IDisposable
{
    public const int Bands = 5;
    /// <summary>Частых полос — для большого визуализатора в виджете.</summary>
    public const int FineBands = 28;
    private const int FftLog = 11;            // 2048 отсчётов
    private const int FftSize = 1 << FftLog;

    private readonly object _lock = new();
    private readonly float[] _buffer = new float[FftSize];
    private readonly Complex[] _fft = new Complex[FftSize];
    private readonly float[] _levels = new float[Bands];
    private readonly float[] _peaks = new float[Bands];
    private readonly float[] _fine = new float[FineBands];
    private readonly float[] _finePeaks = new float[FineBands];
    private readonly HashSet<object> _holders = new();
    private int _filled;
    private WasapiLoopbackCapture? _capture;
    private int _sampleRate = 48000;
    private DateTime _lastData;

    public bool Running => _capture != null;

    /// <summary>Есть свежие данные (последние полсекунды) — иначе визуализатор показывает простую анимацию.</summary>
    public bool Live => Running && (DateTime.Now - _lastData).TotalMilliseconds < 500;

    /// <summary>Слушать звук, пока это нужно [holder]: визуализаторов может быть несколько.</summary>
    public void Start(object holder)
    {
        _holders.Add(holder);
        Start();
    }

    /// <summary>[holder] больше не показывает спектр. Захват останавливается, когда он не нужен никому.</summary>
    public void Stop(object holder)
    {
        _holders.Remove(holder);
        if (_holders.Count == 0) Stop();
    }

    private void Start()
    {
        if (_capture != null) return;
        try
        {
            var capture = new WasapiLoopbackCapture();
            WaveFormat f = capture.WaveFormat;
            if (f.Encoding != WaveFormatEncoding.IeeeFloat && f.BitsPerSample != 16 && f.Encoding != WaveFormatEncoding.Extensible)
            {
                capture.Dispose();
                return;
            }
            _sampleRate = f.SampleRate;
            capture.DataAvailable += OnData;
            capture.RecordingStopped += (_, _) => { };
            capture.StartRecording();
            _capture = capture;
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            _capture = null;
        }
    }

    private void Stop()
    {
        WasapiLoopbackCapture? c = _capture;
        _capture = null;
        if (c == null) return;
        try
        {
            c.DataAvailable -= OnData;
            c.StopRecording();
            c.Dispose();
        }
        catch
        {
            // устройство пропало — не страшно
        }
        lock (_lock)
        {
            Array.Clear(_levels);
            Array.Clear(_fine);
        }
    }

    /// <summary>Уровни полос 0…1 (сглаженные).</summary>
    public float[] Levels()
    {
        lock (_lock) return (float[])_levels.Clone();
    }

    /// <summary>Уровни частых полос 0…1.</summary>
    public float[] FineLevels()
    {
        lock (_lock) return (float[])_fine.Clone();
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (_capture == null) return;
        WaveFormat f = _capture.WaveFormat;
        int channels = Math.Max(1, f.Channels);
        bool isFloat = f.BitsPerSample == 32;
        int bytesPerSample = f.BitsPerSample / 8;
        int frameBytes = bytesPerSample * channels;
        _lastData = DateTime.Now;

        for (int pos = 0; pos + frameBytes <= e.BytesRecorded; pos += frameBytes)
        {
            float sum = 0;
            for (int ch = 0; ch < channels; ch++)
            {
                int at = pos + ch * bytesPerSample;
                sum += isFloat ? BitConverter.ToSingle(e.Buffer, at) : BitConverter.ToInt16(e.Buffer, at) / 32768f;
            }
            _buffer[_filled++] = sum / channels;
            if (_filled == FftSize)
            {
                Analyze();
                // половинное перекрытие — плавнее
                Array.Copy(_buffer, FftSize / 2, _buffer, 0, FftSize / 2);
                _filled = FftSize / 2;
            }
        }
    }

    private void Analyze()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _fft[i].X = (float)(_buffer[i] * FastFourierTransform.HannWindow(i, FftSize));
            _fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, FftLog, _fft);

        Measure(_levels, _peaks, 0.6);
        Measure(_fine, _finePeaks, 0.6 * Bands / FineBands);
    }

    /// <summary>Разложить спектр по полосам [levels] — их число задаёт длина массива.</summary>
    private void Measure(float[] levels, float[] peaks, double lift)
    {
        int count = levels.Length;
        // логарифмические полосы 50 Гц … 12 кГц
        double lo = 50, hi = Math.Min(12000, _sampleRate / 2.0);
        double binHz = (double)_sampleRate / FftSize;
        var bands = new float[count];
        for (int b = 0; b < count; b++)
        {
            double f1 = lo * Math.Pow(hi / lo, (double)b / count);
            double f2 = lo * Math.Pow(hi / lo, (double)(b + 1) / count);
            int i1 = Math.Max(1, (int)(f1 / binHz));
            int i2 = Math.Min(FftSize / 2 - 1, Math.Max(i1 + 1, (int)(f2 / binHz)));
            double power = 0;
            for (int i = i1; i < i2; i++)
                power = Math.Max(power, Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y));
            // в децибелы и в 0…1 (−60 дБ … 0 дБ), верхи подтягиваем — их энергия меньше
            double db = 20 * Math.Log10(power * (1 + b * lift) + 1e-9);
            bands[b] = (float)Math.Clamp((db + 62) / 52, 0, 1);
        }

        lock (_lock)
        {
            for (int b = 0; b < count; b++)
            {
                // быстрый подъём, плавный спад; плюс авто-усиление по пику полосы
                peaks[b] = Math.Max(bands[b], peaks[b] * 0.995f);
                float v = peaks[b] > 0.05f ? bands[b] / peaks[b] : bands[b];
                v = Math.Clamp(v * v, 0, 1);
                levels[b] = v > levels[b] ? v : levels[b] * 0.82f + v * 0.18f;
            }
        }
    }

    public void Dispose()
    {
        _holders.Clear();
        Stop();
    }
}
