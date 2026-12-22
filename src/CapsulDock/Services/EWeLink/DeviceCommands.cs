using System;
using System.Collections.Generic;
using System.Linq;
using WikarIsland.Services;

namespace CapsulDock.Services.EWeLink;

/// <summary>Отдельная команда одного устройства: точная фраза и что она делает.</summary>
public sealed record DeviceCommand(string Phrase, string DeviceId, int? Channel, HomeAction Action);

/// <summary>
/// Свои команды каждого устройства eWeLink — появляются сами, как только устройство добавлено в аккаунт: «включи чайник»,
/// «выключи чайник», «проверь чайник». Точное название важнее похожего. Чистая логика, проверяется тестами.
/// </summary>
public static class DeviceCommands
{
    /// <summary>Устройства с одинаковыми названиями пропускаются: про них Капсулка переспросит, какое именно.</summary>
    public static List<DeviceCommand> For(IReadOnlyList<EWeLinkTarget> targets)
    {
        var result = new List<DeviceCommand>();
        foreach (IGrouping<string, EWeLinkTarget> same in targets.GroupBy(t => CommandMatcher.Normalize(t.Name.Replace('*', ' '))))
        {
            if (same.Key.Length < 2 || same.Count() > 1) continue;
            EWeLinkTarget t = same.First();
            foreach ((string verb, HomeAction action) in Verbs)
                if (action == HomeAction.Status || t.Switchable)
                    result.Add(new DeviceCommand($"{verb} {same.Key}", t.DeviceId, t.Channel, action));
        }
        return result;
    }

    private static readonly (string, HomeAction)[] Verbs =
    {
        ("включи", HomeAction.On), ("выключи", HomeAction.Off), ("проверь", HomeAction.Status), ("что с", HomeAction.Status),
    };

    /// <summary>Устройства, которых раньше не было. known == null — первый запуск: старые устройства новыми не считаем.</summary>
    public static List<EWeLinkTarget> New(IReadOnlyList<EWeLinkTarget> targets, IReadOnlyCollection<string>? known) =>
        known == null ? new List<EWeLinkTarget>() : targets.Where(t => t.Channel == null && !t.IsGroup && !known.Contains(t.DeviceId)).ToList();

    /// <summary>Чьё состояние после команды не стало таким, как просили (по свежему списку из eWeLink).</summary>
    public static List<EWeLinkTarget> NotApplied(IReadOnlyList<EWeLinkTarget> asked, IReadOnlyList<EWeLinkTarget> fresh, bool on) =>
        asked.Where(a => !a.IsGroup && fresh.FirstOrDefault(f => f.DeviceId == a.DeviceId && f.Channel == a.Channel && !f.IsGroup)?.On != on).ToList();
}
