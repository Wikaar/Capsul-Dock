using System;
using System.Collections.Generic;
using System.Globalization;

namespace CapsulDock.Services;

/// <summary>Настройки окна Капсулы: место, ширина панелей, что показывать.</summary>
public sealed class CapsulWindowConfig
{
    /// <summary>Открывать окно вместе с Доком.</summary>
    public bool OpenOnStart { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    /// <summary>0 — размер ещё не меняли, берётся исходный.</summary>
    public double Width { get; set; }
    public double Height { get; set; }
    /// <summary>Ширина раскрытой боковой панели и колонки показателей (тянутся мышью).</summary>
    public double SideWidth { get; set; } = CapsulWindowRules.SideDefault;
    public double MetricsWidth { get; set; } = CapsulWindowRules.MetricsDefault;
    /// <summary>Раскрытый значок боковой панели; пусто — панель свёрнута.</summary>
    public string OpenItem { get; set; } = "";
    /// <summary>Значки, убранные из боковой панели.</summary>
    public List<string> HiddenItems { get; set; } = new();
    /// <summary>Виджеты, которые человек сам вынес значком на верхнюю панель (таймер, заметки, Steam…).</summary>
    public List<string> ExtraItems { get; set; } = new();
    public bool ShowMetrics { get; set; } = true;
    /// <summary>Температура и видеопамять: опрос датчиков, пока окно видно.</summary>
    public bool ShowTemperatures { get; set; } = true;
    /// <summary>Еле заметное движение ядра в покое; выключено — в покое ни одного кадра.</summary>
    public bool IdleMotion { get; set; } = true;
}

/// <summary>Капс-экран до 0.37: от старых настроек нужно только «был ли включён».</summary>
public sealed class LegacyCapsScreen
{
    public bool Enabled { get; set; }
}

/// <summary>Чем занята Капсулка в текстовом чате (голосом при этом она может молчать).</summary>
public enum ChatActivity
{
    None,
    Thinking,
    Answering,
}

/// <summary>Правила окна Капсулы — чистая логика без WPF.</summary>
public static class CapsulWindowRules
{
    public const double RailWidth = 56, SplitterWidth = 6;
    public const double SideDefault = 340, SideMin = 280, SideMax = 560;
    public const double MetricsDefault = 220, MetricsMin = 170, MetricsMax = 340;
    public const double CoreMin = 240;
    public const double DefaultWidth = 1040, DefaultHeight = 640, MinHeight = 440;

    /// <summary>Уже этого окно не сделать: значки, обе панели и ядро в наименьшем виде.</summary>
    public const double MinWidth = RailWidth + SideMin + SplitterWidth + CoreMin + SplitterWidth + MetricsMin;

    /// <summary>Нажали значок: другой — раскрыть его, тот же — свернуть панель (пустая строка).</summary>
    public static string Toggle(string open, string clicked) => open == clicked ? "" : clicked;

    /// <summary>
    /// Ширины панелей под окно шириной <paramref name="total"/>: ядру остаётся не меньше <see cref="CoreMin"/>,
    /// сначала ужимается боковая панель, потом показатели. Скрытая панель — ширина 0.
    /// </summary>
    public static (double Side, double Metrics) Fit(double total, double side, double metrics, bool sideOpen, bool metricsShown)
    {
        double s = sideOpen ? Clamp(side, SideMin, SideMax, SideDefault) : 0;
        double m = metricsShown ? Clamp(metrics, MetricsMin, MetricsMax, MetricsDefault) : 0;
        double over = RailWidth + s + m + CoreMin + (sideOpen ? SplitterWidth : 0) + (metricsShown ? SplitterWidth : 0) - total;
        if (over > 0 && sideOpen)
        {
            double cut = Math.Min(over, s - SideMin);
            s -= cut;
            over -= cut;
        }
        if (over > 0 && metricsShown) m -= Math.Min(over, m - MetricsMin);
        return (s, m);
    }

    private static double Clamp(double v, double min, double max, double fallback) =>
        double.IsFinite(v) && v > 0 ? Math.Clamp(v, min, max) : fallback;

    /// <summary>
    /// Фаза ядра. Сбой важнее всего, потом голосовой разговор, потом голос вне разговора, потом текстовый чат.
    /// </summary>
    public static CorePhase Phase(bool error, CorePhase voice, bool speaking, ChatActivity chat)
    {
        if (error) return CorePhase.Error;
        if (voice != CorePhase.Idle) return voice;
        if (speaking || chat == ChatActivity.Answering) return CorePhase.Speaking;
        return chat == ChatActivity.Thinking ? CorePhase.Thinking : CorePhase.Idle;
    }

    /// <summary>
    /// Через сколько миллисекунд следующий кадр ядра; 0 — кадры не нужны. Разговор — 30 кадров в секунду,
    /// покой — 10. <paramref name="settled"/> — ядро уже плавно вернулось в покой.
    /// </summary>
    public static int FrameInterval(CorePhase phase, bool settled, bool idleMotion)
    {
        if (phase != CorePhase.Idle || !settled) return 33;
        return idleMotion ? 100 : 0;
    }

    public static string Percent(double? v) => v is double d && double.IsFinite(d) ? $"{Math.Clamp(d, 0, 100):0}%" : "—";

    public static string Degrees(double? v) => v is double d && d > 0 ? $"{d:0}°" : "—";

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>«9,8 из 15,6 ГБ»; пусто, если объём неизвестен.</summary>
    public static string Memory(double? used, double? total) =>
        used is double u && total is double t && t > 0 ? string.Format(Ru, "{0:0.0} из {1:0.0} ГБ", u, t) : "";
}
