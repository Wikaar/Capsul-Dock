using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CapsulDock.Controls;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Плитка виджета в доке. По нажатию над ней открывается окошко с подробностями.</summary>
public abstract class WidgetTile : Border
{
    protected static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    protected readonly double Base;
    private Popup? _popup;
    private DateTime _closedAt;

    protected WidgetTile(double baseSize, double widthFactor)
    {
        Base = baseSize;
        Height = baseSize;
        Width = baseSize * widthFactor;
        VerticalAlignment = VerticalAlignment.Bottom;
        CornerRadius = new CornerRadius(baseSize * 0.24);
        Background = Res<Brush>("TileBrush");
        Cursor = Cursors.Hand;
        ClipToBounds = true;
        MouseEnter += (_, _) => Background = Res<Brush>("TileHoverBrush");
        MouseLeave += (_, _) => Background = Res<Brush>("TileBrush");
    }

    protected static T Res<T>(string key) => (T)Application.Current.Resources[key];

    public bool IsPopupOpen => _popup?.IsOpen == true;

    public void ClosePopup()
    {
        if (_popup != null) _popup.IsOpen = false;
    }

    /// <summary>Отписаться от сервисов — плитку убрали из дока.</summary>
    public virtual void Detach() => ClosePopup();

    /// <summary>Содержимое всплывающего окна (создаётся при каждом открытии).</summary>
    protected abstract UIElement BuildPopup();

    protected virtual void OnPopupClosed() { }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        // окно только что закрылось этим же нажатием — не открываем снова
        if ((DateTime.Now - _closedAt).TotalMilliseconds < 250) return;
        OpenPopup();
    }

    protected void OpenPopup()
    {
        if (_popup == null)
        {
            _popup = new Popup
            {
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                PlacementTarget = this,
                Placement = PlacementMode.Custom,
                CustomPopupPlacementCallback = (popup, target, _) => new[]
                {
                    new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, -popup.Height - 4), PopupPrimaryAxis.Horizontal),
                },
            };
            _popup.Closed += (_, _) =>
            {
                _closedAt = DateTime.Now;
                OnPopupClosed();
            };
        }
        _popup.Child = new Border
        {
            Background = Res<Brush>("PopupBrush"),
            BorderBrush = Res<Brush>("GlassBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16),
            Margin = new Thickness(14),
            Effect = Res<System.Windows.Media.Effects.Effect>("SoftShadow"),
            Child = BuildPopup(),
        }.WithFont();
        _popup.IsOpen = true;
    }

    // ---------- помощники разметки ----------

    protected static TextBlock Text(string text, double size, bool sub = false, FontWeight? weight = null) =>
        LivePanel.Text(text, size, sub, weight);

    protected static Button Glyph(string glyph, Action click, double size = 14) => LivePanel.Glyph(glyph, click, size);
}

internal static class PopupBorderExtensions
{
    public static Border WithFont(this Border b)
    {
        TextElement.SetFontFamily(b, (FontFamily)Application.Current.Resources["UiFont"]);
        TextElement.SetForeground(b, (Brush)Application.Current.Resources["TextBrush"]);
        return b;
    }
}

// =====================================================================================
// Плитки виджетов в доке
// =====================================================================================

public sealed class ClockWidget : WidgetTile
{
    private readonly TextBlock _time;
    private readonly TextBlock _date;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public ClockWidget(double baseSize) : base(baseSize, 1.75)
    {
        _time = Text("", baseSize * 0.34, weight: FontWeights.SemiBold);
        _date = Text("", baseSize * 0.19, sub: true);
        _time.HorizontalAlignment = _date.HorizontalAlignment = HorizontalAlignment.Center;
        Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _time, _date } };
        _timer.Tick += (_, _) => Update();
        _timer.Start();
        Update();
    }

    private void Update()
    {
        DateTime now = DateTime.Now;
        _time.Text = now.ToString("HH:mm", Ru);
        _date.Text = now.ToString("ddd, d MMM", Ru).TrimEnd('.');
    }

    public override void Detach()
    {
        base.Detach();
        _timer.Stop();
    }

    protected override UIElement BuildPopup() => new MonthView();
}

public sealed class WeatherWidget : WidgetTile
{
    private readonly WeatherIcon _icon;
    private readonly TextBlock _temp;

    public WeatherWidget(double baseSize) : base(baseSize, 1.6)
    {
        _icon = new WeatherIcon { Width = baseSize * 0.56, Height = baseSize * 0.56, VerticalAlignment = VerticalAlignment.Center };
        _temp = Text("—", baseSize * 0.32, weight: FontWeights.SemiBold);
        _temp.VerticalAlignment = VerticalAlignment.Center;
        _temp.Margin = new Thickness(baseSize * 0.04, 0, 0, 0);
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _icon, _temp },
        };
        App.Weather.Changed += Update;
        Update();
    }

    public override void Detach()
    {
        base.Detach();
        App.Weather.Changed -= Update;
    }

    private void Update()
    {
        WeatherData? w = App.Weather.Current;
        bool noCity = App.Config.WeatherLat == null;
        _icon.Symbol = w?.Symbol ?? "cloudy";
        _icon.Opacity = w == null ? 0.4 : 1;
        _temp.Text = w == null ? (noCity ? "Город?" : "—") : w.TempText;
        _temp.FontSize = w == null && noCity ? Base * 0.2 : Base * 0.32;
        ToolTip = w == null ? "Погода: нажмите, чтобы выбрать город" : $"{w.City}: {w.Text}";
    }

    protected override UIElement BuildPopup() => new WeatherPanel(withSearch: true);
}

public sealed class MusicWidget : WidgetTile
{
    private readonly Border _cover;
    private readonly TextBlock _title;
    private readonly TextBlock _artist;
    private readonly Button _play;

    public MusicWidget(double baseSize) : base(baseSize, 3.4)
    {
        _cover = new Border
        {
            Width = baseSize * 0.74,
            Height = baseSize * 0.74,
            CornerRadius = new CornerRadius(baseSize * 0.14),
            Background = Res<Brush>("TileHoverBrush"),
            Margin = new Thickness(baseSize * 0.13, 0, baseSize * 0.12, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _title = Text("", baseSize * 0.22, weight: FontWeights.SemiBold);
        _artist = Text("", baseSize * 0.19, sub: true);
        _play = Glyph("\uE768", () => App.Media.PlayPause(), baseSize * 0.26);
        _play.Width = _play.Height = baseSize * 0.62;
        _play.Margin = new Thickness(0, 0, baseSize * 0.08, 0);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _artist } };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(_play, 2);
        grid.Children.Add(_cover);
        grid.Children.Add(texts);
        grid.Children.Add(_play);
        Child = grid;

        App.Media.Changed += Update;
        Update();
    }

    public override void Detach()
    {
        base.Detach();
        App.Media.Changed -= Update;
    }

    private void Update()
    {
        MediaInfo? m = App.Media.Current;
        // нечего показывать — плитка не занимает место в доке
        Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
        if (m == null)
        {
            ClosePopup();
            return;
        }
        _title.Text = m.Title;
        _artist.Text = m.Artist;
        _play.Content = m.IsPlaying ? "\uE769" : "\uE768";
        _cover.Background = m.Cover != null
            ? new ImageBrush(m.Cover) { Stretch = Stretch.UniformToFill }
            : Res<Brush>("TileHoverBrush");
        ToolTip = string.IsNullOrEmpty(m.Artist) ? m.Title : $"{m.Artist} — {m.Title}";
    }

    protected override UIElement BuildPopup() => new MusicPanel();
}

public sealed class SystemWidget : WidgetTile
{
    private readonly Bar[] _bars;

    private sealed class Bar
    {
        public readonly Grid Root = new();
        private readonly Border _fill;
        private readonly double _height;

        public Bar(double baseSize, Color color, string label)
        {
            _height = baseSize * 0.5;
            var track = new Border
            {
                Width = baseSize * 0.14,
                Height = _height,
                CornerRadius = new CornerRadius(baseSize * 0.07),
                Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                ClipToBounds = true,
            };
            _fill = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(baseSize * 0.07),
                Background = new SolidColorBrush(color),
                Height = 0,
            };
            track.Child = _fill;
            var text = LivePanel.Text(label, baseSize * 0.15, sub: true);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.Margin = new Thickness(0, baseSize * 0.04, 0, 0);
            Root.Children.Add(new StackPanel { Children = { track, text } });
        }

        public void Set(double percent) => _fill.Height = Math.Clamp(percent, 0, 100) / 100 * _height;
    }

    public SystemWidget(double baseSize) : base(baseSize, 1.8)
    {
        Color[] c = SystemPanel.Colors;
        _bars = new[] { new Bar(baseSize, c[0], "ЦП"), new Bar(baseSize, c[1], "ОЗУ"), new Bar(baseSize, c[2], "ГП") };
        var grid = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(baseSize * 0.1, 0, baseSize * 0.1, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (Bar b in _bars) grid.Children.Add(b.Root);
        Child = grid;
        App.Stats.Updated += Update;
        Update();
    }

    public override void Detach()
    {
        base.Detach();
        App.Stats.Updated -= Update;
    }

    private void Update()
    {
        SystemStats s = App.Stats;
        _bars[0].Set(s.Cpu);
        _bars[1].Set(s.Ram);
        _bars[2].Set(s.Gpu ?? 0);
        ToolTip = $"Процессор {s.Cpu:0}% · Память {s.Ram:0}%" + (s.Gpu is double g ? $" · Видеокарта {g:0}%" : "");
    }

    protected override UIElement BuildPopup() => new SystemPanel(withVolume: true);
}
