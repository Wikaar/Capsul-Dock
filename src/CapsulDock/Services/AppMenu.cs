using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace CapsulDock.Services;

/// <summary>Пункт меню чужой программы.</summary>
internal sealed class AppMenuItem
{
    public string Text = "";
    public string Gesture = "";
    public bool Separator, Enabled = true, Checked, HasChildren;
    /// <summary>Подпункты читаются при открытии: программа обновляет их (галочки, недавние файлы) в этот момент.</summary>
    public Func<List<AppMenuItem>> Children = () => new();
    public Action Run = () => { };
}

/// <summary>
/// Строка меню активной программы для верхней панели. Источника два: обычное меню Windows (Блокнот, 7-Zip, Total Commander) —
/// его видно целиком; и меню, которое программа рисует сама (WPF, Qt, новые программы Windows) — у него через
/// «Специальные возможности» берутся названия, а открывает список сама программа. У остальных своей строки меню нет.
/// </summary>
internal static class AppMenu
{
    /// <summary>Верхние пункты меню окна; пусто — своей строки меню нет.</summary>
    public static async Task<List<AppMenuItem>> ReadAsync(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || App.IsOwnWindow(hwnd)) return new();
        try
        {
            return await Task.Run(() =>
            {
                List<AppMenuItem> own = FromHandle(hwnd);
                return own.Count > 0 ? own : FromAutomation(hwnd);
            });
        }
        catch (Exception ex)
        {
            Log.Write("меню программы: " + ex.Message);
            return new();
        }
    }

    // ---------- обычное меню Windows ----------

    private static List<AppMenuItem> FromHandle(IntPtr hwnd)
    {
        IntPtr bar = GetMenu(hwnd);
        if (bar == IntPtr.Zero) return new();
        return Read(hwnd, bar, bar).Where(i => !i.Separator && i.Text.Length > 0).ToList();
    }

    private static List<AppMenuItem> Read(IntPtr hwnd, IntPtr bar, IntPtr menu)
    {
        var list = new List<AppMenuItem>();
        int count = Math.Min(GetMenuItemCount(menu), 200);
        for (int i = 0; i < count; i++)
        {
            var info = new MENUITEMINFO
            {
                cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                fMask = 0x1 | 0x2 | 0x4 | 0x40 | 0x100, // STATE, ID, SUBMENU, STRING, FTYPE
                dwTypeData = Marshal.AllocHGlobal(1024),
                cch = 511,
            };
            try
            {
                Marshal.WriteInt16(info.dwTypeData, 0);
                if (!GetMenuItemInfo(menu, (uint)i, true, ref info)) continue;
                bool separator = (info.fType & 0x800) != 0;
                (string text, string gesture) = separator ? ("", "") : TopBarRules.MenuText(Marshal.PtrToStringUni(info.dwTypeData));
                // пункты, которые программа рисует сама, подписи не отдают
                if (!separator && text.Length == 0) continue;
                IntPtr sub = info.hSubMenu;
                int index = i;
                uint id = info.wID;
                list.Add(new AppMenuItem
                {
                    Text = text,
                    Gesture = gesture,
                    Separator = separator,
                    Enabled = (info.fState & 0x3) == 0,
                    Checked = (info.fState & 0x8) != 0,
                    HasChildren = sub != IntPtr.Zero,
                    Children = () =>
                    {
                        // «меню открывается» — программа обновит галочки и доступность пунктов
                        Native.SendMessageTimeout(hwnd, 0x116 /* WM_INITMENU */, bar, IntPtr.Zero, Native.SMTO_ABORTIFHUNG, 200, out _);
                        Native.SendMessageTimeout(hwnd, 0x117 /* WM_INITMENUPOPUP */, sub, index, Native.SMTO_ABORTIFHUNG, 200, out _);
                        return Read(hwnd, bar, sub);
                    },
                    Run = () =>
                    {
                        Native.SetForegroundWindow(hwnd);
                        if (ByPosition(bar)) Native.PostMessage(hwnd, 0x126 /* WM_MENUCOMMAND */, index, menu);
                        else Native.PostMessage(hwnd, 0x111 /* WM_COMMAND */, (IntPtr)(id & 0xFFFF), IntPtr.Zero);
                    },
                });
            }
            finally
            {
                Marshal.FreeHGlobal(info.dwTypeData);
            }
        }
        return list;
    }

    private static bool ByPosition(IntPtr menu)
    {
        var mi = new MENUINFO { cbSize = Marshal.SizeOf<MENUINFO>(), fMask = 0x10 /* MIM_STYLE */ };
        return GetMenuInfo(menu, ref mi) && (mi.dwStyle & 0x08000000 /* MNS_NOTIFYBYPOS */) != 0;
    }

    // ---------- меню, нарисованное программой ----------

    // браузеры и программы на их основе: строки меню нет, а опрос «Специальных возможностей» заметно их замедляет
    private static bool Skip(string cls) =>
        cls.StartsWith("Chrome_", StringComparison.Ordinal) || cls is "MozillaWindowClass" or "CabinetWClass" or "Progman" or "WorkerW"
            or "ApplicationFrameWindow" or "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS";

    private static List<AppMenuItem> FromAutomation(IntPtr hwnd)
    {
        if (Skip(Native.ClassName(hwnd))) return new();
        AutomationElement? bar = FindBar(AutomationElement.FromHandle(hwnd));
        if (bar == null) return new();
        var list = new List<AppMenuItem>();
        foreach (AutomationElement e in bar.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
        {
            (string text, _) = TopBarRules.MenuText(e.Current.Name);
            if (text.Length == 0 || text.Length > 30) continue;
            AutomationElement item = e;
            list.Add(new AppMenuItem
            {
                Text = text,
                Enabled = e.Current.IsEnabled,
                Run = () =>
                {
                    Native.SetForegroundWindow(hwnd);
                    _ = Task.Run(() => Open(item));
                },
            });
            if (list.Count >= 14) break;
        }
        return list;
    }

    /// <summary>Поиск вширь, неглубоко и недолго: у больших окон элементов тысячи.</summary>
    private static AutomationElement? FindBar(AutomationElement root)
    {
        var clock = Stopwatch.StartNew();
        var queue = new Queue<(AutomationElement e, int depth)>();
        queue.Enqueue((root, 0));
        int seen = 0;
        while (queue.Count > 0 && seen < 160 && clock.ElapsedMilliseconds < 600)
        {
            (AutomationElement parent, int depth) = queue.Dequeue();
            AutomationElement? child = TreeWalker.ControlViewWalker.GetFirstChild(parent);
            while (child != null && seen++ < 160 && clock.ElapsedMilliseconds < 600)
            {
                ControlType type = child.Current.ControlType;
                if (type == ControlType.MenuBar || (type == ControlType.Menu && depth > 0)) return child;
                // внутрь документов, списков и заголовка окна не заходим
                if (depth < 6 && (type == ControlType.Pane || type == ControlType.Custom || type == ControlType.Group || type == ControlType.Window
                                  || type == ControlType.ToolBar))
                    queue.Enqueue((child, depth + 1));
                child = TreeWalker.ControlViewWalker.GetNextSibling(child);
            }
        }
        return null;
    }

    private static void Open(AutomationElement item)
    {
        try
        {
            if (item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object p)) ((ExpandCollapsePattern)p).Expand();
            else if (item.TryGetCurrentPattern(InvokePattern.Pattern, out p)) ((InvokePattern)p).Invoke();
        }
        catch (Exception ex)
        {
            Log.Write("меню программы: " + ex.Message); // окно закрыли или меню перестроилось
        }
    }

    // ---------- клавиши ----------

    /// <summary>Нажать сочетание в окне программы, например Ctrl+C.</summary>
    public static void Keys(IntPtr hwnd, params ushort[] keys)
    {
        if (hwnd != IntPtr.Zero) Native.SetForegroundWindow(hwnd);
        var input = new INPUT[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            input[i] = Key(keys[i], false);
            input[^(i + 1)] = Key(keys[i], true);
        }
        _ = Task.Delay(hwnd == IntPtr.Zero ? 0 : 60).ContinueWith(_ => SendInput((uint)input.Length, input, Marshal.SizeOf<INPUT>()));
    }

    private static INPUT Key(ushort vk, bool up) => new() { type = 1, vk = vk, flags = up ? 2u : 0u };

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort vk;
        [FieldOffset(10)] public ushort scan;
        [FieldOffset(12)] public uint flags;
        [FieldOffset(16)] public uint time;
        [FieldOffset(24)] public IntPtr extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUITEMINFO
    {
        public int cbSize;
        public uint fMask, fType, fState, wID;
        public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked, dwItemData, dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUINFO
    {
        public int cbSize;
        public uint fMask, dwStyle, cyMax;
        public IntPtr hbrBack;
        public uint dwContextHelpID;
        public IntPtr dwMenuData;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetMenu(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll", EntryPoint = "GetMenuItemInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMenuItemInfo(IntPtr menu, uint item, bool byPosition, ref MENUITEMINFO info);
    [DllImport("user32.dll")] private static extern bool GetMenuInfo(IntPtr menu, ref MENUINFO info);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
