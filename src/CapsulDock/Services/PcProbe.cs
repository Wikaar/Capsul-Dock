using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using WikarIsland.Services;

namespace CapsulDock.Services;

/// <summary>Показания для <see cref="PcDoctor"/>: программы, диски, датчики. Только чтение, ничего не меняет.</summary>
internal static class PcProbe
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    /// <summary>Измерить (около двух секунд: загрузка — это разница между двумя замерами).</summary>
    public static async Task<PcFacts> MeasureAsync()
    {
        SystemMonitorService? monitor = WikarIsland.App.Started ? WikarIsland.App.SystemMonitor : null;
        // свежие датчики: показания Current остаются с прошлого опроса, поэтому ждём нового
        var fresh = new TaskCompletionSource();
        void OnUpdated() => fresh.TrySetResult();
        const string holder = "pc-master-ask";
        if (monitor != null)
        {
            monitor.Updated += OnUpdated;
            monitor.Start(holder);
        }
        try
        {
            using var disk = new DiskCounter();
            Dictionary<string, TimeSpan> before = CpuTimes();
            var clock = Stopwatch.StartNew();
            await Task.Delay(Window);
            // первый запуск датчиков — до нескольких секунд; дольше не ждём, ответим без температур
            if (monitor != null) await Task.WhenAny(fresh.Task, Task.Delay(TimeSpan.FromSeconds(4)));
            List<AppLoad> apps = Apps(before, clock.Elapsed);
            SystemSnapshot? s = fresh.Task.IsCompleted ? monitor?.Current : null;
            (long free, long total) = ProcessCleanup.Ram();
            return new PcFacts
            {
                Cpu = App.Stats.Cpu,
                CpuTemp = s?.Cpu?.Temperature,
                Gpu = App.Stats.Gpu ?? s?.Gpu?.Load,
                GpuTemp = s?.Gpu?.Temperature,
                VramUsedGb = s?.Gpu?.MemoryUsedGb,
                VramTotalGb = s?.Gpu?.MemoryTotalGb,
                RamUsedGb = (total - free) / 1073741824.0,
                RamTotalGb = total / 1073741824.0,
                DiskBusy = disk.Busy(),
                SystemDrive = SystemDrive,
                GameRunning = WikarIsland.App.Started && WikarIsland.App.Game?.Active == true,
                Apps = apps,
                Drives = Drives(),
            };
        }
        finally
        {
            if (monitor != null)
            {
                monitor.Updated -= OnUpdated;
                monitor.Stop(holder);
            }
        }
    }

    private static string SystemDrive => (Path.GetPathRoot(Environment.SystemDirectory) ?? "C").TrimEnd('\\', ':');

    /// <summary>Постоянные диски (без флешек, сетевых и приводов).</summary>
    public static List<DriveSpace> Drives()
    {
        var list = new List<DriveSpace>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new DriveSpace(d.Name.TrimEnd('\\', ':'), d.AvailableFreeSpace / 1073741824.0, d.TotalSize / 1073741824.0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // диск отключился или закрыт BitLocker
            }
        }
        return list;
    }

    // ---------- программы ----------

    private static string Key(Process p) => p.Id + "|" + p.ProcessName;

    private static Dictionary<string, TimeSpan> CpuTimes()
    {
        var times = new Dictionary<string, TimeSpan>();
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id != 0) times[Key(p)] = p.TotalProcessorTime;
                }
                catch
                {
                    // защищённый процесс или уже закрылся
                }
            }
        }
        return times;
    }

    private static List<AppLoad> Apps(Dictionary<string, TimeSpan> before, TimeSpan elapsed)
    {
        var sums = new Dictionary<string, (double cpu, double gb)>(StringComparer.OrdinalIgnoreCase);
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == 0) continue; // «Бездействие системы»
                    (double cpu, double gb) = sums.GetValueOrDefault(p.ProcessName);
                    gb += p.WorkingSet64 / 1073741824.0;
                    sums[p.ProcessName] = (cpu, gb);
                    if (before.TryGetValue(Key(p), out TimeSpan was))
                        cpu += (p.TotalProcessorTime - was).TotalSeconds / elapsed.TotalSeconds / Environment.ProcessorCount * 100;
                    sums[p.ProcessName] = (cpu, gb);
                }
                catch
                {
                    // защищённый процесс: память знаем, загрузку — нет
                }
            }
        }
        // называем только самые тяжёлые: описание exe читается с диска
        var names = new HashSet<string>(sums.OrderByDescending(x => x.Value.cpu).Take(6).Concat(sums.OrderByDescending(x => x.Value.gb).Take(6)).Select(x => x.Key));
        return names.Select(n => new AppLoad(n, Shown(n), sums[n].cpu, sums[n].gb)).ToList();
    }

    private static string Shown(string process)
    {
        if (PcDoctor.SystemName(process) is { } known) return known;
        foreach (Process p in Process.GetProcessesByName(process))
        {
            using (p)
            {
                try
                {
                    if (ProcessPaths.Of(p.Id) is { } path && FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 and <= 40 } name)
                        return name;
                }
                catch
                {
                    // закрылся
                }
            }
        }
        return process;
    }

    // ---------- занятость дисков ----------

    /// <summary>Счётчик «сколько времени диски простаивают», как в диспетчере задач. Первый замер — при создании.</summary>
    private sealed class DiskCounter : IDisposable
    {
        private IntPtr _query;
        private readonly IntPtr _counter;

        public DiskCounter()
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0)
            {
                _query = IntPtr.Zero;
                return;
            }
            if (PdhAddEnglishCounter(_query, @"\PhysicalDisk(_Total)\% Idle Time", IntPtr.Zero, out _counter) != 0) _counter = IntPtr.Zero;
            else PdhCollectQueryData(_query);
        }

        public double? Busy()
        {
            if (_counter == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return null;
            if (PdhGetFormattedCounterValue(_counter, 0x200 /* PDH_FMT_DOUBLE */, IntPtr.Zero, out PDH_VALUE v) != 0 || v.Status > 1) return null;
            return Math.Clamp(100 - v.Double, 0, 100);
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct PDH_VALUE
        {
            [FieldOffset(0)] public uint Status;
            [FieldOffset(8)] public double Double;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PDH_VALUE value);
        [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
    }
}
