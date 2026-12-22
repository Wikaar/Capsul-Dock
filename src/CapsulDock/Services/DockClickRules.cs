using System;
using System.Collections.Generic;
using System.Linq;

namespace CapsulDock.Services;

/// <summary>Что сделать по нажатию на значок программы.</summary>
public enum DockClickKind { None, Show, Minimize }

/// <param name="Windows">Окна, с которыми это сделать; последнее из показанных выходит вперёд.</param>
public sealed record DockClickPlan(DockClickKind Kind, IReadOnlyList<IntPtr> Windows);

/// <summary>Окно программы для решения по щелчку.</summary>
public readonly record struct DockClickWindow(IntPtr Handle, bool Minimized);

/// <summary>
/// Щелчок по значку в доке: программа впереди — свернуть, иначе показать.
/// Правила отдельно от окон, чтобы их можно было проверить тестами.
/// </summary>
public static class DockClickRules
{
    /// <param name="windows">Окна программы.</param>
    /// <param name="foreground">Окно, которое было впереди до щелчка по доку.</param>
    /// <param name="minimizeOnClick">Настройка «щелчок сворачивает программу».</param>
    /// <param name="allWindows">Несколько окон: true — сворачивать все сразу, false — переключаться по очереди.</param>
    /// <param name="together">Окна, которые в прошлый раз свернули вместе, — вместе и вернутся.</param>
    public static DockClickPlan Decide(IReadOnlyList<DockClickWindow> windows, IntPtr foreground,
        bool minimizeOnClick, bool allWindows, IReadOnlyCollection<IntPtr>? together = null)
    {
        if (windows.Count == 0) return new DockClickPlan(DockClickKind.None, Array.Empty<IntPtr>());
        int index = -1;
        for (int i = 0; i < windows.Count; i++)
            if (windows[i].Handle == foreground && !windows[i].Minimized) index = i;

        if (index >= 0)
        {
            if (windows.Count > 1 && !(minimizeOnClick && allWindows))
                return Show(windows[(index + 1) % windows.Count].Handle);
            if (!minimizeOnClick) return Show(foreground);
            // окно, которое было впереди, — последним: оно последним и вернётся, то есть снова окажется впереди
            var open = windows.Where(w => !w.Minimized && w.Handle != foreground).Select(w => w.Handle).Append(foreground).ToList();
            return new DockClickPlan(DockClickKind.Minimize, open);
        }

        DockClickWindow visible = windows.FirstOrDefault(w => !w.Minimized);
        if (visible.Handle != IntPtr.Zero) return Show(visible.Handle);
        // всё свёрнуто: вернуть то, что сворачивали вместе
        List<IntPtr> back = together == null ? new() : together.Where(h => windows.Any(w => w.Handle == h)).ToList();
        return back.Count > 0 ? new DockClickPlan(DockClickKind.Show, back) : Show(windows[0].Handle);
    }

    private static DockClickPlan Show(IntPtr h) => new(DockClickKind.Show, new[] { h });
}
