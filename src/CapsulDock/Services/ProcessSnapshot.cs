using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CapsulDock.Services;

/// <summary>
/// Все процессы одним запросом к Windows: ни один процесс не открывается, поэтому видны и чужие,
/// а сам снимок стоит меньше миллисекунды.
/// </summary>
internal static class ProcessSnapshot
{
    private const int SystemProcessInformation = 5;
    private const int LengthMismatch = unchecked((int)0xC0000004);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int needed);

    private static int _size = 1 << 20;

    public static List<ProcessSample> Take()
    {
        for (int attempt = 0; ; attempt++)
        {
            int size = _size;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out int needed);
                if (status == LengthMismatch && attempt < 5)
                {
                    _size = Math.Max(size, needed) + (1 << 18); // пока спрашивали, процессов стало больше — с запасом
                    continue;
                }
                if (status < 0) throw new InvalidOperationException($"Список процессов: ошибка 0x{status:X8}");
                return Read(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    // SYSTEM_PROCESS_INFORMATION в 64-битной Windows
    private static List<ProcessSample> Read(IntPtr at)
    {
        var list = new List<ProcessSample>(300);
        while (true)
        {
            int nameBytes = Marshal.ReadInt16(at, 0x38);
            IntPtr name = Marshal.ReadIntPtr(at, 0x40);
            list.Add(new ProcessSample(
                (int)Marshal.ReadInt64(at, 0x50),
                Marshal.ReadInt64(at, 0x20),
                name == IntPtr.Zero ? "" : Marshal.PtrToStringUni(name, nameBytes / 2),
                Marshal.ReadInt64(at, 0x28) + Marshal.ReadInt64(at, 0x30),
                Marshal.ReadInt64(at, 0x08)));
            int next = Marshal.ReadInt32(at);
            if (next == 0) return list;
            at += next;
        }
    }
}
