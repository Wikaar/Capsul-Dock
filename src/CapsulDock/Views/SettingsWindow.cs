using System;
using System.Collections.Generic;
using System.Linq;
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

        p.Children.Add(Section("Расход Claude API"));
        p.Children.Add(Hint("Расход — виджетом на рабочем столе: «Виджеты на рабочий стол…» → «Расход Claude»."));
        p.Children.Add(ClaudeSettings());

        p.Children.Add(Section("Панель на мониторах"));
        List<MonitorInfo> monitors = Monitors.All();
        foreach (MonitorInfo m in monitors)
        {
            string device = m.Device;
            p.Children.Add(Check(m.Title, !C.DisabledMonitors.Contains(device), v => App.SetMonitorEnabled(device, v)));
        }
        p.Children.Add(Hint("Новый монитор подхватывается сам. На отключённом мониторе панели нет; " +
                            "правый клик по панели → «Убрать панель с этого монитора» — то же самое."));

        p.Children.Add(Section("Капс-экран"));
        p.Children.Add(CapsScreenSettings(monitors));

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

        p.Children.Add(Section("Датчик температуры процессора"));
        p.Children.Add(SensorSettings());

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

    /// <summary>Пополнение, порог голосового предупреждения, Admin-ключ для сверки.</summary>
    private static FrameworkElement ClaudeSettings()
    {
        var box = new StackPanel();
        var status = Hint("");

        TextBox Field(string value) => new()
        {
            Text = value, Width = 120, HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["GlassTextBox"],
        };
        static bool Money(string text, out double v) =>
            double.TryParse(text.Replace(',', '.').Replace("$", "").Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 0;

        var topUp = Field(App.Config.ClaudeTopUp > 0 ? App.Config.ClaudeTopUp.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "");
        var saveTopUp = ActionButton("Пополнил — считать заново");
        saveTopUp.Click += (_, _) =>
        {
            if (!Money(topUp.Text, out double v)) { status.Text = "Сумма — число, например 10 или 10.50."; return; }
            ClaudeUsage.SetTopUp(v);
            status.Text = v > 0 ? $"Остаток считаю от ${v:0.00} с этой минуты." : "Остаток не считаю.";
        };
        box.Children.Add(Row("Сумма пополнения, $", topUp, saveTopUp));

        var warn = Field(App.Config.ClaudeWarnBelow.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        var saveWarn = ActionButton("Сохранить");
        saveWarn.Click += (_, _) =>
        {
            if (!Money(warn.Text, out double v)) { status.Text = "Порог — число, например 1."; return; }
            App.Config.ClaudeWarnBelow = v;
            App.Config.Save();
            ClaudeUsage.ThresholdChanged();
            status.Text = $"Капсула скажет, когда останется меньше ${v:0.00}.";
        };
        box.Children.Add(Row("Предупредить ниже, $", warn, saveWarn));

        box.Children.Add(Hint("Остаток — оценка: сумма пополнения минус расход, посчитанный Доком по ценам моделей. " +
                              "Расход с других программ и с этого же ключа вне Дока сюда не попадает."));

        var admin = new PasswordBox
        {
            Password = App.Config.ClaudeAdminKey, Width = 220, HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 4, 6, 4),
        };
        var keyName = Field(App.Config.ClaudeKeyName);
        var saveAdmin = ActionButton("Сохранить и сверить");
        saveAdmin.Click += async (_, _) =>
        {
            App.Config.ClaudeAdminKey = admin.Password;
            App.Config.ClaudeKeyName = keyName.Text.Trim().Length > 0 ? keyName.Text.Trim() : "Capsul";
            App.Config.Save();
            status.Text = "Сверяю…";
            status.Text = await ClaudeUsage.SyncAsync();
        };
        box.Children.Add(Row("Admin-ключ (необяз.)", admin, null));
        box.Children.Add(Row("Имя ключа Капсулы", keyName, saveAdmin));
        box.Children.Add(Hint("Admin-ключ (sk-ant-admin01-…) создаётся в консоли Anthropic → Admin keys. Раз в день Док берёт " +
                              "из отчёта Anthropic расход ключа с этим именем за месяц и поправляет свой счёт. Без него всё считается локально."));

        var reset = ActionButton("Обнулить счётчики токенов");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 8, 0, 0);
        reset.Click += (_, _) =>
        {
            ClaudeUsage.ResetCounters();
            status.Text = "Счётчики за день, месяц и всего обнулены (остаток не тронут).";
        };
        box.Children.Add(reset);
        box.Children.Add(status);
        return box;
    }

    /// <summary>
    /// Помощник CapsulSensors: температуру Ryzen видно только с правами администратора и драйвером PawnIO,
    /// а сам Док от администратора запускать нельзя (перестанет работать перетаскивание файлов из Проводника).
    /// </summary>
    private static FrameworkElement SensorSettings()
    {
        var box = new StackPanel();
        box.Children.Add(Hint("Отдельный маленький помощник с правами администратора: только читает датчики (температура, частота, мощность) " +
                              "и отдаёт их Доку. Сам Док остаётся обычным. Включается один раз — Windows спросит разрешение."));
        var status = new TextBlock { Style = (Style)Application.Current.Resources["Sub"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var enable = new Button { Content = "Включить датчик (нужны права администратора)", Style = (Style)Application.Current.Resources["PillButton"], Margin = new Thickness(0, 0, 6, 6) };
        var disable = new Button { Content = "Выключить и удалить задачу", Style = (Style)Application.Current.Resources["PillButton"], Margin = new Thickness(0, 0, 6, 6) };
        var pawn = new Button { Content = "Скачать драйвер PawnIO", Style = (Style)Application.Current.Resources["PillButton"], Margin = new Thickness(0, 0, 6, 6) };
        buttons.Children.Add(enable);
        buttons.Children.Add(disable);
        buttons.Children.Add(pawn);
        box.Children.Add(buttons);
        box.Children.Add(status);

        async void Refresh(string? note = null)
        {
            status.Text = "Проверяю…";
            bool installed = await System.Threading.Tasks.Task.Run(SensorBridge.Installed);
            await System.Threading.Tasks.Task.Run(() => SensorBridge.Read()); // свежие показания
            enable.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            disable.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
            pawn.Visibility = !installed || SensorBridge.NoDriver ? Visibility.Visible : Visibility.Collapsed;
            string state = !installed ? "Выключен."
                : !SensorBridge.Running ? "Включён, но помощник сейчас не отвечает — запустится с Доком или при следующем входе в Windows."
                : SensorBridge.NoDriver ? "Работает, но температуры процессора нет: установите драйвер PawnIO и перезагрузите компьютер."
                : "Работает: температура процессора — в виджете «Система» и в голосовом «состояние системы».";
            status.Text = (note != null ? note + " " : "") + state;
        }

        enable.Click += async (_, _) =>
        {
            enable.IsEnabled = false;
            status.Text = "Жду разрешения Windows…";
            string err = "";
            bool ok = await System.Threading.Tasks.Task.Run(() => SensorBridge.Install(out err));
            if (ok) await System.Threading.Tasks.Task.Delay(2500); // помощнику нужно открыть датчики
            enable.IsEnabled = true;
            Refresh(ok ? null : "Не включился: " + err);
        };
        disable.Click += async (_, _) =>
        {
            disable.IsEnabled = false;
            string err = "";
            bool ok = await System.Threading.Tasks.Task.Run(() => SensorBridge.Uninstall(out err));
            disable.IsEnabled = true;
            Refresh(ok ? "Удалён." : "Не удалось: " + err);
        };
        pawn.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SensorBridge.PawnIoUrl) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex); }
        };
        box.Loaded += (_, _) => Refresh();
        return box;
    }

    private static Button ActionButton(string text) => new()
    {
        Content = text,
        Style = (Style)Application.Current.Resources["PillButton"],
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static FrameworkElement Row(string title, FrameworkElement field, FrameworkElement? action)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var name = new TextBlock { Text = title, Width = 150, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        if (action != null)
        {
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
        }
        field.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(field);
        row.LastChildFill = false;
        DockPanel.SetDock(field, Dock.Left);
        return row;
    }

    private static void ApplyDock()
    {
        App.Config.Save();
        App.RebuildDocks();
    }

    /// <summary>Капс-экран: включить и выбрать монитор (один).</summary>
    private FrameworkElement CapsScreenSettings(List<MonitorInfo> monitors)
    {
        CapsScreenConfig cfg = C.CapsScreen;
        var box = new StackPanel();
        box.Children.Add(Hint("Один монитор целиком отдаётся Капсулю: оформление, ядро по центру и виджеты, расставленные как удобно. " +
                              "Экран лежит под всеми окнами; правый клик по пустому месту — добавить виджет."));
        var choices = new List<(CheckBox Box, string Device)>();
        var monitorsPanel = new StackPanel { Margin = new Thickness(22, 4, 0, 0) };
        void Refresh()
        {
            foreach (var (b, d) in choices) b.IsChecked = d == cfg.Device;
            monitorsPanel.IsEnabled = cfg.Enabled;
        }
        box.Children.Add(Check("Включить Капс-экран", cfg.Enabled, v =>
        {
            cfg.Enabled = v;
            // монитор не выбран — берём неосновной (рабочим обычно остаётся основной)
            if (v && (cfg.Device == null || monitors.All(m => m.Device != cfg.Device)))
            {
                MonitorInfo? pick = monitors.FirstOrDefault(m => !m.Primary) ?? monitors.FirstOrDefault();
                cfg.Device = pick?.Device;
                cfg.DeviceId = pick?.Id;
            }
            App.Config.Save();
            Refresh();
            CapsScreenWindow.Apply();
        }));
        foreach (MonitorInfo m in monitors)
        {
            string device = m.Device;
            CheckBox c = Check(m.Title, device == cfg.Device, v =>
            {
                if (!v)
                {
                    Refresh(); // снять выбор нельзя — выберите другой монитор
                    return;
                }
                if (cfg.Device == device) return;
                cfg.Device = device;
                cfg.DeviceId = m.Id;
                App.Config.Save();
                Refresh();
                CapsScreenWindow.Apply();
            });
            choices.Add((c, device));
            monitorsPanel.Children.Add(c);
        }
        box.Children.Add(monitorsPanel);

        // оформление: киберпанк (видео-ядро, неон в цвет состояния) или прежний космос
        box.Children.Add(Hint("Оформление:"));
        var styles = new List<(CheckBox Box, string Style)>();
        void RefreshStyle()
        {
            bool cyber = CapsHudLook.IsCyber(cfg.Style);
            foreach (var (b, st) in styles) b.IsChecked = (st == CapsHudLook.StyleCyber) == cyber;
        }
        foreach ((string st, string title) in new[]
                 {
                     (CapsHudLook.StyleCyber, "Киберпанк — неоновый город, видео-ядро на стойке, цвет меняется: ожидание, слушаю, говорю"),
                     (CapsHudLook.StyleSpace, "Космос — звёзды, планета и нарисованное ядро"),
                 })
        {
            string style = st;
            CheckBox c = Check(title, false, v =>
            {
                bool was = CapsHudLook.IsCyber(cfg.Style);
                bool now = style == CapsHudLook.StyleCyber;
                if (!v || was == now)
                {
                    RefreshStyle(); // снять выбор нельзя — выберите другое оформление
                    return;
                }
                cfg.Style = style;
                App.Config.Save();
                RefreshStyle();
                CapsScreenWindow.ApplyStyle();
            });
            c.Margin = new Thickness(22, 2, 0, 0);
            styles.Add((c, style));
            box.Children.Add(c);
        }
        RefreshStyle();

        var reset = new Button
        {
            Content = "Сбросить расстановку виджетов",
            Style = (Style)Application.Current.Resources["PillButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
        };
        reset.Click += (_, _) =>
        {
            cfg.Widgets = CapsLayout.Default();
            App.Config.Save();
            CapsScreenWindow.RebuildWidgets();
        };
        box.Children.Add(reset);
        Refresh();
        return box;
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
