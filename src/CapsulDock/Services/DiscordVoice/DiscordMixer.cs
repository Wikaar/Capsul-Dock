using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace CapsulDock.Services.DiscordVoice;

/// <summary>
/// Общая беседа: голоса нескольких людей → один поток PCM 16 кГц моно для Gemini. Говорят по очереди — звук идёт как есть,
/// говорят разом — складывается. Все молчат — отдаётся тишина: по ней Gemini понимает конец фразы.
/// Не потокобезопасен: зовётся только из цикла слуха.
/// </summary>
public sealed class DiscordMixer
{
    private const int BytesPerMs = DiscordVoiceDecoder.SampleRate / 1000 * 2;
    private const int MaxSilenceMs = 300;

    private readonly double _quietMs;
    private readonly Dictionary<ulong, Voice> _voices = new();
    private DateTime _sentAt = DateTime.MinValue;

    private sealed class Voice
    {
        public readonly List<byte> Pending = new();
        public DateTime Last;
    }

    /// <param name="quietMs">Пакетов нет дольше — человек замолчал, остальные его больше не ждут.</param>
    public DiscordMixer(double quietMs) => _quietMs = quietMs;

    public void Add(ulong user, byte[] pcm, DateTime now)
    {
        if (!_voices.TryGetValue(user, out Voice? v)) _voices[user] = v = new Voice();
        v.Pending.AddRange(pcm);
        v.Last = now;
    }

    /// <summary>Что накопилось к этому моменту. Пусто — ждём, пока дойдёт звук того, кто сейчас говорит.</summary>
    public byte[] Read(DateTime now)
    {
        List<Voice> speaking = _voices.Values.Where(v => (now - v.Last).TotalMilliseconds < _quietMs).ToList();
        int length;
        if (speaking.Count > 0)
        {
            // берём столько, сколько есть у каждого говорящего: иначе в чьей-то речи появились бы дырки
            length = speaking.Min(v => v.Pending.Count);
        }
        else
        {
            int silence = _sentAt == DateTime.MinValue ? 0 : (int)Math.Clamp((now - _sentAt).TotalMilliseconds, 0, MaxSilenceMs) * BytesPerMs;
            length = Math.Max(silence, _voices.Count > 0 ? _voices.Values.Max(v => v.Pending.Count) : 0);
        }
        _sentAt = now;
        if (length == 0) return Array.Empty<byte>();

        var result = new byte[length];
        Span<short> mix = MemoryMarshal.Cast<byte, short>(result.AsSpan());
        foreach (Voice v in _voices.Values)
        {
            int take = Math.Min(length, v.Pending.Count);
            if (take == 0) continue;
            ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(CollectionsMarshal.AsSpan(v.Pending)[..take]);
            for (int i = 0; i < pcm.Length; i++) mix[i] = (short)Math.Clamp(mix[i] + pcm[i], short.MinValue, short.MaxValue);
            v.Pending.RemoveRange(0, take);
        }
        return result;
    }

    public void Clear()
    {
        _voices.Clear();
        _sentAt = DateTime.MinValue;
    }
}

/// <summary>
/// Последняя фраза хозяина — только его голос. В общей беседе команды компьютеру выполняются по ней:
/// что бы ни сказали друзья, до инструментов их звук не доходит.
/// </summary>
public sealed class DiscordLastPhrase
{
    public const double PauseSeconds = 2.5;  // пауза дольше — началась новая фраза
    public const double FreshSeconds = 10;   // сказано раньше — это уже не про текущую просьбу
    private const int MaxBytes = DiscordVoiceDecoder.SampleRate * 2 * 20;

    private readonly object _lock = new();
    private readonly List<byte> _pcm = new();
    private DateTime _last = DateTime.MinValue;

    public void Add(byte[] pcm, DateTime now)
    {
        lock (_lock)
        {
            double pause = (now - _last).TotalSeconds;
            if (pause > PauseSeconds) _pcm.Clear();
            else if (pause > 0.15) _pcm.AddRange(new byte[(int)(pause * DiscordVoiceDecoder.SampleRate) * 2]); // Discord тишину не шлёт
            _pcm.AddRange(pcm);
            if (_pcm.Count > MaxBytes) _pcm.RemoveRange(0, _pcm.Count - MaxBytes);
            _last = now;
        }
    }

    /// <summary>Забрать фразу. null — хозяин в последние секунды ничего не говорил. Второй раз ту же фразу не отдаёт.</summary>
    public byte[]? Take(DateTime now)
    {
        lock (_lock)
        {
            byte[]? phrase = _pcm.Count > 0 && (now - _last).TotalSeconds <= FreshSeconds ? _pcm.ToArray() : null;
            _pcm.Clear();
            return phrase;
        }
    }
}
