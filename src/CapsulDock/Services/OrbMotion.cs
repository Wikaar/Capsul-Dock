using System;

namespace CapsulDock.Services;

/// <summary>
/// Движение шарика по фазе помощника — перенос функции pose из утверждённого макета, без WPF. В макете шаги рассчитаны
/// на 60 кадров в секунду; здесь они пересчитаны на время кадра, поэтому вид не зависит от частоты кадров.
/// Громкость — настоящая: микрофон в «слушаю», голос Капсулки в «говорю».
/// </summary>
public sealed class OrbMotion
{
    /// <summary>Кадр не длиннее этого: после паузы голова не дёргается.</summary>
    public const double MaxStep = 0.1;

    /// <summary>Полоска по верхнему краю: насколько проявилась (0..1).</summary>
    public double Strip { get; private set; }
    /// <summary>Сглаженная громкость 0..1.</summary>
    public double Level { get; private set; }
    /// <summary>Короткая полоска «слушаю» (иначе — длинная «говорю»).</summary>
    public bool Calm { get; private set; }
    /// <summary>«Думаю»: голова темнее, по ней идёт волна света; <see cref="ScanY"/> — где волна сейчас.</summary>
    public double Scan { get; private set; }
    public double ScanY { get; private set; } = -.8;
    /// <summary>«Говорю»: тонкая линия от макушки до шеи за две секунды.</summary>
    public double Talk { get; private set; }
    public double Line { get; private set; }
    public double LineY { get; private set; } = -.6;
    public double Yaw { get; private set; }
    public double Pitch { get; private set; }

    private double _t;

    public void Step(double dt, CorePhase phase, double level)
    {
        if (double.IsNaN(dt) || dt <= 0) return;
        dt = Math.Min(dt, MaxStep);
        _t += dt;
        bool speak = phase == CorePhase.Speaking, listen = phase == CorePhase.Listening, think = phase == CorePhase.Thinking;
        double v = (speak || listen) && !double.IsNaN(level) ? Math.Clamp(level, 0, 1) : 0;
        double Go(double a, double b, double k) => a + (b - a) * (1 - Math.Pow(1 - k, dt * 60));

        Strip = Go(Strip, speak || listen ? 1 : 0, .12);
        Level = Go(Level, v, .28);
        Scan = Go(Scan, think ? 1 : 0, .1);
        ScanY = -.8 + _t * .6 % 1 * 1.6;
        double u = _t * .5 % 1;
        Talk = Go(Talk, speak ? 1 : 0, .1);
        LineY = -.6 + u * .86;
        Line = Talk * Math.Min(1, Math.Min(u * 12, (1 - u) * 10));
        Calm = listen || (!speak && Calm);
        Yaw = Go(Yaw, listen ? 0 : Math.Sin(_t * .45) * .16, .06);
        Pitch = Go(Pitch, think ? .05 : Math.Sin(_t * .6) * .02, .06);
    }

    /// <summary>Половина угла полоски в радианах, от верхней точки в каждую сторону.</summary>
    public double StripHalfAngle => (Calm ? .35 + .45 * Level : 1.25 + .42 * Level) * Strip;

    /// <summary>Полоска, волна и линия погасли — в покое кадры можно рисовать реже.</summary>
    public bool Settled => Strip < .01 && Scan < .01 && Talk < .01;
}
