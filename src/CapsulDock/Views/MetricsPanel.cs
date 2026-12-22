using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Показатели компьютера в окне Капсулы: процессор, видеокарта, память и температура — компактными строками с графиком.
/// Загрузка и память — из общего счётчика дока, который работает и так. Температура и видеопамять — из датчиков
/// Капсулы раз в пять секунд и только пока окно видно (<see cref="Active"/>).
/// </summary>
public sealed class MetricsPanel : StackPanel
{
    private const string SensorHolder = "capsul-window";
    private const int SensorPeriodMs = 5000;

    private static readonly Color Teal = Color.FromRgb(0x3F, 0xE0, 0xD0);
    private static readonly Color Violet = Color.FromRgb(0xA7, 0x8B, 0xFF);
    private static readonly Color Blue = Color.FromRgb(0x5A, 0xB4, 0xFF);

    private readonly Metric _cpu = new("Процессор", Teal);
    private readonly Metric _gpu = new("Видеокарта", Blue);
    private readonly Metric _ram = new("Память", Violet);
    private readonly StackPanel _temps = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _cpuTemp = Value(), _gpuTemp = Value();
    private readonly Button _enable;
    private bool _active, _sensorsOn;

    public MetricsPanel()
    {
        Children.Add(_cpu);
        Children.Add(_gpu);
        Children.Add(_ram);

        TextBlock title = LivePanel.Text("Температура", 12, sub: true);
        title.Margin = new Thickness(0, 0, 0, 4);
        _temps.Children.Add(title);
        _temps.Children.Add(Line("Процессор", _cpuTemp));
        _temps.Children.Add(Line("Видеокарта", _gpuTemp));
        _enable = new Button
        {
            Content = "Включить датчик…",
            Style = (Style)Application.Current.Resources["PillButton"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = "Температуру процессора Windows отдаёт только помощнику с правами администратора",
        };
        _enable.Click += (_, _) => SystemMonitorService.EnableSensorsInstead?.Invoke();
        _temps.Children.Add(_enable);
        Children.Add(_temps);
    }

    /// <summary>Окно видно и колонка показана. Иначе — ни обновлений, ни опроса датчиков.</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (_active != value)
            {
                _active = value;
                if (value) App.Stats.Updated += Refresh;
                else App.Stats.Updated -= Refresh;
            }
            SyncSensors();
            if (value) Refresh();
        }
    }

    private void SyncSensors()
    {
        bool want = _active && App.Config.CapsulWindow.ShowTemperatures && WikarIsland.App.Started;
        _temps.Visibility = App.Config.CapsulWindow.ShowTemperatures ? Visibility.Visible : Visibility.Collapsed;
        if (want == _sensorsOn) return;
        _sensorsOn = want;
        if (want) WikarIsland.App.SystemMonitor.Start(SensorHolder, SensorPeriodMs);
        else WikarIsland.App.SystemMonitor.Stop(SensorHolder);
    }

    private void Refresh()
    {
        SystemStats s = App.Stats;
        SystemSnapshot? sensors = _sensorsOn ? WikarIsland.App.SystemMonitor.Current : null;
        _cpu.Set(s.Cpu, CapsulWindowRules.Percent(s.Cpu), "");
        _gpu.Set(s.Gpu, CapsulWindowRules.Percent(s.Gpu),
            s.Gpu == null ? "нет данных" : CapsulWindowRules.Memory(sensors?.Gpu?.MemoryUsedGb, sensors?.Gpu?.MemoryTotalGb));
        _ram.Set(s.Ram, CapsulWindowRules.Percent(s.Ram), CapsulWindowRules.Memory(s.RamUsedGb, s.RamTotalGb));
        if (!_sensorsOn) return;
        _cpuTemp.Text = CapsulWindowRules.Degrees(sensors?.Cpu?.Temperature);
        _gpuTemp.Text = CapsulWindowRules.Degrees(sensors?.Gpu?.Temperature);
        // датчики ответили, а температуры процессора нет — подсказываем, где её включить
        _enable.Visibility = sensors != null && sensors.Cpu?.Temperature == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TextBlock Value()
    {
        TextBlock t = LivePanel.Text("—", 13.5, weight: FontWeights.SemiBold);
        t.HorizontalAlignment = HorizontalAlignment.Right;
        return t;
    }

    private static FrameworkElement Line(string name, TextBlock value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(value);
        row.Children.Add(LivePanel.Text(name, 13));
        return row;
    }

    /// <summary>Строка показателя: название, проценты, график последней минуты и подпись.</summary>
    private sealed class Metric : StackPanel
    {
        private readonly TextBlock _value = Value();
        private readonly TextBlock _note = LivePanel.Text("", 11.5, sub: true);
        private readonly Sparkline _line;

        public Metric(string name, Color color)
        {
            Margin = new Thickness(0, 0, 0, 16);
            Children.Add(Line(name, _value));
            _line = new Sparkline(color) { Height = 26, Margin = new Thickness(0, 4, 0, 2) };
            Children.Add(_line);
            Children.Add(_note);
        }

        public void Set(double? percent, string value, string note)
        {
            _value.Text = value;
            _note.Text = note;
            _note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (percent is { } known) _line.Push(known); // нет данных — это не ноль
        }
    }

    /// <summary>График последних значений 0–100. Рисуется только с приходом нового значения.</summary>
    private sealed class Sparkline : FrameworkElement
    {
        private const int Capacity = 40; // около минуты при шаге в полторы секунды
        private readonly double[] _v = new double[Capacity];
        private readonly Pen _pen, _base;
        private readonly Brush _fill;
        private int _count;

        public Sparkline(Color c)
        {
            IsHitTestVisible = false;
            var stroke = new SolidColorBrush(c);
            stroke.Freeze();
            _pen = new Pen(stroke, 1.6) { LineJoin = PenLineJoin.Round };
            _pen.Freeze();
            var track = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
            track.Freeze();
            _base = new Pen(track, 1);
            _base.Freeze();
            _fill = new LinearGradientBrush(Color.FromArgb(56, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
            _fill.Freeze();
        }

        public void Push(double value)
        {
            if (_count == Capacity) Array.Copy(_v, 1, _v, 0, --_count);
            _v[_count++] = Math.Clamp(value, 0, 100);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 4 || h < 4) return;
            dc.DrawLine(_base, new Point(0, h - 0.5), new Point(w, h - 0.5));
            if (_count < 2) return;
            double step = w / (Capacity - 1);
            Point At(int i) => new(w - (_count - 1 - i) * step, h - 1 - _v[i] / 100 * (h - 3));
            Point[] points = Enumerable.Range(0, _count).Select(At).ToArray();

            var area = new StreamGeometry();
            using (StreamGeometryContext g = area.Open())
            {
                g.BeginFigure(new Point(points[0].X, h), true, true);
                g.PolyLineTo(points, false, false);
                g.LineTo(new Point(points[^1].X, h), false, false);
            }
            area.Freeze();
            dc.DrawGeometry(_fill, null, area);

            var line = new StreamGeometry();
            using (StreamGeometryContext g = line.Open())
            {
                g.BeginFigure(points[0], false, false);
                g.PolyLineTo(points, true, true);
            }
            line.Freeze();
            dc.DrawGeometry(null, _pen, line);
        }
    }
}
