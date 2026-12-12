using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace CapsulDock.Services;

/// <summary>
/// Все запуски процессов Дока и Капсулы идут сюда: в log.txt (%AppData%\CapsulDock) пишется время, что запущено,
/// с какими аргументами, кто запустил и может ли появиться окно консоли. Мелькнуло окно — смотрим журнал на эту секунду.
/// </summary>
internal static class ProcessLaunch
{
    public static Process? Start(ProcessStartInfo psi,
        [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
        Note(psi, file, member, line);
        return Process.Start(psi);
    }

    /// <summary>Только записать в журнал — для тех, кто запускает сам (new Process { StartInfo } … Start()).</summary>
    public static void Note(ProcessStartInfo psi,
        [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
        Log.Write(ProcessLaunchText.Describe(psi, file, member, line));
    }
}
