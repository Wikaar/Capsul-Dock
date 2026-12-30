using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Свободное место на дисках и самые тяжёлые программы (по процессору или по памяти).</summary>
public sealed class DisksWidget : LivePanel
{
    private const int TopCount = 5, DisksEvery = 10; // диски — раз в 30 секунд, процессы — раз в 3
    private static readonly Color Calm = Color.FromRgb(0x5E, 0xA0, 0xFF), Full = Color.FromRgb(0xFF, 0x6B, 0x6B);

    private sealed record Disk(string Root, string Label, long Free, long Total);

    private readonly StackPanel _disks = new();
    private readonly StackPanel _programs = new();
    private readonly WidgetTabs _sort = new(("cpu", "Процессор"), ("ram", "Память"));
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private List<ProcessSample>? _before;
    private List<ProgramLoad> _loads = new();
    private long _takenAt;
    private int _tick;
    private bool _busy;

    public DisksWidget()
    {
        Width = 300;
        Children.Add(_disks);
        TextBlock title = Text("Самые тяжёлые программы", 12, sub: true);
        title.Margin = new Thickness(0, 12, 0, 6);
        Children.Add(title);
        Children.Add(_sort);
        Children.Add(_programs);
        _sort.Picked += ShowPrograms;
        _timer.Tick += (_, _) => Refresh();
    }

    protected override void Subscribe()
    {
        _tick = 0;
        _before = null; // пока виджет спал, прошло неизвестно сколько — загрузку считаем заново
        _timer.Start();
    }

    protected override void Unsubscribe() => _timer.Stop();

    protected override async void Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            bool withDisks = _tick++ % DisksEvery == 0;
            List<ProcessSample>? before = _before;
            long since = _takenAt;
            (List<ProcessSample> now, long at, List<ProgramLoad> loads, List<Disk>? disks) = await Task.Run(() =>
            {
                List<ProcessSample> taken = ProcessSnapshot.Take();
                long stamp = Stopwatch.GetTimestamp();
                List<ProgramLoad> all = ProcessRank.Group(before, taken, Stopwatch.GetElapsedTime(since, stamp).Ticks, Environment.ProcessorCount);
                return (taken, stamp, all, withDisks ? ReadDisks() : null);
            });
            if (!Live) return;
            (_before, _takenAt, _loads) = (now, at, loads);
            if (disks != null) ShowDisks(disks);
            ShowPrograms();
            // первый снимок загрузку процессора не показывает — второй берём быстрее обычного
            _timer.Interval = TimeSpan.FromSeconds(before == null ? 1 : 3);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            _timer.Stop();
            _programs.Children.Clear();
            _programs.Children.Add(WidgetParts.Note("Не получилось прочитать список процессов."));
        }
        finally
        {
            _busy = false;
        }
    }

    private static List<Disk> ReadDisks()
    {
        var list = new List<Disk>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady || d.TotalSize <= 0) continue;
                list.Add(new Disk(d.Name, d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // диск вынули или он закрыт BitLocker
            }
        }
        return list;
    }

    private void ShowDisks(List<Disk> disks)
    {
        _disks.Children.Clear();
        foreach (Disk d in disks)
        {
            double used = 1 - (double)d.Free / d.Total;
            var row = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            TextBlock free = Text($"свободно {ProcessRank.Size(d.Free)}", 12.5, sub: true);
            free.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(free, Dock.Right);
            head.Children.Add(free);
            head.Children.Add(Text(d.Label.Length > 0 ? $"{d.Root.TrimEnd('\\')} {d.Label}" : d.Root.TrimEnd('\\'), 13));
            row.Children.Add(head);
            row.Children.Add(new Meter(used > 0.9 ? Full : Calm) { Value = used });
            _disks.Children.Add(WidgetParts.Tap(row, () => UI.Launch(d.Root), $"Занято {ProcessRank.Size(d.Total - d.Free)} из {ProcessRank.Size(d.Total)}. Нажмите, чтобы открыть", padding: new Thickness(4, 5, 4, 7)));
        }
    }

    private void ShowPrograms()
    {
        bool memory = _sort.Current == "ram";
        _programs.Children.Clear();
        foreach (ProgramLoad p in ProcessRank.Top(_loads, memory, TopCount))
        {
            var row = new Grid { Margin = new Thickness(4, 3, 4, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            TextBlock name = Text(p.Count > 1 ? $"{p.Name} ({p.Count})" : p.Name, 13);
            name.ToolTip = p.Count > 1 ? $"{p.Name}: процессов — {p.Count}" : p.Name;
            TextBlock cpu = Text(string.Create(Ru, $"{p.CpuPercent:0.0}%"), 12.5, sub: memory);
            TextBlock ram = Text(ProcessRank.Size(p.Memory), 12.5, sub: !memory);
            cpu.TextAlignment = ram.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(cpu, 1);
            Grid.SetColumn(ram, 2);
            row.Children.Add(name);
            row.Children.Add(cpu);
            row.Children.Add(ram);
            _programs.Children.Add(row);
        }
    }
}
