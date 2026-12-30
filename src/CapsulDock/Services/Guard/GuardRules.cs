using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CapsulDock.Services.Guard;

/// <summary>Имена, по которым Док и сторож (CapsulGuard.exe) находят друг друга. Всё — внутри сеанса пользователя.</summary>
public static class GuardNames
{
    /// <summary>Док подаёт признак жизни (событие с автосбросом).</summary>
    public static string Beat(int pid) => $@"Local\CapsulDock.Guard.Beat.{pid}";
    /// <summary>Мьютекс работающего сторожа — по нему Док видит, что сторож на месте.</summary>
    public static string Alive(int pid) => $@"Local\CapsulDock.Guard.Alive.{pid}";
    /// <summary>Док просит сторожа уйти (выключили в настройках, сменили клавишу).</summary>
    public static string Stop(int pid) => $@"Local\CapsulDock.Guard.Stop.{pid}";
    /// <summary>Аварийная клавиша: показать панель задач, повторно — снова спрятать.</summary>
    public const string Toggle = @"Local\CapsulDock.Taskbar.Toggle";
    /// <summary>Ручной запуск --restore при работающем Доке: показать и больше не прятать.</summary>
    public const string Show = @"Local\CapsulDock.Taskbar.Show";
}

public enum GuardVerdict { Ok, Hung, Recovered }

/// <summary>
/// Признаки жизни Дока: молчит дольше предела — завис. Время считается только то, что компьютер не спал,
/// а после сна Доку даётся время проснуться.
/// </summary>
public sealed class HeartbeatWatch
{
    /// <summary>Столько молчания (без сна) — это зависание.</summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(20);
    /// <summary>Сам сторож не просыпался дольше этого — спал весь компьютер или ему не давали работать.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);

    private readonly double _limit;
    private double _silent;
    private long? _awake, _clock;

    public HeartbeatWatch(TimeSpan? limit = null) => _limit = (limit ?? DefaultLimit).TotalMilliseconds;

    public bool Hung { get; private set; }

    /// <param name="awakeMs">Часы, которые во сне стоят.</param>
    /// <param name="clockMs">Часы, которые во сне идут.</param>
    /// <param name="beat">С прошлого вызова Док подал признак жизни.</param>
    public GuardVerdict Step(long awakeMs, long clockMs, bool beat)
    {
        double awake = _awake is long a ? awakeMs - a : 0;
        double clock = _clock is long c ? clockMs - c : 0;
        _awake = awakeMs;
        _clock = clockMs;

        if (beat)
        {
            _silent = 0;
            if (!Hung) return GuardVerdict.Ok;
            Hung = false;
            return GuardVerdict.Recovered;
        }
        bool slept = clock - awake > 1000 || awake > Pause.TotalMilliseconds;
        if (slept) _silent = 0;
        else _silent += awake;
        if (Hung || _silent < _limit) return GuardVerdict.Ok;
        Hung = true;
        return GuardVerdict.Hung;
    }
}

/// <summary>Прямоугольник экрана в физических пикселях.</summary>
public readonly record struct GuardRect(int Left, int Top, int Right, int Bottom)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Left},{Top},{Right},{Bottom}");

    public static GuardRect? Parse(string text)
    {
        string[] p = text.Split(',');
        if (p.Length != 4) return null;
        var v = new int[4];
        for (int i = 0; i < 4; i++)
            if (!int.TryParse(p[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v[i])) return null;
        return v[2] > v[0] && v[3] > v[1] ? new GuardRect(v[0], v[1], v[2], v[3]) : null;
    }
}

/// <summary>Монитор до запуска Дока: границы и рабочая область.</summary>
public sealed record GuardMonitor(GuardRect Bounds, GuardRect Work);

/// <summary>
/// Какой была панель задач до Дока. Лежит в файле, пока Док работает: если файл есть, а Дока нет — панель не вернули.
/// Обычный текст «ключ=значение», чтобы сторожу не нужен был разбор JSON.
/// </summary>
public sealed record TaskbarSnapshot(int Pid, bool Hidden, int State, IReadOnlyList<GuardMonitor> Monitors)
{
    /// <summary>Биты состояния панели: автоскрытие и «поверх окон».</summary>
    public const int AutoHide = 1, OnTop = 2;

    public string Write()
    {
        var lines = new List<string> { $"pid={Pid}", $"hidden={(Hidden ? 1 : 0)}", $"state={State}" };
        lines.AddRange(Monitors.Select(m => $"monitor={m.Bounds}|{m.Work}"));
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>null — файл испорчен: восстанавливать по нему нельзя.</summary>
    public static TaskbarSnapshot? Read(string text)
    {
        int? pid = null, state = null;
        bool hidden = true;
        var monitors = new List<GuardMonitor>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string value = line[(eq + 1)..];
            switch (line[..eq])
            {
                case "pid" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int p): pid = p; break;
                case "state" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int s) && s <= (AutoHide | OnTop): state = s; break;
                case "hidden": hidden = value != "0"; break;
                case "monitor":
                    string[] parts = value.Split('|');
                    if (parts.Length == 2 && GuardRect.Parse(parts[0]) is { } b && GuardRect.Parse(parts[1]) is { } w) monitors.Add(new GuardMonitor(b, w));
                    break;
            }
        }
        return pid is int id && state is int st ? new TaskbarSnapshot(id, hidden, st, monitors) : null;
    }

    /// <summary>
    /// Рабочая область, которую надо вернуть монитору с такими границами. null — монитор другой, разрешение сменили
    /// или область уже та же.
    /// </summary>
    public GuardRect? WorkFor(GuardRect bounds, GuardRect current)
    {
        GuardMonitor? saved = Monitors.FirstOrDefault(m => m.Bounds == bounds);
        return saved == null || saved.Work == current ? null : saved.Work;
    }
}
