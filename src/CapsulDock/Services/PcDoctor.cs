using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CapsulDock.Services;

/// <summary>Сколько программа берёт: доля всего процессора (0–100 %) и память, ГБ. Process — имя процесса.</summary>
public sealed record AppLoad(string Process, string Name, double Cpu, double MemoryGb);

/// <summary>Место на диске, ГБ. Name — «C».</summary>
public sealed record DriveSpace(string Name, double FreeGb, double TotalGb);

/// <summary>Показания компьютера на момент вопроса. null — датчик молчит.</summary>
public sealed record PcFacts
{
    public double Cpu { get; init; }
    public double? CpuTemp { get; init; }
    public double? Gpu { get; init; }
    public double? GpuTemp { get; init; }
    public double? VramUsedGb { get; init; }
    public double? VramTotalGb { get; init; }
    public double RamUsedGb { get; init; }
    public double RamTotalGb { get; init; }
    /// <summary>Сколько времени диски заняты, %.</summary>
    public double? DiskBusy { get; init; }
    public string SystemDrive { get; init; } = "C";
    public bool GameRunning { get; init; }
    public IReadOnlyList<AppLoad> Apps { get; init; } = Array.Empty<AppLoad>();
    public IReadOnlyList<DriveSpace> Drives { get; init; } = Array.Empty<DriveSpace>();
}

/// <summary>Найденная причина. Process — программа, закрыв которую можно помочь (пусто — такой нет).</summary>
public sealed record PcFinding(string Kind, string Text, string Process = "");

/// <summary>
/// «Мастер по ПК»: из показаний — понятные причины, почему компьютер тормозит. Чистая логика без Windows, проверяется тестами;
/// показания собирает <see cref="PcProbe"/>.
/// </summary>
public static class PcDoctor
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Причины от самой важной. Пусто — явных нет.</summary>
    public static List<PcFinding> Diagnose(PcFacts f, double cpuLimit, double gpuLimit)
    {
        var found = new List<PcFinding>();
        AppLoad? cpuTop = f.Apps.OrderByDescending(a => a.Cpu).FirstOrDefault(a => a.Cpu >= 10);
        AppLoad? ramTop = f.Apps.OrderByDescending(a => a.MemoryGb).FirstOrDefault(a => a.MemoryGb >= 0.5);

        if (f.CpuTemp >= cpuLimit)
            found.Add(new("heat", $"Процессор разогрет до {Degrees(f.CpuTemp.Value)} и может сбавлять скорость." +
                                  (cpuTop != null ? $" Сильнее всего его нагружает {cpuTop.Name}." : ""), cpuTop?.Process ?? ""));
        if (f.GpuTemp >= gpuLimit)
            found.Add(new("heat", $"Видеокарта разогрета до {Degrees(f.GpuTemp.Value)} и может сбавлять скорость."));
        if (f.RamTotalGb > 0 && f.RamUsedGb / f.RamTotalGb >= 0.9)
            found.Add(new("memory", $"Память почти заполнена: {f.RamUsedGb.ToString("0", Ru)} из {Gigabytes(Math.Round(f.RamTotalGb))}." +
                                    (ramTop != null ? $" Больше всего занимает {ramTop.Name}: {Gigabytes(ramTop.MemoryGb)}." : ""), ramTop?.Process ?? ""));
        if (f.Cpu >= 85)
            found.Add(new("cpu", $"Процессор занят на {Percent(f.Cpu)}." +
                                 (cpuTop != null ? $" Больше всего берёт {cpuTop.Name}: {Percent(cpuTop.Cpu)}."
                                     : " Одной тяжёлой программы не видно, нагрузка размазана по многим."), cpuTop?.Process ?? ""));
        if (f.DiskBusy >= 90)
            found.Add(new("disk", $"Диск занят на {Percent(f.DiskBusy.Value)}: программы ждут чтения и записи."));
        if (f.Drives.FirstOrDefault(d => d.Name.Equals(f.SystemDrive, StringComparison.OrdinalIgnoreCase)) is { } system
            && (system.FreeGb < 10 || system.TotalGb > 0 && system.FreeGb / system.TotalGb < 0.05))
            found.Add(new("space", $"На системном диске {system.Name} осталось всего {Gigabytes(system.FreeGb)}."));
        if (f is { VramUsedGb: { } used, VramTotalGb: > 0 } && used / f.VramTotalGb >= 0.95)
            found.Add(new("vram", "Память видеокарты заполнена."));
        if (f.Gpu >= 95)
            found.Add(new("gpu", f.GameRunning
                ? "Видеокарта загружена полностью. Для игры это нормально, а если мало кадров, снизьте графику."
                : $"Видеокарта занята на {Percent(f.Gpu.Value)}."));
        return found;
    }

    /// <summary>Ответ голосом: не больше двух причин, иначе — спокойная сводка.</summary>
    public static string Speak(PcFacts f, IReadOnlyList<PcFinding> found)
    {
        if (found.Count > 0) return string.Join(" ", found.Take(2).Select(x => x.Text));
        return "Явной причины сейчас не вижу. " + Summary(f) + " Если тормозит временами, спросите в такой момент.";
    }

    /// <summary>Показания одной строкой.</summary>
    public static string Summary(PcFacts f)
    {
        var parts = new List<string> { $"Процессор {Percent(f.Cpu)}" + (f.CpuTemp is { } ct ? $", {Degrees(ct)}" : "") };
        if (f.Gpu is { } g) parts.Add($"видеокарта {Percent(g)}" + (f.GpuTemp is { } gt ? $", {Degrees(gt)}" : ""));
        if (f.RamTotalGb > 0) parts.Add($"память {f.RamUsedGb.ToString("0", Ru)} из {Gigabytes(Math.Round(f.RamTotalGb))}");
        if (f.DiskBusy is { } d) parts.Add($"диск {Percent(d)}");
        return string.Join("; ", parts) + ".";
    }

    /// <summary>Полный ответ для мозга: все причины, показания и самые тяжёлые программы.</summary>
    public static string Report(PcFacts f, IReadOnlyList<PcFinding> found)
    {
        string causes = found.Count > 0 ? "Причины: " + string.Join(" ", found.Select(x => x.Text)) : "Явных причин нет.";
        string cpu = string.Join(", ", f.Apps.Where(a => a.Cpu >= 1).OrderByDescending(a => a.Cpu).Take(5).Select(a => $"{a.Name} {Percent(a.Cpu)}"));
        string ram = string.Join(", ", f.Apps.OrderByDescending(a => a.MemoryGb).Take(5).Select(a => $"{a.Name} {a.MemoryGb.ToString("0.0", Ru)} ГБ"));
        return $"{causes} Показания: {Summary(f)}" + (f.CpuTemp == null ? " Температура процессора неизвестна." : "") +
               (cpu.Length > 0 ? $" По процессору: {cpu}." : "") + (ram.Length > 0 ? $" По памяти: {ram}." : "") + " " + Disks(f.Drives);
    }

    /// <summary>«Сколько места на дисках».</summary>
    public static string Disks(IReadOnlyList<DriveSpace> drives, string? only = null)
    {
        List<DriveSpace> list = drives.Where(d => only == null || d.Name.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();
        if (list.Count == 0) return only == null ? "Дисков не вижу." : $"Диска {only} не вижу.";
        return string.Join(" ", list.Select(d => $"На диске {d.Name} свободно {Gigabytes(d.FreeGb)} из {d.TotalGb.ToString("0", Ru)}."));
    }

    /// <summary>«д», «цэ», «d» → буква диска. null — это не буква («сколько места на диске занимает стим»).</summary>
    public static string? DriveLetter(string spoken) => spoken.Trim().ToLowerInvariant() switch
    {
        "c" or "с" or "ц" or "цэ" or "це" or "си" => "C",
        "d" or "д" or "дэ" or "де" or "ди" => "D",
        "e" or "е" or "э" or "и" => "E",
        "f" or "ф" or "эф" => "F",
        "g" or "г" or "гэ" or "же" or "джи" => "G",
        "h" or "аш" or "ха" => "H",
        _ => null,
    };

    /// <summary>Процессы Windows — человеческими словами; для остальных null.</summary>
    public static string? SystemName(string process) => process.ToLowerInvariant() switch
    {
        "msmpeng" => "Защитник Windows",
        "tiworker" or "trustedinstaller" => "установка обновлений Windows",
        "searchindexer" or "searchprotocolhost" => "индексация поиска Windows",
        "svchost" => "службы Windows",
        "system" => "ядро Windows",
        "memory compression" => "сжатие памяти Windows",
        "dwm" => "отрисовка окон Windows",
        "explorer" => "Проводник",
        "capsuldock" => "сама Капсулка",
        _ => null,
    };

    public static string Degrees(double v) => Count((long)Math.Round(v), "градуса", "градусов", "градусов");
    public static string Percent(double v) => Math.Clamp(v, 0, 100).ToString("0", Ru) + "%";

    /// <summary>«2,1 гигабайта», «21 гигабайт», «300 мегабайт».</summary>
    public static string Gigabytes(double gb)
    {
        if (gb < 0.95) return Count((long)Math.Round(gb * 1024 / 10) * 10, "мегабайт", "мегабайта", "мегабайт");
        double r = Math.Round(gb, gb >= 10 ? 0 : 1);
        return r % 1 != 0 ? r.ToString("0.#", Ru) + " гигабайта" : Count((long)r, "гигабайт", "гигабайта", "гигабайт");
    }

    private static string Count(long n, string one, string few, string many)
    {
        string word = n % 100 is >= 11 and <= 14 ? many : (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };
        return n + " " + word;
    }
}

/// <summary>
/// Долгий перегрев одной микросхемы. Короткие скачки не считаются: выше порога нужно продержаться <see cref="Hold"/>.
/// После предупреждения молчит, пока не остынет на 10 градусов и не пройдёт <see cref="Rest"/>.
/// </summary>
public sealed class HeatWatch
{
    public static readonly TimeSpan Hold = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(30);
    /// <summary>Перерыв в показаниях больше этого (сон, датчик молчал) — отсчёт заново.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(90);

    private DateTime? _hotSince;
    private DateTime _last = DateTime.MinValue;
    private DateTime _warned = DateTime.MinValue;
    private bool _cooled = true;

    /// <summary>Новое показание. true — пора предупредить.</summary>
    public bool Feed(DateTime now, double? celsius, double limit)
    {
        if (celsius is not { } t) return false;
        if (now - _last > Gap) _hotSince = null;
        _last = now;
        if (t <= limit - 10) _cooled = true;
        if (t < limit)
        {
            _hotSince = null;
            return false;
        }
        _hotSince ??= now;
        if (now - _hotSince < Hold || !_cooled || now - _warned < Rest) return false;
        _warned = now;
        _cooled = false;
        return true;
    }
}

/// <summary>Когда говорить, что место кончается: один раз на диск, снова — не раньше чем через три дня.</summary>
public static class LowSpace
{
    public static readonly TimeSpan Rest = TimeSpan.FromDays(3);

    /// <summary>О каких дисках сказать сейчас. warned — когда о каком уже говорили; освободившиеся из него убираются.</summary>
    public static List<DriveSpace> Due(IEnumerable<DriveSpace> drives, IDictionary<string, DateTime> warned, double limitGb, DateTime now)
    {
        var due = new List<DriveSpace>();
        foreach (DriveSpace d in drives)
        {
            // маленькие разделы (восстановление, флешки) всегда «почти полные» — о них не говорим
            if (d.TotalGb < limitGb * 3) continue;
            if (d.FreeGb >= limitGb)
            {
                if (d.FreeGb >= limitGb * 1.5) warned.Remove(d.Name);
                continue;
            }
            if (warned.TryGetValue(d.Name, out DateTime at) && now - at < Rest) continue;
            warned[d.Name] = now;
            due.Add(d);
        }
        return due;
    }
}
