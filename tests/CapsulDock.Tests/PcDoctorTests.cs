using System;
using System.Collections.Generic;
using System.Linq;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class PcDoctorTests
{
    private static readonly PcFacts Calm = new()
    {
        Cpu = 12, CpuTemp = 55, Gpu = 5, GpuTemp = 45, RamUsedGb = 14, RamTotalGb = 32, DiskBusy = 3,
        Apps = new[] { new AppLoad("chrome", "Google Chrome", 4, 3.2), new AppLoad("blender", "Blender", 2, 1.1) },
        Drives = new[] { new DriveSpace("C", 200, 930), new DriveSpace("D", 40, 1860) },
    };

    private static List<PcFinding> Find(PcFacts f) => PcDoctor.Diagnose(f, 90, 87);

    [Fact]
    public void Calm_pc_has_no_causes()
    {
        Assert.Empty(Find(Calm));
        string said = PcDoctor.Speak(Calm, Find(Calm));
        Assert.StartsWith("Явной причины", said);
        Assert.Contains("память 14 из 32 гигабайта", said);
    }

    [Fact]
    public void Busy_cpu_names_the_heaviest_app()
    {
        PcFinding f = Assert.Single(Find(Calm with { Cpu = 97, Apps = new[] { new AppLoad("blender", "Blender", 80, 1) } }));
        Assert.Equal(("cpu", "blender"), (f.Kind, f.Process));
        Assert.Contains("Blender: 80%", f.Text);
    }

    [Fact]
    public void Busy_cpu_without_one_heavy_app_blames_nobody()
    {
        PcFinding f = Assert.Single(Find(Calm with { Cpu = 90 }));
        Assert.Equal("", f.Process);
    }

    [Fact]
    public void Full_memory_names_the_biggest_app()
    {
        PcFinding f = Assert.Single(Find(Calm with { RamUsedGb = 30 }));
        Assert.Equal(("memory", "chrome"), (f.Kind, f.Process));
        Assert.Contains("3,2 гигабайта", f.Text);
    }

    [Fact]
    public void Heat_comes_first_and_voice_says_two_causes_at_most()
    {
        List<PcFinding> found = Find(Calm with { CpuTemp = 96, Cpu = 95, RamUsedGb = 31, DiskBusy = 99 });
        Assert.Equal(new[] { "heat", "memory", "cpu", "disk" }, found.Select(x => x.Kind));
        string said = PcDoctor.Speak(Calm, found);
        Assert.Contains("96 градусов", said);
        Assert.DoesNotContain("Диск занят", said);
    }

    [Fact]
    public void Missing_sensors_are_not_a_cause() =>
        Assert.Empty(Find(Calm with { CpuTemp = null, Gpu = null, GpuTemp = null, DiskBusy = null }));

    [Fact]
    public void Full_gpu_is_normal_in_a_game()
    {
        Assert.Contains("Для игры это нормально", Assert.Single(Find(Calm with { Gpu = 99, GameRunning = true })).Text);
        Assert.DoesNotContain("игры", Assert.Single(Find(Calm with { Gpu = 99 })).Text);
    }

    [Fact]
    public void Only_a_full_system_drive_slows_windows()
    {
        Assert.Equal("space", Assert.Single(Find(Calm with { Drives = new[] { new DriveSpace("C", 6, 930) } })).Kind);
        Assert.Empty(Find(Calm with { Drives = new[] { new DriveSpace("C", 200, 930), new DriveSpace("D", 1, 1860) } }));
    }

    [Theory]
    [InlineData("д", "D")]
    [InlineData("C", "C")]
    [InlineData("с", "C")] // русская «с»
    [InlineData("занимает стим", null)]
    public void Drive_letters(string spoken, string? letter) => Assert.Equal(letter, PcDoctor.DriveLetter(spoken));

    [Fact]
    public void Disks_text()
    {
        Assert.Equal("На диске C свободно 200 гигабайт из 930. На диске D свободно 40 гигабайт из 1860.", PcDoctor.Disks(Calm.Drives));
        Assert.Equal("На диске D свободно 40 гигабайт из 1860.", PcDoctor.Disks(Calm.Drives, "D"));
        Assert.Equal("Диска E не вижу.", PcDoctor.Disks(Calm.Drives, "E"));
    }

    [Theory]
    [InlineData(0.3, "310 мегабайт")]
    [InlineData(1, "1 гигабайт")]
    [InlineData(2.14, "2,1 гигабайта")]
    [InlineData(12.4, "12 гигабайт")]
    [InlineData(23, "23 гигабайта")]
    public void Gigabytes(double gb, string text) => Assert.Equal(text, PcDoctor.Gigabytes(gb));

    // ---------- предупреждения ----------

    private static readonly DateTime T0 = new(2026, 12, 23, 12, 0, 0);

    /// <summary>Показания раз в 30 секунд; в ответе — на какой секунде предупредил.</summary>
    private static List<int> Run(HeatWatch w, int from, params double?[] temps) =>
        temps.Select((t, i) => (s: from + i * 30, warn: w.Feed(T0.AddSeconds(from + i * 30), t, 90))).Where(x => x.warn).Select(x => x.s).ToList();

    [Fact]
    public void Heat_warns_once_after_two_minutes() =>
        Assert.Equal(new[] { 120 }, Run(new HeatWatch(), 0, 91, 93, 95, 95, 94, 96, 96, 95));

    [Fact]
    public void Short_spike_resets_the_clock() =>
        Assert.Empty(Run(new HeatWatch(), 0, 91, 93, 95, 80, 94, 96, 96));

    [Fact]
    public void Sleep_resets_the_clock()
    {
        var w = new HeatWatch();
        Assert.Empty(Run(w, 0, 95, 95));
        Assert.Empty(Run(w, 3600, 95, 95));
    }

    [Fact]
    public void Warns_again_only_after_cooling_and_rest()
    {
        var w = new HeatWatch();
        Assert.Single(Run(w, 0, 95, 95, 95, 95, 95));
        Assert.Empty(Run(w, 150, 70, 95, 95, 95, 95, 95));        // остыл, но прошло мало времени
        Assert.Single(Run(w, 2400, 70, 95, 95, 95, 95, 95));      // остыл и отдохнул
        Assert.Empty(Run(w, 9000, 95, 95, 95, 95, 95, 95));       // с тех пор не остывал
    }

    [Fact]
    public void Low_space_is_said_once_in_three_days()
    {
        var warned = new Dictionary<string, DateTime>();
        var drives = new[] { new DriveSpace("C", 8, 930), new DriveSpace("D", 100, 930), new DriveSpace("R", 0.2, 1) };
        Assert.Equal(new[] { "C" }, LowSpace.Due(drives, warned, 15, T0).Select(d => d.Name));
        Assert.Empty(LowSpace.Due(drives, warned, 15, T0.AddDays(1)));
        Assert.Single(LowSpace.Due(drives, warned, 15, T0.AddDays(4)));
    }

    [Fact]
    public void Freed_drive_can_warn_again_at_once()
    {
        var warned = new Dictionary<string, DateTime> { ["C"] = T0 };
        Assert.Empty(LowSpace.Due(new[] { new DriveSpace("C", 60, 930) }, warned, 15, T0.AddHours(1)));
        Assert.Single(LowSpace.Due(new[] { new DriveSpace("C", 9, 930) }, warned, 15, T0.AddHours(2)));
    }
}
