using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Значок боковой панели окна Капсулы: ключ, название (оно же подсказка), символ и плагин, если это он.</summary>
internal sealed record SideItem(string Key, string Title, string Glyph, PluginInfo? Plugin = null);

/// <summary>Что стоит в боковой панели окна Капсулы и что раскрывается по нажатию.</summary>
internal static class SideItems
{
    private const string PluginPrefix = "plugin:";

    /// <summary>Встроенные панели, за ними — все работающие плагины.</summary>
    public static List<SideItem> All()
    {
        var items = new List<SideItem>
        {
            new("chat", "Чат с помощником", "\uE8BD"),
            new("calendar", "Календарь", "\uE787"),
            new("weather", "Погода", "\uE706"),
            new("music", "Музыка", "\uE8D6"),
            new("claude", "Расход Claude", "\uE9D9"),
        };
        items.AddRange(PluginHost.Plugins.Where(p => p.Running && p.Id != OrbPlugin.PluginId).Select(p => new SideItem(PluginPrefix + p.Id, p.Name, p.Glyph, p)));
        return items;
    }

    public static List<SideItem> Visible() => All().Where(i => !App.Config.CapsulWindow.HiddenItems.Contains(i.Key)).ToList();

    /// <summary>Виджеты, которые можно положить на рабочий стол из этой панели.</summary>
    public static IReadOnlyList<(string Kind, string Title)> DesktopKinds(SideItem item) =>
        item.Plugin is { } plugin ? PluginHost.WidgetsOf(plugin.Id) : new[] { (item.Key, item.Title) };

    /// <summary>Содержимое раскрытой панели (кроме чата — его окно держит само, чтобы не терять черновик).</summary>
    public static FrameworkElement Build(SideItem item) => Scroll(item.Plugin is { } plugin ? PluginContent(plugin) : Fit(WidgetFactory.Build(item.Key)));

    private static ScrollViewer Scroll(FrameworkElement content) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = content,
        Padding = new Thickness(0, 0, 8, 0),
        Focusable = false,
    };

    /// <summary>Виджет шире панели пропорционально ужимается, уже панели — остаётся своего размера.</summary>
    private static FrameworkElement Fit(UIElement widget) => new Viewbox
    {
        Child = widget,
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.DownOnly,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };

    /// <summary>Панель плагина: что умеет, его виджеты, команды кнопками и переход к настройкам.</summary>
    private static FrameworkElement PluginContent(PluginInfo plugin)
    {
        var panel = new StackPanel();
        if (plugin.Description.Length > 0) panel.Children.Add(Note(plugin.Description));

        foreach ((string kind, _) in PluginHost.WidgetsOf(plugin.Id))
        {
            if (PluginHost.CreateWidget(kind) is not { } widget) continue;
            FrameworkElement box = Fit(widget);
            box.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(box);
        }

        IReadOnlyList<(string Phrase, Func<Task<string?>> Run)> commands = PluginHost.QuickCommands(plugin.Id);
        if (commands.Count > 0)
        {
            TextBlock title = LivePanel.Text("Команды", 12, sub: true);
            title.Margin = new Thickness(0, 16, 0, 6);
            panel.Children.Add(title);
            var buttons = new WrapPanel();
            TextBlock answer = Note("");
            answer.Margin = new Thickness(0, 4, 0, 0);
            int last = 0; // долгая прежняя команда не затирает ответ на последнюю
            foreach ((string phrase, Func<Task<string?>> run) in commands)
                buttons.Children.Add(Pill(LivePanel.Capitalize(phrase), async () =>
                {
                    int mine = ++last;
                    answer.Text = "Выполняю…";
                    string text = await RunAsync(plugin, run);
                    if (mine == last) answer.Text = text;
                }));
            panel.Children.Add(buttons);
            panel.Children.Add(answer);
        }

        if (plugin.HasSettings)
        {
            Button settings = Pill("Настройки плагина…", () => CenterWindow.Open("plugins"));
            settings.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(settings);
        }
        return panel;
    }

    private static async Task<string> RunAsync(PluginInfo plugin, Func<Task<string?>> run)
    {
        try
        {
            string? text = await run();
            return string.IsNullOrWhiteSpace(text) ? "Готово." : text;
        }
        catch (Exception ex)
        {
            Log.Error(new InvalidOperationException($"Команда плагина {plugin.Id} упала", ex));
            return "Не получилось: " + ex.Message;
        }
    }

    private static TextBlock Note(string text)
    {
        TextBlock t = LivePanel.Text(text, 12.5, sub: true);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    private static Button Pill(string text, Action click)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.Resources["PillButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 6, 6),
        };
        b.Click += (_, _) => click();
        return b;
    }
}
