using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CapsulDock.Services;

/// <summary>Яркость внешнего монитора по кабелю (DDC/CI). Поддерживают почти все мониторы, экраны ноутбуков — нет.</summary>
internal static class MonitorBrightness
{
    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, uint> Latest = new();

    /// <summary>Яркость 0–100 или null — монитор её не отдаёт. Ответ по кабелю идёт долго, поэтому не в потоке окон.</summary>
    public static Task<double?> GetAsync(IntPtr monitor) => Task.Run(() =>
    {
        double? result = null;
        Each(monitor, h =>
        {
            if (result == null && GetMonitorBrightness(h, out uint min, out uint now, out uint max) && max > min)
                result = (now - min) * 100.0 / (max - min);
        });
        return result;
    });

    /// <summary>Ползунок шлёт десятки значений — до монитора доходит только последнее.</summary>
    public static void Set(IntPtr monitor, double percent)
    {
        lock (Latest)
        {
            bool running = Latest.ContainsKey(monitor);
            Latest[monitor] = (uint)Math.Clamp(percent, 0, 100);
            if (running) return;
        }
        Task.Run(() =>
        {
            while (true)
            {
                uint value;
                lock (Latest) value = Latest[monitor];
                Each(monitor, h =>
                {
                    if (GetMonitorBrightness(h, out uint min, out _, out uint max) && max > min)
                        SetMonitorBrightness(h, min + (max - min) * value / 100);
                });
                lock (Latest)
                {
                    if (Latest[monitor] != value) continue;
                    Latest.Remove(monitor);
                    return;
                }
            }
        });
    }

    private static void Each(IntPtr monitor, Action<IntPtr> action)
    {
        lock (Gate)
        {
            try
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint n) || n == 0) return;
                var list = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(monitor, n, list)) return;
                try { foreach (PHYSICAL_MONITOR p in list) action(p.Handle); }
                finally { DestroyPhysicalMonitors(n, list); }
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PHYSICAL_MONITOR[] list);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] list);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint now, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr h, uint value);
}
