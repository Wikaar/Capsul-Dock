using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CapsulDock.Plugins;

namespace CapsulDock.Services.EWeLink;

/// <summary>
/// Встроенный плагин «Умный дом eWeLink»: голосом и в чате — «включи свет на кухне», «выключи чайник», «горит ли бра»,
/// «что включено»; для мозга — инструменты smart_home_status и smart_home_control (их видят Gemini Live, Groq, Claude
/// и ChatGPT). Вход и список устройств — «Центр Капсулы» → «Устройства и дом» (и «Плагины» → «Настройки»).
/// </summary>
public sealed class EWeLinkPlugin : ICapsulPlugin, ICapsulPluginSettings, ICapsulPluginIcon
{
    private DispatcherTimer? _timer;

    public string Id => "ewelink";
    public string Glyph => "\uE80F";
    public string Name => "Умный дом eWeLink";
    public string Description => "Устройства eWeLink (Sonoff и др.): включить, выключить, узнать состояние — голосом, в чате и мозгом помощника.";

    private static EWeLinkService Svc => EWeLinkService.Instance;

    /// <summary>Своя страница в «Центре Капсулы» → «Плагины» — та же, что в разделе «Устройства и дом».</summary>
    public FrameworkElement CreateSettingsPage() => new Views.EWeLinkPage();

    public void Start(IPluginHost host)
    {
        host.AddWidget("devices", "Умный дом", () => new Views.EWeLinkDevicesPanel());
        // «включи …» и т. п. — если такого устройства нет, фраза идёт дальше (музыка, программы, мозг)
        host.AddCommand(new[]
        {
            "включи *", "включите *", "вруби *", "зажги *",
            "выключи *", "выключите *", "выруби *", "погаси *", "отключи *",
            "включен ли *", "включена ли *", "включено ли *", "горит ли *", "работает ли *",
        }, ctx => HandleAsync(ctx.Phrase), "Включить, выключить, узнать состояние устройства");

        host.AddCommand(new[]
        {
            "что включено", "что включено дома", "что горит", "умный дом", "мои устройства", "какие устройства",
            "какие устройства включены", "статус умного дома", "что с умным домом",
        }, async _ =>
        {
            if (!Svc.SignedIn) return "Умный дом не подключён, сэр. «Центр Капсулы» → «Устройства и дом».";
            await Svc.RefreshAsync(force: true);
            return Svc.LastError ?? SmartHomeVoice.Summary(Svc.Targets);
        }, "Сводка по устройствам");

        host.AddCommand(new[] { "настрой умный дом", "настройки умного дома", "настрой ewelink", "открой ewelink" }, _ =>
        {
            Application.Current.Dispatcher.BeginInvoke(() => Views.CenterWindow.Open("devices", "ПРИЛОЖЕНИЕ EWELINK"));
            return Task.FromResult<string?>("Открываю настройки умного дома, сэр.");
        });

        host.AddBrainTool("smart_home_status",
            "Устройства умного дома eWeLink (Sonoff и др.): что включено, что не в сети, показания датчиков. " +
            "Вызывай, когда спрашивают про свет, розетки, реле, чайник, обогреватель, датчики температуры и т. п. дома.",
            new Dictionary<string, string> { ["device"] = "Название устройства, как сказал пользователь; пусто — все устройства" },
            async args => await StatusAsync(args.TryGetValue("device", out string? d) ? d : ""));

        host.AddBrainTool("smart_home_control",
            "Включить или выключить устройство умного дома eWeLink (свет, розетку, реле, канал) по названию. " +
            "«весь свет», «все устройства» — сразу несколько. Если ответ спрашивает «какое именно» — переспроси пользователя.",
            new Dictionary<string, string>
            {
                ["device"] = "Название устройства, как сказал пользователь («свет на кухне», «бра», «весь свет»)",
                ["action"] = "on — включить, off — выключить",
            },
            async args =>
            {
                if (!Svc.SignedIn) return "Умный дом eWeLink не подключён: «Центр Капсулы» → «Устройства и дом».";
                if (!Svc.Settings.BrainControl)
                    return "Управление устройствами для мозга выключено в настройках eWeLink. Пользователь может сказать «включи …» напрямую.";
                string device = args.TryGetValue("device", out string? d) ? d : "";
                if (device.Trim().Length == 0) return WikarIsland.Services.ToolOutcomes.Failed + "не указано устройство.";
                string action = (args.TryGetValue("action", out string? a) ? a : "").Trim().ToLowerInvariant();
                bool? on = action switch { "on" or "вкл" or "включить" or "true" => true, "off" or "выкл" or "выключить" or "false" => false, _ => null };
                if (on == null) return WikarIsland.Services.ToolOutcomes.Failed + "action — on или off.";
                return await ControlAsync(device, on.Value, forBrain: true) ?? $"Устройство «{device}» не найдено. Есть: {Names()}.";
            });

        Svc.Changed += RefreshCommands;
        Svc.Added += OnAdded;
        RefreshCommands();

        // список устройств держим свежим — голосу не приходится ждать облако
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _timer.Tick += (_, _) => _ = Svc.RefreshAsync();
        _timer.Start();
        _ = Svc.RefreshAsync(force: true);
        host.Log(Svc.SignedIn ? "запущен, вход: " + Svc.Account : "запущен, вход в eWeLink ещё не выполнен");
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
        Svc.Changed -= RefreshCommands;
        Svc.Added -= OnAdded;
    }

    /// <summary>Голосовая команда. null — не про умный дом (нет такого устройства), пусть разбирается помощник.</summary>
    private static async Task<string?> HandleAsync(string phrase)
    {
        HomeIntent? intent = SmartHomeVoice.Parse(phrase);
        if (intent == null || !Svc.SignedIn) return null;
        if (intent.Action == HomeAction.Status)
        {
            IReadOnlyList<EWeLinkTarget> all = await Svc.TargetsForVoiceAsync();
            HomeMatch m = SmartHomeVoice.Find(all, intent.Target, switchableOnly: false);
            if (m.Ambiguous.Count > 0) return SmartHomeVoice.Which(m.Ambiguous);
            return m.Targets.Count == 0 ? null : string.Join(" ", m.Targets.Select(SmartHomeVoice.State));
        }
        return await ControlAsync(intent.Target, intent.Action == HomeAction.On);
    }

    /// <summary>Включить/выключить по названию. null — ничего похожего нет.</summary>
    private static async Task<string?> ControlAsync(string name, bool on, bool forBrain = false)
    {
        IReadOnlyList<EWeLinkTarget> all = await Svc.TargetsForVoiceAsync();
        HomeMatch m = SmartHomeVoice.Find(all, name, switchableOnly: true);
        if (m.Ambiguous.Count > 0) return SmartHomeVoice.Which(m.Ambiguous);
        if (m.Targets.Count == 0) return null;
        return await SwitchAsync(m.Targets, on, forBrain);
    }

    /// <summary>Переключить и ответить тем, что показывает само устройство, а не тем, что команда ушла.</summary>
    private static async Task<string> SwitchAsync(IReadOnlyList<EWeLinkTarget> targets, bool on, bool forBrain = false)
    {
        (List<EWeLinkTarget> done, List<(EWeLinkTarget t, string error)> failed) = await Svc.SetPowerAsync(targets, on);
        bool sent = done.Count > 0;
        if (Svc.Settings.VerifyAnswer && sent)
        {
            (List<EWeLinkTarget> notApplied, string? error) = await Svc.VerifyAsync(done, on);
            foreach (EWeLinkTarget t in notApplied)
                failed.Add((t, error != null
                    ? "команда отправлена, но подтверждения нет: " + error
                    : $"команда отправлена, но подтверждения нет, eWeLink всё ещё показывает «{(on ? "выключено" : "включено")}»"));
            done = done.Where(t => !notApplied.Any(n => n.DeviceId == t.DeviceId && n.Channel == t.Channel)).ToList();
        }
        string text = SmartHomeVoice.Done(done, on, failed);
        return forBrain && !sent && failed.Count > 0 ? WikarIsland.Services.ToolOutcomes.Failed + text : text;
    }

    // ---------- отдельные команды устройств ----------

    private const string DeviceKey = "Отдельные команды устройств";

    /// <summary>Список устройств изменился — у каждого свои точные фразы (или никаких, если выключено).</summary>
    internal static void RefreshCommands()
    {
        Dictionary<string, DeviceCommand> map = Svc.SignedIn && Svc.Settings.DeviceCommands
            ? DeviceCommands.For(Svc.Targets).GroupBy(c => c.Phrase).ToDictionary(g => g.Key, g => g.First())
            : new Dictionary<string, DeviceCommand>();
        PluginHost.ReplaceCommands("ewelink", DeviceKey, map.Keys.ToArray(), async ctx =>
        {
            if (!map.TryGetValue(ctx.Phrase, out DeviceCommand? c)) return null;
            if (c.Action == HomeAction.Status) return await CheckAsync(c.DeviceId, c.Channel);
            EWeLinkTarget? t = Svc.Targets.FirstOrDefault(x => x.DeviceId == c.DeviceId && x.Channel == c.Channel);
            return t == null ? null : await SwitchAsync(new[] { t }, c.Action == HomeAction.On);
        });
    }

    /// <summary>Спросить у eWeLink состояние одного устройства прямо сейчас.</summary>
    internal static async Task<string> CheckAsync(string id, int? channel)
    {
        await Svc.RefreshAsync(force: true);
        if (Svc.LastError != null) return "Не получилось проверить: " + Svc.LastError;
        EWeLinkTarget? t = Svc.Targets.FirstOrDefault(x => x.DeviceId == id && x.Channel == channel);
        return t == null ? "Этого устройства больше нет в аккаунте eWeLink." : SmartHomeVoice.State(t);
    }

    private static void OnAdded(IReadOnlyList<EWeLinkTarget> added)
    {
        if (!Svc.Settings.DeviceCommands) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!WikarIsland.App.Started) return;
            string name = added[0].Name;
            WikarIsland.App.Pill.ShowNotification(new WikarIsland.Services.NotificationItem
            {
                AppId = "ewelink",
                AppName = "Умный дом",
                Title = added.Count == 1 ? $"Новое устройство: {name}" : $"Новых устройств: {added.Count}",
                Body = added[0].Switchable ? $"Команды: «включи {name}», «выключи {name}», «проверь {name}»" : $"Команда: «проверь {name}»",
                Time = DateTime.Now,
                Click = () => Views.CenterWindow.Open("devices"),
            });
        });
    }

    private static async Task<string> StatusAsync(string device)
    {
        if (!Svc.SignedIn) return "Умный дом eWeLink не подключён: «Центр Капсулы» → «Устройства и дом».";
        await Svc.RefreshAsync();
        if (Svc.LastError != null && Svc.Targets.Count == 0) return Svc.LastError;
        if (string.IsNullOrWhiteSpace(device)) return SmartHomeVoice.Summary(Svc.Targets);
        HomeMatch m = SmartHomeVoice.Find(Svc.Targets, device, switchableOnly: false);
        if (m.Ambiguous.Count > 0) return SmartHomeVoice.Which(m.Ambiguous);
        return m.Targets.Count == 0
            ? $"Устройство «{device}» не найдено. Есть: {Names()}."
            : string.Join(" ", m.Targets.Select(SmartHomeVoice.State));
    }

    private static string Names() =>
        Svc.Targets.Count == 0 ? "ничего (список пуст)" : string.Join(", ", Svc.Targets.Select(t => t.Name).Take(30));
}
