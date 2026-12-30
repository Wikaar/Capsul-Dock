using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Таймер, секундомер и Pomodoro. Отсчёт общий с Капсулой: таймер, поставленный голосом или в её панели,
/// виден и здесь, а поставленный здесь слушается голоса.
/// </summary>
public sealed class TimerWidget : CapsulPanel
{
    private static readonly int[] Presets = { 1, 3, 5, 10, 15, 30, 60 };

    private readonly WidgetTabs _tabs = new(("timer", "Таймер"), ("watch", "Секундомер"), ("pomodoro", "Pomodoro"));
    private readonly TextBlock _time = Text("0:00", 50, weight: FontWeights.Light);
    private readonly TextBlock _label = Text("", 13, sub: true);
    private readonly Meter _meter = new(Color.FromRgb(0x8B, 0x7C, 0xFF));
    private readonly WrapPanel _buttons = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly Grid _customHost;
    private readonly TextBox _custom;
    private readonly StackPanel _laps = new();
    private readonly DispatcherTimer _tick = new();

    private new static FocusTimerService Focus => WikarIsland.App.FocusTimer;
    private static StopwatchService Watch => WikarIsland.App.Stopwatch;

    public TimerWidget()
    {
        Width = 290;
        _time.HorizontalAlignment = HorizontalAlignment.Center;
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _label.Margin = new Thickness(0, 0, 0, 8);
        _custom = WidgetParts.Input("Свои минуты и Enter", out _customHost);
        _custom.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (Minutes(_custom.Text) is not double m) return;
            _custom.Clear();
            Focus.Start(TimeSpan.FromMinutes(m));
        };
        Children.Add(_tabs);
        Children.Add(_time);
        Children.Add(_label);
        Children.Add(_meter);
        Children.Add(_buttons);
        Children.Add(_customHost);
        Children.Add(_laps);
        _tabs.Picked += Refresh;
        _tick.Tick += (_, _) => ShowTime();
    }

    private static double? Minutes(string text) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double m) && m is > 0 and <= 24 * 60 ? m : null;

    protected override void Attach()
    {
        Focus.Changed += Refresh;
        Watch.Changed += Refresh;
        // таймер уже идёт — показать его, а не пустую вкладку
        if (Focus.Active && _tabs.Current != "watch") _tabs.Select(Focus.Pomodoro ? "pomodoro" : "timer");
    }

    protected override void Detach()
    {
        _tick.Stop();
        Focus.Changed -= Refresh;
        Watch.Changed -= Refresh;
    }

    protected override void Render()
    {
        bool watch = _tabs.Current == "watch", pomodoro = _tabs.Current == "pomodoro";
        bool active = !watch && Focus.Active && Focus.Pomodoro == pomodoro;
        _buttons.Children.Clear();
        _laps.Children.Clear();
        _meter.Visibility = watch ? Visibility.Collapsed : Visibility.Visible;
        _customHost.Visibility = !watch && !pomodoro && !active ? Visibility.Visible : Visibility.Collapsed;

        if (watch)
        {
            _label.Text = Watch.Running ? "Идёт" : Watch.Elapsed > TimeSpan.Zero ? "Пауза" : "Секундомер";
            Add(Watch.Running ? "Пауза" : Watch.Elapsed > TimeSpan.Zero ? "Продолжить" : "Пуск", Watch.Toggle, accent: true);
            if (Watch.Running) Add("Круг", Watch.Lap);
            if (Watch.Elapsed > TimeSpan.Zero) Add("Сброс", Watch.Reset);
            for (int i = Watch.Laps.Count - 1; i >= Math.Max(0, Watch.Laps.Count - 5); i--)
            {
                TimeSpan lap = Watch.Laps[i] - (i > 0 ? Watch.Laps[i - 1] : TimeSpan.Zero);
                var row = new DockPanel { Margin = new Thickness(2, 3, 2, 0) };
                TextBlock total = Text(StopwatchService.Format(Watch.Laps[i]), 12.5, sub: true);
                DockPanel.SetDock(total, Dock.Right);
                row.Children.Add(total);
                row.Children.Add(Text($"Круг {i + 1}   {StopwatchService.Format(lap)}", 12.5));
                _laps.Children.Add(row);
            }
        }
        else if (active)
        {
            _label.Text = Focus.Paused ? Focus.Label + " · пауза" : Focus.Label;
            Add(Focus.Paused ? "Продолжить" : "Пауза", Focus.TogglePause, accent: true);
            Add("+1 мин", () => Focus.AddMinutes(1));
            Add("+5 мин", () => Focus.AddMinutes(5));
            Add("Стоп", Focus.Stop);
        }
        else
        {
            // таймер в Капсуле один: новый заменит идущий — предупредить об этом
            string busy = Focus.Active ? $"Сейчас идёт «{Focus.Label}», новый его заменит" : "";
            if (pomodoro)
            {
                AppSettings s = WikarIsland.App.Settings;
                _label.Text = busy.Length > 0 ? busy : $"{s.PomodoroWork} мин работы, {s.PomodoroBreak} мин отдыха";
                Add("Начать", Focus.StartPomodoro, accent: true);
            }
            else
            {
                _label.Text = busy.Length > 0 ? busy : "На сколько минут?";
                foreach (int m in Presets) Add(m.ToString(CultureInfo.InvariantCulture), () => Focus.Start(TimeSpan.FromMinutes(m)));
            }
        }

        ShowTime();
        bool ticking = watch ? Watch.Running : active && !Focus.Paused;
        _tick.Interval = TimeSpan.FromMilliseconds(watch ? 100 : 500);
        if (ticking) _tick.Start();
        else _tick.Stop();
    }

    private void Add(string text, Action click, bool accent = false) => _buttons.Children.Add(WidgetParts.Pill(text, click, accent));

    private void ShowTime()
    {
        if (_tabs.Current == "watch")
        {
            _time.Text = StopwatchService.Format(Watch.Elapsed);
            return;
        }
        bool active = Focus.Active && Focus.Pomodoro == (_tabs.Current == "pomodoro");
        _time.Text = FocusTimerService.Format(active ? Focus.Remaining
            : _tabs.Current == "pomodoro" ? TimeSpan.FromMinutes(WikarIsland.App.Settings.PomodoroWork) : TimeSpan.Zero);
        _meter.Value = active ? Focus.Progress : 0;
    }
}
