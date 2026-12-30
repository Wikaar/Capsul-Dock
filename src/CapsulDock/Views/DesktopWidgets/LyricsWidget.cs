using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Services;
using Lyrics = WikarIsland.Services.Lyrics;
using LyricsService = WikarIsland.Services.LyricsService;
using MediaInfo = WikarIsland.Services.MediaInfo;
using SpectrumService = WikarIsland.Services.SpectrumService;

namespace CapsulDock.Views;

/// <summary>Текст песни строка за строкой и столбики под настоящий звук. На паузе ничего не рисует.</summary>
public sealed class LyricsWidget : CapsulPanel, IFlexWidget
{
    private const double DefaultHeight = 190, Rest = 110;
    /// <summary>Кадр столбиков; без них — как часто искать текущую строку.</summary>
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(45), Line = TimeSpan.FromMilliseconds(300);

    private readonly TextBlock _title = Text("", 15, weight: FontWeights.SemiBold);
    private readonly TextBlock _artist = Text("", 12.5, sub: true);
    private readonly StackPanel _lines = new();
    private readonly ScrollViewer _scroll;
    private readonly SpectrumBars _bars = new() { Height = 46, Margin = new Thickness(0, 10, 0, 0) };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    private Lyrics? _lyrics;
    private string _key = "", _state = "";
    private int _index = -2;
    private bool _spectrum;

    public LyricsWidget()
    {
        Width = 340;
        Children.Add(_title);
        Children.Add(_artist);
        _scroll = WidgetParts.Scroll(_lines, DefaultHeight);
        _scroll.Margin = new Thickness(0, 10, 0, 0);
        Children.Add(_scroll);
        Children.Add(_bars);
        _timer.Tick += (_, _) => Step();
    }

    public void FitHeight(double height)
    {
        _scroll.Height = height > 0 ? Math.Max(60, height - Rest) : DefaultHeight;
        _index = -2;
    }

    protected override void Attach() => App.Media.TrackChanged += Refresh;

    protected override void Detach()
    {
        App.Media.TrackChanged -= Refresh;
        _timer.Stop();
        Listen(false);
    }

    private void Listen(bool on)
    {
        if (on == _spectrum) return;
        _spectrum = on;
        if (on) WikarIsland.App.Spectrum.Start(this);
        else WikarIsland.App.Spectrum.Stop(this);
    }

    protected override void Render()
    {
        MediaInfo? m = App.Media.Current;
        _title.Text = m?.Title ?? "Сейчас ничего не играет";
        _artist.Text = m?.Artist ?? "";
        _artist.Visibility = _artist.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        string key = m == null ? "" : LyricsService.Key(m.Title, m.Artist);
        if (key != _key)
        {
            _key = key;
            _lyrics = null;
            Show(m == null ? "" : "Ищу текст…");
            if (m != null) _ = FindAsync(m, key);
        }

        // «выключен» в настройках Капсулы выключает столбики и здесь
        string mode = WikarIsland.App.Settings.Visualizer;
        bool playing = m is { IsPlaying: true };
        bool bars = playing && mode != "off";
        _bars.Visibility = mode == "off" ? Visibility.Collapsed : Visibility.Visible;
        _bars.Color = m?.Accent ?? Res<SolidColorBrush>("AccentBrush").Color;
        Listen(bars && mode == "spectrum");
        _timer.Interval = bars ? Frame : Line;
        if (playing) _timer.Start();
        else
        {
            _timer.Stop();
            _bars.Rest();
        }
        Step();
    }

    private async System.Threading.Tasks.Task FindAsync(MediaInfo m, string key)
    {
        Lyrics? found = null;
        try
        {
            found = await LyricsService.GetAsync(m.Title, m.Artist, m.Duration);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        if (_key != key) return; // уже другая песня
        _lyrics = found;
        Show(found == null ? "Текст этой песни не нашёлся." : "");
        if (Live) Step();
    }

    private void Show(string state)
    {
        _state = state;
        _index = -2;
        _lines.Children.Clear();
        _scroll.ScrollToTop();
        if (state.Length > 0) _lines.Children.Add(WidgetParts.Note(state));
        else if (_lyrics is { IsSynced: false } plain)
        {
            TextBlock text = Text(plain.Plain, 14);
            text.TextWrapping = TextWrapping.Wrap;
            text.TextTrimming = TextTrimming.None;
            text.LineHeight = 22;
            _lines.Children.Add(text);
        }
        else if (_lyrics != null)
            foreach ((_, string line) in _lyrics.Synced)
            {
                TextBlock t = Text(line, 15);
                t.TextWrapping = TextWrapping.Wrap;
                t.TextTrimming = TextTrimming.None;
                t.Margin = new Thickness(0, 4, 0, 4);
                t.Opacity = 0.4;
                _lines.Children.Add(t);
            }
    }

    private void Step()
    {
        if (App.Media.Current is not { } m) return;
        if (_bars.IsVisible && m.IsPlaying && WikarIsland.App.Settings.Visualizer != "off")
            _bars.Update(_spectrum && WikarIsland.App.Spectrum.Live ? WikarIsland.App.Spectrum.FineLevels() : null);

        if (_lyrics is not { IsSynced: true } l || _state.Length > 0) return;
        int index = l.IndexAt(m.LivePosition);
        if (index == _index) return;
        if (_index >= 0 && _index < _lines.Children.Count) Mark((TextBlock)_lines.Children[_index], false);
        _index = index;
        if (index < 0 || index >= _lines.Children.Count)
        {
            _scroll.ScrollToTop();
            return;
        }
        var current = (TextBlock)_lines.Children[index];
        Mark(current, true);
        // поющаяся строка — посередине
        _lines.UpdateLayout();
        double y = current.TranslatePoint(new Point(0, current.ActualHeight / 2), _lines).Y;
        _scroll.ScrollToVerticalOffset(y - _scroll.ActualHeight / 2);
    }

    private static void Mark(TextBlock line, bool current) => line.Opacity = current ? 1 : 0.4;
}

/// <summary>Столбики спектра одним рисунком (без десятков элементов и их раскладки в каждом кадре).</summary>
internal sealed class SpectrumBars : FrameworkElement
{
    private readonly double[] _levels = new double[SpectrumService.FineBands];
    private readonly double[] _drawn = new double[SpectrumService.FineBands];
    private Brush _brush = Brushes.White;
    private Color _color = Colors.White;

    public SpectrumBars() => IsHitTestVisible = false;

    public Color Color
    {
        set
        {
            if (value == _color) return;
            _color = value;
            _brush = new LinearGradientBrush(value, Color.FromArgb(0x70, value.R, value.G, value.B), 90);
            _brush.Freeze();
            InvalidateVisual();
        }
    }

    /// <param name="levels">Уровни полос; null — звук не ловится, столбики просто покачиваются.</param>
    public void Update(float[]? levels)
    {
        double t = Environment.TickCount64 / 1000.0;
        for (int i = 0; i < _levels.Length; i++)
            _levels[i] = levels != null ? levels[i] : 0.32 + 0.24 * Math.Sin(t * (3.1 + i % 5 * 0.7) + i * 1.7);
        Redraw();
    }

    public void Rest()
    {
        Array.Clear(_levels);
        Redraw();
    }

    private void Redraw()
    {
        // тишина между песнями: рисунок тот же — кадр не тратим
        if (_levels.Zip(_drawn).All(p => Math.Abs(p.First - p.Second) < 0.004)) return;
        _levels.CopyTo(_drawn, 0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double step = ActualWidth / _drawn.Length, w = Math.Max(1, step * 0.62);
        for (int i = 0; i < _drawn.Length; i++)
        {
            double h = Math.Max(3, _drawn[i] * ActualHeight);
            dc.DrawRoundedRectangle(_brush, null, new Rect(i * step + (step - w) / 2, ActualHeight - h, w, h), Math.Min(w / 2, 3), Math.Min(w / 2, 3));
        }
    }
}
