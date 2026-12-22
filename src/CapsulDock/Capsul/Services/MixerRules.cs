using System;
using System.Collections.Generic;
using System.Linq;

namespace WikarIsland.Services;

/// <summary>Откуда сейчас идёт музыка: свой проигрыватель, встроенный браузер или другая программа.</summary>
public enum MusicSource { Other, Own, Web }

/// <summary>Дорожка нашей программы в микшере громкости.</summary>
public sealed record MixerTrack(string Instance, string Identifier, string Label, bool Active);

/// <summary>Громкость, о которой попросили раньше, чем музыка появилась в микшере.</summary>
public sealed record PendingVolume(float? Level, float? Delta, bool? Mute);

/// <summary>Правила микшера без Windows: какая дорожка — музыка и что делать с громкостью, пока дорожки ещё нет.</summary>
public static class MixerRules
{
    /// <summary>Подпись музыки (Яндекс Музыка, радио, YouTube Music) в микшере громкости Windows.</summary>
    public const string MusicLabel = "Музыка";

    /// <summary>Подпись дорожки голоса.</summary>
    public const string VoiceLabel = "Капсуль — голос";

    public static MusicSource SourceOf(string? provider) => provider switch
    {
        "yandex" or "radio" => MusicSource.Own,
        "youtube" => MusicSource.Web,
        _ => MusicSource.Other,
    };

    /// <summary>
    /// Общая дорожка программы: сюда попадает всё, что играют без своего номера сеанса, — голос Капсулки и сигналы.
    /// У проигрывателя музыки номер свой.
    /// </summary>
    public static bool IsDefault(string identifier) =>
        identifier.Contains("%b{00000000-0000-0000-0000-000000000000}", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Дорожка только что заигравшей музыки. Обычно она одна такая; если подходят несколько, берём ту,
    /// которой до включения не было. Не уверены — null: тогда её через несколько секунд узнаем по звуку.
    /// </summary>
    public static MixerTrack? FindMusic(IReadOnlyCollection<MixerTrack> own, ICollection<string> before)
    {
        List<MixerTrack> fit = own.Where(t => t.Active && t.Label.Length == 0 && !IsDefault(t.Identifier)).ToList();
        if (fit.Count > 1) fit = fit.Where(t => !before.Contains(t.Instance)).ToList();
        return fit.Count == 1 ? fit[0] : null;
    }

    /// <summary>Попросили ещё раз, пока музыка не заиграла: новое точное значение важнее, шаги складываются.</summary>
    public static PendingVolume Merge(PendingVolume? old, float? level, float? delta, bool? mute)
    {
        mute ??= old?.Mute;
        if (level is { } l) return new PendingVolume(Math.Clamp(l, 0f, 1f), null, mute);
        if (delta is not { } d) return new PendingVolume(old?.Level, old?.Delta, mute);
        if (old?.Level is { } was) return new PendingVolume(Math.Clamp(was + d, 0f, 1f), null, mute);
        return new PendingVolume(null, (old?.Delta ?? 0) + d, mute);
    }

    /// <summary>Ответ, пока музыки в микшере ещё нет.</summary>
    public static string Describe(PendingVolume p) =>
        p.Mute == true ? "Музыка: заиграет без звука."
        : p.Level is { } l ? $"Музыка: заиграет с громкостью {Math.Round(l * 100)}%."
        : p.Delta is { } d ? $"Музыка: сделаю {(d < 0 ? "тише" : "громче")}, как только заиграет."
        : "Музыка: заиграет со звуком.";
}
