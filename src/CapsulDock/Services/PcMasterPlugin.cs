using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CapsulDock.Plugins;
using CapsulDock.Views;
using WikarIsland.Services;

namespace CapsulDock.Services;

/// <summary>Настройки «Мастера по ПК».</summary>
public sealed class PcMasterConfig
{
    /// <summary>Предупреждать о долгом перегреве.</summary>
    public bool WarnHeat { get; set; } = true;
    public double CpuLimit { get; set; } = 90;
    public double GpuLimit { get; set; } = 87;
    /// <summary>Предупреждать, что кончается место на диске.</summary>
    public bool WarnSpace { get; set; } = true;
    public double SpaceLimitGb { get; set; } = 15;
    /// <summary>Говорить предупреждения голосом (иначе только карточка).</summary>
    public bool Speak { get; set; } = true;
    /// <summary>О каком диске когда уже сказали — чтобы не повторять после перезапуска.</summary>
    public Dictionary<string, DateTime> SpaceWarned { get; set; } = new();
}

/// <summary>
/// Встроенный плагин «Мастер по ПК»: «почему тормозит?» — причина простыми словами, «сколько места на диске»,
/// предупреждения о перегреве и нехватке места. Программу закрывает только после «да». По умолчанию выключен.
/// </summary>
public sealed class PcMasterPlugin : ICapsulPlugin, ICapsulPluginSettings, ICapsulPluginIcon, IOptInPlugin
{
    private const string Holder = "pc-master";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SpaceEvery = TimeSpan.FromMinutes(10);

    private readonly HeatWatch _cpuHeat = new(), _gpuHeat = new();
    private IPluginHost? _host;
    private Timer? _timer;
    private int _busy;
    private bool _sensors;
    private DateTime _spaceAt = DateTime.MinValue;

    public string Id => "dock-pc-master";
    public string Name => "Мастер по ПК";
    public string Description => "Объясняет, почему тормозит компьютер, говорит, сколько места на дисках, и предупреждает о перегреве.";
    public string Glyph => "\uE90F";

    private static PcMasterConfig Cfg => App.Config.PcMaster;

    public void Start(IPluginHost host)
    {
        _host = host;
        host.AddCommand(new[]
        {
            "почему тормозит", "почему тормозит компьютер", "почему компьютер тормозит", "почему тормозит комп", "почему комп тормозит",
            "почему все тормозит", "почему так тормозит", "почему все так медленно", "компьютер тормозит", "комп тормозит", "все тормозит",
            "что тормозит", "что тормозит компьютер", "что грузит компьютер", "что грузит процессор", "что нагружает компьютер",
            "что нагружает процессор", "почему шумит компьютер", "почему греется компьютер", "проверь компьютер", "диагностика компьютера",
        }, _ => AnswerAsync(), "Почему тормозит компьютер");

        host.AddCommand(new[]
        {
            "сколько места на диске", "сколько места на дисках", "сколько свободного места", "сколько места осталось",
            "сколько свободно на диске", "место на диске", "сколько места на диске *", "сколько свободного места на диске *",
        }, c =>
        {
            string? letter = c.Text.Length > 0 ? PcDoctor.DriveLetter(c.Text) : null;
            // «сколько места на диске занимает стим» — не к нам
            return Task.FromResult<string?>(c.Text.Length > 0 && letter == null ? null : PcDoctor.Disks(PcProbe.Drives(), letter));
        }, "Сколько места на дисках");

        host.AddBrainTool("pc_diagnose",
            "Почему компьютер тормозит, шумит или греется: измеряет две секунды и возвращает причины, показания, самые тяжёлые программы " +
            "и место на дисках. Перескажи главное коротко. Ничего не закрывает; закрывать программу предлагай, но только с согласия пользователя.",
            new Dictionary<string, string>(),
            async _ =>
            {
                PcFacts f = await Task.Run(PcProbe.MeasureAsync);
                return PcDoctor.Report(f, PcDoctor.Diagnose(f, Cfg.CpuLimit, Cfg.GpuLimit));
            });

        _timer = new Timer(_ => Tick(), null, Every, Every);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        ReleaseSensors();
    }

    // ---------- «почему тормозит?» ----------

    private static async Task<string?> AnswerAsync()
    {
        PcFacts facts = await Task.Run(PcProbe.MeasureAsync);
        List<PcFinding> found = PcDoctor.Diagnose(facts, Cfg.CpuLimit, Cfg.GpuLimit);
        Log.Write("мастер по ПК: " + PcDoctor.Report(facts, found));
        string answer = PcDoctor.Speak(facts, found);
        // предлагаем закрыть только то, о чём сейчас сказали вслух
        foreach (PcFinding cause in found.Take(2).Where(x => x.Process.Length > 0))
            if (ClosePlan(cause.Process) is { } plan)
            {
                WikarIsland.App.Assistant.OfferPlan(plan);
                return answer + " " + plan.Question;
            }
        return answer;
    }

    /// <summary>Закрыть программу с окнами. Игру, Проводник и процессы без окон не предлагаем.</summary>
    private static ProcessCleanup.Plan? ClosePlan(string process)
    {
        if (!WikarIsland.App.Started || PcDoctor.SystemName(process) != null) return null;
        ProcessCleanup.AppUsage? app = ProcessCleanup.Apps(withMemory: false)
            .FirstOrDefault(a => a.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase));
        return app == null || app.IsGame || app.Windows.Count == 0
            ? null
            : new ProcessCleanup.Plan($"Закрыть {app.Shown}?", app.Windows, $"Закрываю {app.Shown}. Если есть несохранённое, программа спросит.");
    }

    // ---------- предупреждения ----------

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (!WikarIsland.App.Started)
            {
                _sensors = false; // ядро остановлено вместе с датчиками
                return;
            }
            CheckHeat();
            if (Cfg.WarnSpace && DateTime.Now - _spaceAt >= SpaceEvery) CheckSpace();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void CheckHeat()
    {
        if (!Cfg.WarnHeat || _timer == null)
        {
            ReleaseSensors();
            return;
        }
        if (!_sensors)
        {
            // показания прошлого опроса могли устареть — смотрим со следующего раза
            _sensors = true;
            WikarIsland.App.SystemMonitor.Start(Holder, 20000);
            return;
        }
        if (WikarIsland.App.SystemMonitor.Current is not { } s) return;
        DateTime now = DateTime.Now;
        if (_cpuHeat.Feed(now, s.Cpu?.Temperature, Cfg.CpuLimit)) _ = WarnHeatAsync("Процессор", s.Cpu!.Temperature!.Value, blame: true);
        if (_gpuHeat.Feed(now, s.Gpu?.Temperature, Cfg.GpuLimit)) _ = WarnHeatAsync("Видеокарта", s.Gpu!.Temperature!.Value, blame: false);
    }

    private async Task WarnHeatAsync(string what, double celsius, bool blame)
    {
        try
        {
            string who = "";
            if (blame && (await PcProbe.MeasureAsync()).Apps.OrderByDescending(a => a.Cpu).FirstOrDefault(a => a.Cpu >= 10) is { } top)
                who = $" Сильнее всего нагружает {top.Name}.";
            Warn(what + " перегревается", $"{what} уже больше двух минут горячее нормы: {PcDoctor.Degrees(celsius)}.{who}", minutes: 10);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    private void CheckSpace()
    {
        _spaceAt = DateTime.Now;
        List<DriveSpace> due = LowSpace.Due(PcProbe.Drives(), Cfg.SpaceWarned, Cfg.SpaceLimitGb, DateTime.Now);
        if (due.Count == 0) return;
        App.Config.Save();
        Warn("Кончается место", PcDoctor.Disks(due), minutes: 60);
    }

    private void Warn(string title, string text, int minutes)
    {
        Log.Write($"мастер по ПК: {title}. {text}");
        _host?.Notify(title, text);
        if (Cfg.Speak) WikarIsland.App.Watch.Announce("Сэр, " + char.ToLowerInvariant(text[0]) + text[1..], minutes);
    }

    private void ReleaseSensors()
    {
        if (!_sensors) return;
        _sensors = false;
        if (WikarIsland.App.Started) WikarIsland.App.SystemMonitor.Stop(Holder);
    }

    // ---------- настройки ----------

    public FrameworkElement CreateSettingsPage()
    {
        var page = new StackPanel();
        var b = new Blocks(page);
        b.Section("Перегрев");
        b.Add(UI.Check("Предупреждать, если процессор или видеокарта долго горячее нормы", Cfg.WarnHeat, v => Save(() => Cfg.WarnHeat = v)));
        b.Add(UI.Row("Процессор, от", Limits(new[] { 85, 90, 95 }, Cfg.CpuLimit, "°", v => Cfg.CpuLimit = v), null));
        b.Add(UI.Row("Видеокарта, от", Limits(new[] { 80, 87, 92 }, Cfg.GpuLimit, "°", v => Cfg.GpuLimit = v), null));
        b.Add(UI.Hint("Короткие скачки не считаются: нужно больше двух минут. Температуру процессора Док видит, только если включён помощник датчиков и установлен драйвер PawnIO."));
        b.Section("Место на дисках");
        b.Add(UI.Check("Предупреждать, когда место кончается", Cfg.WarnSpace, v => Save(() => Cfg.WarnSpace = v)));
        b.Add(UI.Row("Осталось меньше", Limits(new[] { 5, 15, 30, 50 }, Cfg.SpaceLimitGb, " ГБ", v => Cfg.SpaceLimitGb = v), null));
        b.Section("Как предупреждать");
        b.Add(UI.Check("Говорить голосом", Cfg.Speak, v => Save(() => Cfg.Speak = v)));
        b.Add(UI.Hint("Карточка появляется всегда. Голосом — не в полноэкранной игре и не в «Не беспокоить»."));
        b.Add(UI.Hint("Спросите: «почему тормозит?» или «сколько места на диске?»."));
        return page;
    }

    private static FrameworkElement Limits(int[] values, double current, string unit, Action<double> set) =>
        UI.Choice(values.Select(v => (v.ToString(), v + unit)).ToArray(), ((int)current).ToString(), v => Save(() => set(int.Parse(v))));

    private static void Save(Action change)
    {
        change();
        App.Config.Save();
    }
}
