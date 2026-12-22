using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using CapsulDock.Services;
using ManagedShell.WindowsTasks;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>Что в меню верхней панели: меню Капсулы (вместо яблока), активной программы, «Правка», «Переход» и «Окно».</summary>
internal static class TopBarMenus
{
    /// <summary>Пункт строки меню; содержимое собирается при каждом открытии.</summary>
    public static MenuItem Top(object header, Action<ItemCollection> fill)
    {
        var top = new MenuItem { Header = header, Style = (Style)Application.Current.Resources["TopBarItem"] };
        Lazy(top, fill);
        return top;
    }

    private static void Lazy(MenuItem item, Action<ItemCollection> fill)
    {
        item.Items.Add(new MenuItem { Header = "…", IsEnabled = false }); // без вложенных пунктов WPF не считает это меню
        item.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != item) return; // открылось вложенное меню
            item.Items.Clear();
            try { fill(item.Items); }
            catch (Exception ex) { Log.Error(ex); }
            if (item.Items.Count == 0) item.Items.Add(new MenuItem { Header = "Пусто", IsEnabled = false });
        };
    }

    private static MenuItem Item(string text, Action action, string gesture = "", bool enabled = true)
    {
        MenuItem mi = DockWindow.Item(TopBarRules.Escape(text), action);
        mi.InputGestureText = gesture;
        mi.IsEnabled = enabled;
        return mi;
    }

    private static MenuItem Sub(string text, Action<ItemCollection> fill)
    {
        var mi = new MenuItem { Header = TopBarRules.Escape(text) };
        Lazy(mi, fill);
        return mi;
    }

    // ---------- меню Капсулы ----------

    public static void FillCapsul(ItemCollection m)
    {
        m.Add(Item("Об этом компьютере", () => UI.Launch("ms-settings:about")));
        m.Add(new Separator());
        m.Add(Item("Параметры Windows…", () => UI.Launch("ms-settings:")));
        m.Add(Item("Microsoft Store…", () => UI.Launch("ms-windows-store:")));
        m.Add(new Separator());
        m.Add(Item("Окно Капсулы", () => CapsulWindow.Open()));
        m.Add(Item("Центр Капсулы…", () => App.ShowSettings("control")));
        m.Add(Item("Launchpad", App.ToggleLaunchpad, "Ctrl+Alt+Пробел"));
        if (App.Config.OverviewEnabled) m.Add(Item("Обзор окон", () => WindowOverview.Toggle(), App.Config.OverviewHotkey));
        m.Add(new Separator());
        m.Add(Sub("Недавние документы", FillRecent));
        m.Add(new Separator());
        m.Add(Item("Диспетчер задач…", () => UI.Launch("taskmgr.exe"), "Ctrl+Shift+Esc"));
        m.Add(new Separator());
        m.Add(Item("Сон", () => PowerTimerService.Execute(PowerAction.Sleep)));
        m.Add(Item("Перезагрузить…", () => Confirm("Перезагрузить компьютер?", () => PowerTimerService.Execute(PowerAction.Restart))));
        m.Add(Item("Выключить…", () => Confirm("Выключить компьютер?", () => PowerTimerService.Execute(PowerAction.Shutdown))));
        m.Add(new Separator());
        m.Add(Item("Заблокировать экран", () => LockWorkStation(), "Win+L"));
        m.Add(Item("Завершить сеанс…", () => Confirm("Завершить сеанс? Открытые программы закроются.", () =>
            ProcessLaunch.Start(new ProcessStartInfo("shutdown", "/l") { CreateNoWindow = true, UseShellExecute = false }))));
        m.Add(new Separator());
        m.Add(Item("Настройки верхней панели…", () => App.ShowSettings("dock", "Верхняя панель")));
    }

    private static void FillRecent(ItemCollection m)
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        foreach (FileInfo f in new DirectoryInfo(folder).GetFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(12))
        {
            string path = f.FullName;
            m.Add(Item(TopBarRules.Shorten(Path.GetFileNameWithoutExtension(path), 60), () => UI.Launch(path)));
        }
    }

    private static void Confirm(string question, Action action)
    {
        if (MessageBox.Show(question, "Capsul Dock", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK) action();
    }

    // ---------- меню программы ----------

    public static void FillApp(ItemCollection m, RunningApp app, IntPtr window)
    {
        AppItem item = app.ToAppItem();
        bool known = !string.IsNullOrEmpty(item.Path);
        m.Add(Item("О программе «" + TopBarRules.Shorten(app.Name, 40) + "»", () => About(app)));
        m.Add(new Separator());
        if (known) m.Add(Item("Открыть ещё одно окно", () => Launcher.Launch(item)));
        if (known && !App.Config.Pinned.Any(app.Matches)) m.Add(Item("Закрепить в доке", () => App.Pin(item)));
        if (app.ExePath != null) m.Add(Item("Показать в папке", () => Launcher.ShowInExplorer(app.ExePath)));
        m.Add(new Separator());
        m.Add(Item("Скрыть", app.HideAll, enabled: app.Windows.Any(w => !w.IsMinimized)));
        m.Add(Item("Скрыть остальные", () =>
        {
            foreach (RunningApp other in App.RunningApps().Where(a => a.Key != app.Key))
                foreach (ApplicationWindow w in other.Windows.Where(w => !w.IsMinimized)) w.Minimize();
        }));
        m.Add(Item("Показать все", () => WindowControl.RestoreAllMinimized()));
        m.Add(new Separator());
        m.Add(Item("Закрыть окно", () => Native.PostMessage(window, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero), "Alt+F4"));
        m.Add(Item("Завершить", () =>
        {
            foreach (ApplicationWindow w in app.Windows.ToList()) w.Close();
        }));
        m.Add(Item("Завершить принудительно…", () => Confirm($"Завершить «{app.Name}» принудительно? Несохранённое пропадёт.", () => Kill(app)),
            enabled: app.ExePath == null || !Path.GetFileName(app.ExePath).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)));
    }

    private static void About(RunningApp app)
    {
        string text = app.Name;
        try
        {
            if (app.ExePath != null)
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(app.ExePath);
                if (!string.IsNullOrWhiteSpace(v.ProductVersion)) text += "\nВерсия " + v.ProductVersion;
                if (!string.IsNullOrWhiteSpace(v.CompanyName)) text += "\n" + v.CompanyName;
                text += "\n\n" + app.ExePath;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        MessageBox.Show(text, "О программе", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static void Kill(RunningApp app)
    {
        foreach (uint pid in app.Windows.Select(w => (uint)(w.ProcId ?? 0)).Where(p => p != 0).Distinct())
        {
            try
            {
                using Process p = Process.GetProcessById((int)pid);
                p.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                MessageBox.Show("Не удалось завершить программу: " + ex.Message, "Capsul Dock", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    // ---------- меню, прочитанное у программы ----------

    public static MenuItem FromApp(AppMenuItem source)
    {
        MenuItem top;
        if (source.HasChildren) top = Top(TopBarRules.Escape(source.Text), items => AddAll(items, source.Children()));
        else
        {
            top = new MenuItem { Header = TopBarRules.Escape(source.Text), Style = (Style)Application.Current.Resources["TopBarItem"] };
            top.Click += (_, _) => source.Run();
        }
        top.IsEnabled = source.Enabled;
        return top;
    }

    private static void AddAll(ItemCollection items, List<AppMenuItem> list)
    {
        foreach (AppMenuItem i in list)
        {
            if (i.Separator)
            {
                if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator());
                continue;
            }
            MenuItem mi = i.HasChildren ? Sub(i.Text, sub => AddAll(sub, i.Children())) : Item(i.Text, i.Run, i.Gesture);
            mi.IsEnabled = i.Enabled;
            mi.IsChecked = i.Checked;
            items.Add(mi);
        }
    }

    // ---------- общие меню ----------

    /// <summary>«Правка» — у программ без своей строки меню: обычные сочетания клавиш в активное окно.</summary>
    public static void FillEdit(ItemCollection m, IntPtr window)
    {
        const ushort ctrl = 0x11;
        void Add(string text, string gesture, char key) => m.Add(Item(text, () => AppMenu.Keys(window, ctrl, key), gesture));
        Add("Отменить", "Ctrl+Z", 'Z');
        Add("Повторить", "Ctrl+Y", 'Y');
        m.Add(new Separator());
        Add("Вырезать", "Ctrl+X", 'X');
        Add("Копировать", "Ctrl+C", 'C');
        Add("Вставить", "Ctrl+V", 'V');
        Add("Выделить всё", "Ctrl+A", 'A');
        m.Add(new Separator());
        Add("Найти…", "Ctrl+F", 'F');
        m.Add(new Separator());
        m.Add(Item("Журнал буфера обмена", () => AppMenu.Keys(window, 0x5B, 'V'), "Win+V"));
        m.Add(Item("Эмодзи и символы", () => AppMenu.Keys(window, 0x5B, 0xBE), "Win+."));
    }

    /// <summary>«Переход» — у Проводника и рабочего стола, как в Finder.</summary>
    public static void FillGo(ItemCollection m)
    {
        void Folder(string name, Environment.SpecialFolder f) => m.Add(Item(name, () => UI.Launch(Environment.GetFolderPath(f))));
        m.Add(Item("Этот компьютер", () => UI.Launch("shell:MyComputerFolder")));
        m.Add(Item("Домашняя папка", () => UI.Launch(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))));
        m.Add(new Separator());
        Folder("Рабочий стол", Environment.SpecialFolder.DesktopDirectory);
        Folder("Документы", Environment.SpecialFolder.MyDocuments);
        m.Add(Item("Загрузки", () => UI.Launch("shell:Downloads")));
        Folder("Изображения", Environment.SpecialFolder.MyPictures);
        Folder("Музыка", Environment.SpecialFolder.MyMusic);
        Folder("Видео", Environment.SpecialFolder.MyVideos);
        m.Add(new Separator());
        m.Add(Item("Сеть", () => UI.Launch("shell:NetworkPlacesFolder")));
        m.Add(Item("Программы", () => UI.Launch("shell:AppsFolder")));
        m.Add(Item("Корзина", () => UI.Launch("shell:RecycleBinFolder")));
    }

    /// <summary>«Окно»: свернуть, развернуть, разложить, перенести на другой монитор, список окон программы.</summary>
    public static void FillWindow(ItemCollection m, RunningApp? app, IntPtr window)
    {
        bool has = window != IntPtr.Zero && app != null;
        m.Add(Item("Свернуть", () => WindowEffects.Minimize(window), enabled: has));
        m.Add(Item(has && Native.IsZoomed(window) ? "Вернуть размер" : "Развернуть", () =>
        {
            Native.ShowWindow(window, Native.IsZoomed(window) ? Native.SW_RESTORE : 3 /* SW_MAXIMIZE */);
            Native.SetForegroundWindow(window);
        }, enabled: has));
        m.Add(new Separator());
        MenuItem place = Sub("Расположить", p =>
        {
            void Add(string text, WindowPlace where) => p.Add(Item(text, () => Put(window, where, null)));
            Add("Заполнить экран", WindowPlace.Fill);
            Add("По центру", WindowPlace.Center);
            p.Add(new Separator());
            Add("Левая половина", WindowPlace.Left);
            Add("Правая половина", WindowPlace.Right);
            Add("Верхняя половина", WindowPlace.Top);
            Add("Нижняя половина", WindowPlace.Bottom);
            p.Add(new Separator());
            Add("Левый верхний угол", WindowPlace.TopLeft);
            Add("Правый верхний угол", WindowPlace.TopRight);
            Add("Левый нижний угол", WindowPlace.BottomLeft);
            Add("Правый нижний угол", WindowPlace.BottomRight);
        });
        place.IsEnabled = has;
        m.Add(place);
        List<MonitorInfo> others = Monitors.All();
        others.RemoveAll(x => has && x.Handle == Native.MonitorFromWindow(window, Native.MONITOR_DEFAULTTONEAREST));
        if (has && others.Count > 0)
            foreach (MonitorInfo mon in others)
                m.Add(Item("Перенести на: " + mon.Title, () => Put(window, WindowPlace.Center, mon)));
        if (App.Config.OverviewEnabled)
        {
            m.Add(new Separator());
            m.Add(Item("Обзор всех окон", () => WindowOverview.Toggle(), App.Config.OverviewHotkey));
        }
        if (app == null || app.Windows.Count == 0) return;
        m.Add(new Separator());
        foreach (ApplicationWindow w in app.Windows)
        {
            IntPtr h = w.Handle;
            MenuItem mi = Item(TopBarRules.Shorten(string.IsNullOrWhiteSpace(w.Title) ? app.Name : w.Title, 60), () => app.Show(h));
            mi.IsChecked = h == window;
            m.Add(mi);
        }
    }

    private static void Put(IntPtr hwnd, WindowPlace place, MonitorInfo? monitor)
    {
        if (Native.IsZoomed(hwnd) || Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        IntPtr h = monitor?.Handle ?? Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        MonitorInfo m = Monitors.All().FirstOrDefault(x => x.Handle == h) ?? Monitors.Primary();
        if (!Native.GetWindowRect(hwnd, out Native.RECT full) || !Native.FrameBounds(hwnd, out Native.RECT frame)) return;
        var (x, y, w, height) = TopBarRules.Place(place, m.Work.Left, m.Work.Top, m.Work.Width, m.Work.Height, frame.Width, frame.Height);
        // у окон Windows есть невидимая рамка — её добавляем, чтобы половины сходились без щели
        Native.SetWindowPos(hwnd, IntPtr.Zero, x - (frame.Left - full.Left), y - (frame.Top - full.Top),
            w + full.Width - frame.Width, height + full.Height - frame.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Native.SetForegroundWindow(hwnd);
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}
