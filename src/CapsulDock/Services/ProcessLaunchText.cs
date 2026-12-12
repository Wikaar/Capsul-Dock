using System.Diagnostics;
using System.IO;
using System.Linq;

namespace CapsulDock.Services;

/// <summary>
/// Строка журнала о запуске процесса: кто запустил, что и может ли появиться окно консоли.
/// Чистая логика без Windows — проверяется тестами.
/// </summary>
internal static class ProcessLaunchText
{
    public const int MaxArgs = 300;

    public static string Describe(ProcessStartInfo psi, string callerFile, string callerMember, int callerLine)
    {
        string who = Path.GetFileNameWithoutExtension(callerFile.Replace('\\', '/').Split('/').LastOrDefault() ?? "");
        string args = psi.ArgumentList.Count > 0
            ? string.Join(" ", psi.ArgumentList.Select(Quote))
            : psi.Arguments ?? "";
        args = args.Replace('\r', ' ').Replace('\n', ' ');
        if (args.Length > MaxArgs) args = args[..MaxArgs] + $"… ({args.Length} симв.)";
        string text = $"PROC {who}.{callerMember}:{callerLine} → {Quote(psi.FileName)}";
        if (args.Length > 0) text += " " + args;
        return text + " [" + Window(psi) + "]";
    }

    /// <summary>Что будет с окном: так по журналу видно, какой запуск мог мигнуть консолью.</summary>
    public static string Window(ProcessStartInfo psi)
    {
        string verb = string.IsNullOrEmpty(psi.Verb) ? "" : ", " + psi.Verb;
        if (psi.UseShellExecute)
            return (psi.WindowStyle == ProcessWindowStyle.Hidden ? "оболочка, окно скрыто" : "оболочка, окно видно") + verb;
        return psi.CreateNoWindow ? "без окна консоли" : "окно консоли возможно";
    }

    private static string Quote(string s) => s.Length == 0 || s.Contains(' ') ? "\"" + s + "\"" : s;
}
