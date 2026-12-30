using System;
using System.Collections.Generic;

namespace WikarIsland.Services;

/// <summary>
/// Секундомер с кругами. Один на весь Док, как и таймер: сколько бы виджетов его ни показывало, время общее.
/// Отсчёт — разницей часов, поэтому, пока виджет не видно, ничего не тикает.
/// </summary>
public sealed class StopwatchService
{
    private readonly Func<TimeSpan> _clock;
    private readonly List<TimeSpan> _laps = new();
    private TimeSpan _before;
    private TimeSpan? _since;

    public StopwatchService(Func<TimeSpan>? clock = null) => _clock = clock ?? (() => TimeSpan.FromMilliseconds(Environment.TickCount64));

    public bool Running => _since != null;
    public TimeSpan Elapsed => _since is TimeSpan s ? _before + (_clock() - s) : _before;

    /// <summary>Отметки кругов от начала отсчёта.</summary>
    public IReadOnlyList<TimeSpan> Laps => _laps;

    public event Action? Changed;

    public void Toggle()
    {
        if (_since == null) _since = _clock();
        else
        {
            _before = Elapsed;
            _since = null;
        }
        Changed?.Invoke();
    }

    public void Lap()
    {
        if (!Running) return;
        _laps.Add(Elapsed);
        Changed?.Invoke();
    }

    public void Reset()
    {
        _before = TimeSpan.Zero;
        _since = null;
        _laps.Clear();
        Changed?.Invoke();
    }

    /// <summary>«1:05.3», после часа — «1:02:05».</summary>
    public static string Format(TimeSpan t) => t.TotalHours >= 1
        ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
        : $"{t.Minutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
}
