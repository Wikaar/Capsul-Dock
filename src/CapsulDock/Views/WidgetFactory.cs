using System.Windows;

namespace CapsulDock.Views;

/// <summary>Все виды виджетов Дока: для рабочего стола и для Капс-экрана.</summary>
public static class WidgetFactory
{
    public static readonly (string Kind, string Title)[] Kinds =
    {
        ("clock", "Часы"),
        ("calendar", "Календарь"),
        ("weather", "Погода"),
        ("music", "Музыка"),
        ("system", "Система"),
        ("claude", "Расход Claude"),
        ("chat", "Чат с Капсулкой"),
    };

    public static UIElement Build(string kind) => kind switch
    {
        "calendar" => new MonthView(),
        "weather" => new WeatherPanel(withSearch: false),
        "music" => new MusicPanel(coverSize: 180),
        "system" => new SystemPanel(withVolume: false),
        "claude" => new ClaudeUsagePanel(),
        "chat" => new ChatPanel(),
        _ => new ClockPanel(),
    };

    /// <summary>Виджет для Капс-экрана: где нужно — компактнее, чем на рабочем столе.</summary>
    public static UIElement BuildCaps(string kind) => kind switch
    {
        "claude" => new ClaudeSummaryPanel(),
        _ => Build(kind),
    };
}
