using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Все виды виджетов Дока: для рабочего стола и окна Капсулы (и виджеты DLL-плагинов).</summary>
public static class WidgetFactory
{
    private static readonly (string Kind, string Title)[] BuiltIn =
    {
        ("clock", "Часы"),
        ("calendar", "Календарь"),
        ("weather", "Погода"),
        ("music", "Музыка"),
        ("system", "Система"),
        ("claude", "Расход Claude"),
        ("chat", "Чат с помощником"),
        ("timer", "Таймер и секундомер"),
        ("disks", "Диски и программы"),
        ("notes", "Заметки"),
        ("todo", "Дела"),
        ("steam", "Steam"),
        ("lyrics", "Текст песни"),
        ("discord", "Звонок Discord"),
    };

    /// <summary>Встроенные виджеты и виджеты включённых плагинов (вид «plugin:id:kind»).</summary>
    public static (string Kind, string Title)[] Kinds => BuiltIn.Concat(PluginHost.WidgetKinds).ToArray();

    public static UIElement Build(string kind) => kind switch
    {
        "calendar" => new CalendarWidget(),
        "weather" => new WeatherPanel(withSearch: false),
        "music" => new MusicPanel(coverSize: 180),
        "system" => new SystemPanel(withVolume: false),
        "claude" => new ClaudeUsagePanel(),
        "chat" => new ChatPanel(),
        "timer" => new TimerWidget(),
        "disks" => new DisksWidget(),
        "notes" => new NotesWidget(),
        "todo" => new TodoWidget(),
        "steam" => new SteamWidget(),
        "lyrics" => new LyricsWidget(),
        "discord" => new DiscordCallWidget(),
        _ when kind.StartsWith("plugin:", System.StringComparison.Ordinal) => PluginHost.CreateWidget(kind) ?? Missing(),
        _ => new ClockPanel(),
    };

    /// <summary>Плагин виджета выключен или удалён — карточка остаётся, чтобы её можно было убрать.</summary>
    private static UIElement Missing() => new TextBlock
    {
        Text = "Плагин этого виджета выключен или удалён.\nПравый клик → «Убрать».",
        Width = 220,
        TextWrapping = TextWrapping.Wrap,
        Foreground = (System.Windows.Media.Brush)Application.Current.Resources["SubTextBrush"],
    };
}
