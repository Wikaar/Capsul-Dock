using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace WikarIsland.Services;

/// <summary>Инструменты, которые после действия смотрят, что получилось на самом деле, и отвечают этим, а не «готово».</summary>
public sealed partial class AssistantService
{
    /// <summary>Подождать, пока условие выполнится (проверка раз в 200 мс). false — не дождались.</summary>
    private static async Task<bool> WaitUntilAsync(Func<bool> ok, int milliseconds)
    {
        for (int waited = 0; ; waited += 200)
        {
            if (ok()) return true;
            if (waited >= milliseconds) return false;
            await Task.Delay(200);
        }
    }

    /// <summary>Закрыть программу и убедиться, что её окна исчезли.</summary>
    internal static async Task<string> CloseAppToolAsync(string name, bool force)
    {
        if (name.Trim().Length == 0) return ToolOutcomes.Failed + "не указано, что закрыть.";
        List<OpenWindow> found = WindowControl.Find(NameVariants(name), out string shown);
        if (found.Count == 0) return $"{ToolOutcomes.Failed}«{name}» не открыто.";
        WindowControl.Close(found, force);
        return await WaitUntilAsync(() => !WindowControl.AnyVisible(found), 5000)
            ? $"Закрыто: {shown}"
            : $"{ToolOutcomes.Failed}{shown} ещё открыт — возможно, спрашивает о сохранении." + (force ? "" : " Можно закрыть принудительно (force=true), но несохранённое пропадёт.");
    }

    private static async Task<string> WindowToolAsync(JsonObject args)
    {
        string action = Arg(args, "action"), name = Arg(args, "name");
        switch (action)
        {
            case "minimize_all": return $"Свёрнуто окон: {WindowControl.MinimizeAll()}";
            case "restore_all": return $"Возвращено окон: {WindowControl.RestoreAll()}";
            case "minimize" or "restore": break;
            default: return ToolOutcomes.Failed + $"действие «{action}» неизвестно.";
        }
        if (name.Length == 0)
        {
            if (action == "restore") return ToolOutcomes.Failed + "не указано, какое окно развернуть.";
            return WindowControl.MinimizeForeground() ? "Активное окно свёрнуто" : ToolOutcomes.Failed + "нет активного окна, которое можно свернуть.";
        }
        List<OpenWindow> found = WindowControl.Find(NameVariants(name), out string shown);
        if (found.Count == 0) return $"{ToolOutcomes.Failed}«{name}» не открыто.";
        bool minimize = action == "minimize";
        if (minimize) WindowControl.Minimize(found);
        else WindowControl.Restore(found);
        return await WaitUntilAsync(() => found.All(w => WindowControl.IsMinimized(w) == minimize), 1500)
            ? $"{(minimize ? "Свёрнуто" : "Развёрнуто")}: {shown}"
            : $"{ToolOutcomes.Failed}окно {shown} не послушалось (программа могла быть запущена от администратора).";
    }

    /// <summary>Пауза, дальше, назад — и что после этого показывает медиапульт Windows.</summary>
    private static async Task<string> MediaToolAsync(string action)
    {
        MediaInfo? before = App.Media.Current;
        if (before == null) return ToolOutcomes.Failed + "сейчас ничего не играет. Включить музыку — play_music или radio.";
        switch (action)
        {
            case "next" or "previous":
                if (action == "next") App.Media.Next();
                else App.Media.Previous();
                return await WaitUntilAsync(() => App.Media.Current is { } now && (now.Title != before.Title || now.Artist != before.Artist), 4000)
                    ? "Теперь: " + Track()
                    : $"{ToolOutcomes.Unconfirmed}: плеер показывает тот же трек, {Track()}";
            case "pause" or "play":
                bool play = action == "play";
                if (before.IsPlaying != play) App.Media.PlayPause();
                return await WaitUntilAsync(() => App.Media.Current?.IsPlaying == play || (!play && App.Media.Current == null), 3000)
                    ? (play ? "Играет: " : "На паузе: ") + Track()
                    : ToolOutcomes.Failed + (play ? "плеер не начал играть." : "плеер продолжает играть.");
            default:
                return ToolOutcomes.Failed + $"действие «{action}» неизвестно.";
        }

        static string Track() => App.Media.Current is { } m ? m.Title + (m.Artist.Length > 0 ? " — " + m.Artist : "") : "ничего";
    }

    private static async Task<string> ScreenshotToolAsync(bool full)
    {
        if (!full)
        {
            App.Panel.Screenshot(full: false);
            return "Открыто выделение области: снимок сделает пользователь.";
        }
        string? path = await App.Panel.FullScreenshotAsync();
        return path == null ? ToolOutcomes.Failed + "скриншот не сохранился." : "Скриншот сохранён: " + System.IO.Path.GetFileName(path);
    }

    private static async Task<string> TasksToolAsync()
    {
        GoogleService g = App.Google;
        if (!g.IsSignedIn) return ToolOutcomes.Failed + (g.SignInExpired ? GoogleRules.Expired : "Google Задачи не подключены.");
        if (g.LastError != null || (DateTime.Now - g.LastUpdate).TotalMinutes > 2) await g.RefreshAsync();
        if (g.LastError != null) return ToolOutcomes.Failed + g.LastError;
        return g.Tasks.Count == 0 ? "Задач нет" : string.Join("; ", g.Tasks.Take(15).Select(x => x.Title + (x.Due is DateTime dd ? $" (срок {dd:dd.MM})" : "")));
    }
}
