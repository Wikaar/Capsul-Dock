using System;
using System.Collections.Generic;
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

        p.Children.Add(Section("Справа в панели"));
        p.Children.Add(Check("Запущенные программы", C.ShowRunning, v => { C.ShowRunning = v; ApplyDock(); }));
        p.Children.Add(Check("Скрытые значки (трей)", C.ShowTray, v => { C.ShowTray = v; ApplyDock(); }));
        p.Children.Add(Check("Раскладка, сеть и громкость", C.ShowStatus, v => { C.ShowStatus = v; ApplyDock(); }));
        p.Children.Add(Check("Музыка (что играет сейчас)", C.ShowMusic, v => { C.ShowMusic = v; ApplyDock(); }));

        p.Children.Add(Section("Панель на мониторах"));
        List<MonitorInfo> monitors = Monitors.All();
        foreach (MonitorInfo m in monitors)
        {
            string device = m.Device;
            p.Children.Add(Check(m.Title, !C.DisabledMonitors.Contains(device), v => App.SetMonitorEnabled(device, v)));
        }
        p.Children.Add(Hint("Новый монитор подхватывается сам. На отключённом мониторе панели нет; " +
                            "правый клик по панели → «Убрать панель с этого монитора» — то же самое."));

        p.Children.Add(Section("Виджеты на рабочем столе"));
        p.Children.Add(Hint("Часы, календарь, погода, музыка, система — отдельными карточками на рабочем столе. " +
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

        p.Children.Add(Section("Погода"));
        p.Children.Add(WeatherPanel.CitySearch());

        p.Children.Add(Section("Положение панели"));
        p.Children.Add(Check("Панель откреплена — двигать мышью за пустое место между значками", C.DockUnlocked, DockWindow.SetUnlocked));
        var reset = new Button
        {
            Content = "Вернуть все панели вниз по центру",
            Style = (Style)Application.Current.Resources["PillButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        reset.Click += (_, _) =>
        {
            foreach (DockWindow d in App.Docks) d.ResetPlacement();
        };
        p.Children.Add(reset);
        p.Children.Add(Hint("Передвинутая панель не резервирует место у края экрана: окна могут заходить под неё."));

        p.Children.Add(Section("Поведение"));
        p.Children.Add(Check("Прятать панель задач Windows (полностью, пока работает док)", C.HideTaskbar, v =>
        {
            C.HideTaskbar = v;
            C.Save();
            App.ApplyTaskbar();
        }));
        p.Children.Add(Check("Не перекрывать окна (развёрнутые окна заканчиваются над доком)", C.ReserveSpace, v =>
        {
            C.ReserveSpace = v;
            C.Save();
            App.RepositionDocks();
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
                            "• Запущенные программы — справа; правый клик → «Закрепить в панели».\n" +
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
        App.RebuildDocks();
    }

    private static TextBlock Section(string text) => new() { Text = text.ToUpperInvariant(), Style = (Style)Application.Current.Resources["DockSectionTitle"] };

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
