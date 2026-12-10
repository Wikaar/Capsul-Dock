using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Plugins;

namespace HelloPlugin;

/// <summary>
/// Пример плагина: «сколько дней до Нового года», «подбрось монетку», виджет «Время в мире»
/// и инструмент мозга world_time («сколько сейчас времени в Токио»).
/// </summary>
public sealed class HelloPlugin : ICapsulPlugin
{
    private static readonly (string City, string Zone)[] Cities =
    {
        ("Шверин", "W. Europe Standard Time"),
        ("Москва", "Russian Standard Time"),
        ("Нью-Йорк", "Eastern Standard Time"),
        ("Токио", "Tokyo Standard Time"),
    };

    private readonly Random _random = new();
    private IPluginHost? _host;

    public string Id => "hello-example";
    public string Name => "Пример плагина";
    public string Description => "Дни до Нового года, монетка, виджет «Время в мире» и время в любом городе для мозга.";

    public void Start(IPluginHost host)
    {
        _host = host;

        host.AddCommand(new[] { "сколько дней до нового года", "когда новый год" }, _ =>
        {
            DateTime ny = new(DateTime.Today.Year + 1, 1, 1);
            int days = (ny - DateTime.Today).Days;
            return Task.FromResult<string?>($"До Нового года {days} {Days(days)}.");
        }, "Сколько дней до Нового года");

        host.AddCommand(new[] { "подбрось монетку", "орёл или решка" }, _ =>
            Task.FromResult<string?>(_random.Next(2) == 0 ? "Орёл." : "Решка."));

        host.AddWidget("world-clock", "Время в мире", WorldClock);

        host.AddBrainTool("world_time", "Сколько сейчас времени в городе мира (по-английски названию часового пояса Windows или городу).",
            new Dictionary<string, string> { ["city"] = "Город по-русски: Токио, Нью-Йорк, Москва…" },
            args =>
            {
                string city = args.TryGetValue("city", out string? c) ? c : "";
                foreach ((string name, string zone) in Cities)
                    if (name.Equals(city.Trim(), StringComparison.OrdinalIgnoreCase))
                        return Task.FromResult($"В городе {name} сейчас {Now(zone):HH:mm}");
                return Task.FromResult("Этого города в примере нет — только " + string.Join(", ", Array.ConvertAll(Cities, x => x.City)));
            });

        host.Log("запущен");
    }

    public void Stop() => _host?.Log("остановлен");

    private static string Days(int n) => (n % 10 == 1 && n % 100 != 11) ? "день" : (n % 10 is >= 2 and <= 4 && (n % 100 < 10 || n % 100 >= 20)) ? "дня" : "дней";

    private static DateTime Now(string zone) =>
        TimeZoneInfo.ConvertTime(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone));

    /// <summary>Виджет: каждая строка — город и время, обновляется раз в 10 секунд.</summary>
    private static FrameworkElement WorldClock()
    {
        var panel = new StackPanel { Width = 220 };
        var rows = new List<(TextBlock time, string zone)>();
        foreach ((string city, string zone) in Cities)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var time = new TextBlock { FontSize = 16, Foreground = Brushes.White };
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(time);
            row.Children.Add(new TextBlock { Text = city, FontSize = 14, Foreground = new SolidColorBrush(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF)) });
            panel.Children.Add(row);
            rows.Add((time, zone));
        }
        void Tick()
        {
            foreach ((TextBlock time, string zone) in rows) time.Text = Now(zone).ToString("HH:mm");
        }
        Tick();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += (_, _) => Tick();
        panel.Loaded += (_, _) => timer.Start();
        panel.Unloaded += (_, _) => timer.Stop();
        return panel;
    }
}
