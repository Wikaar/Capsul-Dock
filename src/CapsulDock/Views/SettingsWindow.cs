using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Настройки дока: размер, увеличение, виджеты, поведение. Применяются сразу.</summary>
public sealed class SettingsWindow : GlassWindow
{
    private DockConfig C => App.Config;

    public SettingsWindow() : base("Настройки Capsul Dock", 480, 780)
    {
        var p = new StackPanel();

        p.Children.Add(Section("Значки"));
        p.Children.Add(SliderRow("Размер", 32, 80, C.IconSize, v => $"{v:0} px", v =>
        {
            C.IconSize = Math.Round(v);
            ApplyDock();
        }));
        p.Children.Add(Check("Увеличение под курсором, как в macOS", C.Magnify, v =>
        {
            C.Magnify = v;
            ApplyDock();
        }));
        p.Children.Add(SliderRow("Сила увеличения", 1.2, 2.2, C.MagnifyScale, v => $"×{v:0.0}", v =>
        {
            C.MagnifyScale = Math.Round(v, 1);
            ApplyDock();
        }));

        p.Children.Add(Section("Виджеты"));
        p.Children.Add(Check("Часы и календарь", C.ShowClock, v => { C.ShowClock = v; ApplyDock(); }));
        p.Children.Add(Check("Погода", C.ShowWeather, v => { C.ShowWeather = v; ApplyDock(); }));
        p.Children.Add(Check("Музыка (что играет сейчас)", C.ShowMusic, v => { C.ShowMusic = v; ApplyDock(); }));
        p.Children.Add(Check("Система: процессор, память, видеокарта", C.ShowSystem, v => { C.ShowSystem = v; ApplyDock(); }));
        p.Children.Add(Section("Погода"));
        p.Children.Add(WeatherPanel.CitySearch());

        p.Children.Add(Section("Виджеты на рабочем столе"));
        p.Children.Add(Hint("Отдельные карточки на рабочем столе: часы, календарь, погода, музыка, система. " +
                            "Лежат под окнами и не пропадают по Win+D."));
        var gallery = new Button
        {
            Content = "Добавить виджет на рабочий стол…",
            Style = (Style)Application.Current.Resources["PillButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
        };
        gallery.Click += (_, _) => App.ShowWidgetGallery();
        p.Children.Add(gallery);

        p.Children.Add(Section("Монитор для дока"));
        string current = App.Dock.Monitor.Device;
        foreach (MonitorInfo m in Monitors.All())
        {
            MonitorInfo target = m;
            var rb = new RadioButton
            {
                Content = m.Title,
                GroupName = "monitor",
                IsChecked = m.Device == current,
                Foreground = (Brush)Application.Current.Resources["TextBrush"],
                Margin = new Thickness(0, 4, 0, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            rb.Checked += (_, _) => App.Dock.MoveToMonitor(target);
            p.Children.Add(rb);
        }
        p.Children.Add(Hint("Док можно и просто перетащить за полку (пустое место между значками) на другой монитор."));

        p.Children.Add(Section("Поведение"));
        p.Children.Add(Check("Не перекрывать окна (развёрнутые окна заканчиваются над доком)", C.ReserveSpace, v =>
        {
            C.ReserveSpace = v;
            C.Save();
            App.Dock.Reposition();
        }));
        p.Children.Add(Check("Скрывать панель задач Windows (автоскрытие)", C.HideTaskbar, v =>
        {
            C.HideTaskbar = v;
            C.Save();
            App.ApplyTaskbar();
            App.Dock.Reposition();
        }));
        p.Children.Add(Check("Прятать док в полноэкранных играх и видео", C.HideInFullscreen, v =>
        {
            C.HideInFullscreen = v;
            C.Save();
        }));
        p.Children.Add(Check("Запускать вместе с Windows", C.AutoStart, v =>
        {
            C.AutoStart = v;
            C.Save();
            AutoStart.Apply(v);
        }));

        p.Children.Add(Section("Подсказки"));
        p.Children.Add(Hint("• Перетащите программу или ярлык из Проводника на док, чтобы закрепить.\n" +
                            "• Значок в доке можно перетащить: вбок — переставить, вверх — убрать.\n" +
                            "• Launchpad: значок в доке, Ctrl+Alt+Пробел или клик по значку в трее. Tab — «Программы» ↔ «Игры».\n" +
                            "• Игры Steam, Epic Games и Battle.net находятся сами: Launchpad → «Игры» → «Добавить».\n" +
                            "• Правый клик по доку — меню, по значку — действия с программой."));

        var version = typeof(App).Assembly.GetName().Version;
        p.Children.Add(Hint($"Capsul Dock {version?.ToString(3)} · github.com/Wikaar/Capsul-Dock"));

        Body.Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static void ApplyDock()
    {
        App.Config.Save();
        App.Dock.Rebuild();
    }

    private static TextBlock Section(string text) => new() { Text = text.ToUpperInvariant(), Style = (Style)Application.Current.Resources["SectionTitle"] };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["Sub"],
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0),
    };

    private static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var c = new CheckBox
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            IsChecked = value,
            Style = (Style)Application.Current.Resources["GlassCheckBox"],
        };
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    private static FrameworkElement SliderRow(string title, double min, double max, double value, Func<double, string> format, Action<double> changed)
    {
        var label = new TextBlock { Text = format(value), Width = 56, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        // док пересобирается, когда ползунок отпущен — иначе он перестраивается десятки раз за движение
        slider.ValueChanged += (_, e) => label.Text = format(e.NewValue);
        slider.PreviewMouseLeftButtonUp += (_, _) => changed(slider.Value);
        slider.LostKeyboardFocus += (_, _) => changed(slider.Value);
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var name = new TextBlock { Text = title, Width = 130, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(name, Dock.Left);
        DockPanel.SetDock(label, Dock.Right);
        row.Children.Add(name);
        row.Children.Add(label);
        row.Children.Add(slider);
        return row;
    }
}
