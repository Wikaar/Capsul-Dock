using System;
using System.Collections.Generic;
using System.Linq;

namespace CapsulDock.Services;

/// <summary>Один процесс в снимке системы: время процессора — в сотнях наносекунд с его запуска.</summary>
public readonly record struct ProcessSample(int Pid, long Created, string Name, long Cpu, long Memory);

/// <summary>Программа в списке самых тяжёлых: все её процессы вместе.</summary>
public sealed record ProgramLoad(string Name, int Count, double CpuPercent, long Memory);

/// <summary>Самые тяжёлые программы по двум снимкам процессов — чистая логика.</summary>
public static class ProcessRank
{
    /// <param name="before">Прошлый снимок; null — загрузку процессора посчитать не с чем, она 0.</param>
    /// <param name="ticks">Сколько прошло между снимками, в сотнях наносекунд.</param>
    public static List<ProgramLoad> Group(IReadOnlyList<ProcessSample>? before, IReadOnlyList<ProcessSample> now, long ticks, int cores)
    {
        // номер процесса Windows использует заново — тот же процесс узнаём ещё и по времени запуска
        var old = new Dictionary<(int, long), long>();
        if (before != null)
            foreach (ProcessSample p in before) old[(p.Pid, p.Created)] = p.Cpu;
        double whole = (double)Math.Max(1, ticks) * Math.Max(1, cores);

        return now
            .Where(p => p.Pid != 0) // «Бездействие системы»
            .GroupBy(p => Title(p.Name), StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProgramLoad(
                g.Key,
                g.Count(),
                Math.Clamp(g.Sum(p => old.TryGetValue((p.Pid, p.Created), out long was) ? Math.Max(0, p.Cpu - was) : 0) / whole * 100, 0, 100),
                g.Sum(p => p.Memory)))
            .ToList();
    }

    public static List<ProgramLoad> Top(IEnumerable<ProgramLoad> all, bool byMemory, int count) =>
        (byMemory
            ? all.OrderByDescending(p => p.Memory).ThenByDescending(p => p.CpuPercent)
            : all.OrderByDescending(p => Math.Round(p.CpuPercent, 1)).ThenByDescending(p => p.Memory))
        .Take(count).ToList();

    private static string Title(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name.Length == 0 ? "System" : name;

    /// <summary>«512 МБ», «3.4 ГБ», «1.8 ТБ».</summary>
    public static string Size(long bytes)
    {
        double mb = bytes / 1048576.0;
        FormattableString text = mb < 1000 ? $"{mb:0} МБ" : mb < 1000 * 1024 ? $"{mb / 1024:0.0} ГБ" : (FormattableString)$"{mb / 1048576:0.0} ТБ";
        return FormattableString.Invariant(text);
    }
}
