using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using CapsulDock.Services.Guard;

namespace CapsulGuard;

/// <summary>
/// Сторож панели задач. Док прячет панель Windows и сам возвращает её при выходе, но если его сняли в диспетчере задач
/// или он завис, вернуть некому. Сторож ждёт конца процесса Дока и его признаков жизни.
///
/// Запуск:
///   CapsulGuard.exe                 — вернуть панель сейчас (то же, что --restore)
///   CapsulGuard.exe --restore       — вернуть панель сейчас
///   CapsulGuard.exe --start pid …   — запустить слежение отдельным процессом и выйти (так зовёт Док)
///   CapsulGuard.exe --watch pid …   — следить; дальше модификаторы и код аварийной клавиши
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            string mode = args.Length > 0 ? args[0] : "--restore";
            switch (mode)
            {
                case "--start": return Detach(args);
                case "--watch" when args.Length > 1 && int.TryParse(args[1], out int pid):
                    return Watch(pid, Number(args, 2), Number(args, 3));
                case "--restore": return RestoreNow();
                default: return 2;
            }
        }
        catch (Exception ex)
        {
            Log("ошибка: " + ex.GetType().Name + " " + ex.Message);
            return 1;
        }
    }

    private static uint Number(string[] args, int i) =>
        i < args.Length && uint.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out uint v) ? v : 0;

    /// <summary>
    /// Слежение — внук Дока, а не ребёнок: промежуточный процесс сразу выходит. Иначе «Завершить дерево процессов»
    /// в диспетчере задач сняло бы и сторожа.
    /// </summary>
    private static int Detach(string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
        psi.ArgumentList.Add("--watch");
        for (int i = 1; i < args.Length; i++) psi.ArgumentList.Add(args[i]);
        using Process? p = Process.Start(psi);
        return p == null ? 1 : 0;
    }

    private static int RestoreNow()
    {
        // работающий Док сразу спрятал бы панель снова — просим его самого отпустить её
        if (EventWaitHandle.TryOpenExisting(GuardNames.Show, out EventWaitHandle? show))
        {
            using (show) show.Set();
            Thread.Sleep(600);
        }
        TaskbarSnapshot? saved = TaskbarRescue.Load();
        bool ok = TaskbarRescue.Restore(saved);
        // Дока уже нет — запись больше не нужна
        if (ok && saved != null && !Alive(saved.Pid)) TaskbarRescue.Forget(saved.Pid);
        Log(ok ? "вручную: панель возвращена" : "вручную: панель не найдена");
        return ok ? 0 : 1;
    }

    private static bool Alive(int pid)
    {
        IntPtr h = OpenProcess(0x00100000 /* SYNCHRONIZE */, false, (uint)pid);
        if (h == IntPtr.Zero) return false;
        bool alive = WaitForSingleObject(h, 0) == 0x102 /* WAIT_TIMEOUT */;
        CloseHandle(h);
        return alive;
    }

    private static int Watch(int pid, uint mods, uint key)
    {
        IntPtr dock = OpenProcess(0x00100000 /* SYNCHRONIZE */, false, (uint)pid);
        if (dock == IntPtr.Zero)
        {
            // Дока уже нет: успел упасть, пока сторож запускался
            AfterExit(pid);
            return 0;
        }
        using var single = new Mutex(true, GuardNames.Alive(pid), out bool first);
        if (!first) return 0;
        using var beat = new EventWaitHandle(false, EventResetMode.AutoReset, GuardNames.Beat(pid));
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, GuardNames.Stop(pid));
        if (key != 0 && !RegisterHotKey(IntPtr.Zero, 1, mods | 0x4000 /* NOREPEAT */, key)) Log("аварийная клавиша занята");
        Log($"слежу за Доком, процесс {pid}");

        var watch = new HeartbeatWatch();
        IntPtr[] handles = { dock, stop.SafeWaitHandle.DangerousGetHandle(), beat.SafeWaitHandle.DangerousGetHandle() };
        const uint Input = 0x04FF; // QS_ALLINPUT
        while (true)
        {
            uint r = MsgWaitForMultipleObjects((uint)handles.Length, handles, false, 1000, Input);
            if (r == 0)
            {
                AfterExit(pid);
                return 0;
            }
            if (r == 1) return 0;
            if (r == uint.MaxValue) Thread.Sleep(1000); // ожидание не вышло — не крутиться вхолостую

            while (PeekMessage(out MSG m, IntPtr.Zero, 0, 0, 1))
                if (m.message == 0x0312 /* WM_HOTKEY */) Emergency(watch.Hung);

            QueryUnbiasedInterruptTime(out ulong awake);
            switch (watch.Step((long)(awake / 10_000), Environment.TickCount64, r == 2))
            {
                case GuardVerdict.Hung:
                    Log("Док не отвечает — возвращаю панель");
                    TaskbarRescue.Restore(TaskbarRescue.Load());
                    break;
                case GuardVerdict.Recovered:
                    Log("Док снова отвечает"); // панель прячет он сам
                    break;
            }
        }
    }

    /// <summary>Док закрылся. Сам вернул панель — записи уже нет; запись нового Дока не наша.</summary>
    private static void AfterExit(int pid)
    {
        if (TaskbarRescue.Load() is not { } saved || saved.Pid != pid) return;
        bool ok = false;
        // Проводник мог упасть вместе с Доком — даём ему подняться
        for (int i = 0; i < 15 && !ok; i++)
        {
            if (i > 0) Thread.Sleep(2000);
            if (TaskbarRescue.Load() is not { } now || now.Pid != pid) return; // уже запустили новый Док
            ok = TaskbarRescue.Restore(saved);
        }
        TaskbarRescue.Forget(pid);
        Log(ok ? "Док закрылся аварийно — панель возвращена" : "Док закрылся аварийно, панель вернуть не вышло");
    }

    /// <summary>Аварийная клавиша. Живой Док прячет и показывает панель сам, зависшему сторож не доверяет.</summary>
    private static void Emergency(bool hung)
    {
        if (!hung && EventWaitHandle.TryOpenExisting(GuardNames.Toggle, out EventWaitHandle? toggle))
        {
            using (toggle) toggle.Set();
            return;
        }
        Log("аварийная клавиша: возвращаю панель");
        TaskbarRescue.Restore(TaskbarRescue.Load());
    }

    private static void Log(string text)
    {
        try
        {
            string path = Path.Combine(Path.GetDirectoryName(TaskbarRescue.FilePath)!, "guard.log");
            if (File.Exists(path) && new FileInfo(path).Length > 100_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch { /* журнал не важнее панели */ }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool QueryUnbiasedInterruptTime(out ulong time);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjects(uint count, IntPtr[] handles, bool all, uint ms, uint mask);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
}
