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

    protected static TextBlock Text(string text, double size, bool sub = false, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        FontFamily = Res<FontFamily>("UiFont"),
        Foreground = Res<Brush>(sub ? "SubTextBrush" : "TextBrush"),
        FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    protected static Button Glyph(string glyph, Action click, double size = 14)
    {
        var b = new Button { Content = glyph, FontSize = size, Style = Res<Style>("RoundButton") };
        b.Click += (_, _) => click();
        return b;
    }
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
// Часы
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
        ToolTip = null;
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

    protected override UIElement BuildPopup() => new MonthView(DateTime.Today);
}

/// <summary>Календарь месяца с листанием.</summary>
internal sealed class MonthView : StackPanel
{
    private DateTime _month;
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };

    public MonthView(DateTime today)
    {
        _month = new DateTime(today.Year, today.Month, 1);
        Width = 280;
        var ru = CultureInfo.GetCultureInfo("ru-RU");

        string full = today.ToString("dddd, d MMMM yyyy", ru);
        Children.Add(new TextBlock
        {
            Text = char.ToUpper(full[0]) + full[1..],
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["SubTextBrush"],
            Margin = new Thickness(2, 0, 0, 10),
        });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var prev = Nav("", -1);
        var next = Nav("", 1);
        DockPanel.SetDock(prev, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        header.Children.Add(prev);
        header.Children.Add(next);
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        header.Children.Add(_title);
        Children.Add(header);

        var week = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 4) };
        foreach (string d in new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" })
            week.Children.Add(new TextBlock
            {
                Text = d, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["SubTextBrush"],
            });
        Children.Add(week);
        Children.Add(_days);
        Render();
    }

    private Button Nav(string glyph, int delta)
    {
        var b = new Button { Content = glyph, FontSize = 11, Style = (Style)Application.Current.Resources["RoundButton"], Width = 28, Height = 28 };
        b.Click += (_, _) =>
        {
            _month = _month.AddMonths(delta);
            Render();
        };
        return b;
    }

    private void Render()
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        string title = ru.DateTimeFormat.GetMonthName(_month.Month);
        _title.Text = char.ToUpper(title[0]) + title[1..] + " " + _month.Year;
        _days.Children.Clear();
        int shift = ((int)_month.DayOfWeek + 6) % 7; // понедельник — первый
        DateTime start = _month.AddDays(-shift);
        for (int i = 0; i < 42; i++)
        {
            DateTime d = start.AddDays(i);
            bool today = d == DateTime.Today;
            bool other = d.Month != _month.Month;
            bool weekend = d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var cell = new Border
            {
                Width = 32,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = today ? (Brush)Application.Current.Resources["AccentBrush"] : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = d.Day.ToString(),
                    FontSize = 13,
                    FontWeight = today ? FontWeights.SemiBold : FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = other ? 0.3 : 1,
                    Foreground = weekend && !today
                        ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A))
                        : (Brush)Application.Current.Resources["TextBrush"],
                },
            };
            _days.Children.Add(cell);
        }
    }
}

// =====================================================================================
// Погода
// =====================================================================================

public sealed class WeatherWidget : WidgetTile
{
    private readonly WeatherIcon _icon;
    private readonly TextBlock _temp;
    private StackPanel? _popupContent;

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
        _icon.Symbol = w?.Symbol ?? "cloudy";
        _icon.Opacity = w == null ? 0.4 : 1;
        _temp.Text = w == null ? (App.Config.WeatherLat == null ? "Город?" : "—") : w.TempText;
        _temp.FontSize = w == null && App.Config.WeatherLat == null ? Base * 0.2 : Base * 0.32;
        ToolTip = w == null ? "Погода: нажмите, чтобы выбрать город" : $"{w.City}: {w.Text}";
        if (IsPopupOpen && _popupContent != null) Fill(_popupContent);
    }

    protected override UIElement BuildPopup()
    {
        _popupContent = new StackPanel { Width = 330 };
        Fill(_popupContent);
        return _popupContent;
    }

    protected override void OnPopupClosed() => _popupContent = null;

    private void Fill(StackPanel p)
    {
        p.Children.Clear();
        WeatherData? w = App.Weather.Current;
        if (w != null)
        {
            p.Children.Add(Text(w.City, 13, sub: true));
            var now = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
            now.Children.Add(new WeatherIcon { Symbol = w.Symbol, Width = 60, Height = 60 });
            var big = Text(w.TempText, 40, weight: FontWeights.Light);
            big.Margin = new Thickness(10, 0, 14, 0);
            big.VerticalAlignment = VerticalAlignment.Center;
            now.Children.Add(big);
            var desc = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            desc.Children.Add(Text(w.Text, 14));
            desc.Children.Add(Text($"Ощущается как {Math.Round(w.Feels):0}°", 12, sub: true));
            now.Children.Add(desc);
            p.Children.Add(now);
            p.Children.Add(Text($"Ветер {w.Wind:0.#} м/с · Влажность {w.Humidity:0}%", 12, sub: true));

            var hours = new UniformGrid { Rows = 1, Columns = 6, Margin = new Thickness(0, 12, 0, 4) };
            foreach (HourForecast h in w.Hours.Take(6))
            {
                var col = new StackPanel();
                var t = Text(h.Time.ToString("HH:mm"), 11, sub: true);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(t);
                col.Children.Add(new WeatherIcon { Symbol = h.Symbol, Width = 26, Height = 26, Margin = new Thickness(0, 3, 0, 3) });
                var v = Text($"{Math.Round(h.Temp):0}°", 13);
                v.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(v);
                hours.Children.Add(col);
            }
            p.Children.Add(hours);

            p.Children.Add(new Border { Height = 1, Background = Res<Brush>("DividerBrush"), Margin = new Thickness(0, 8, 0, 6) });
            foreach (DayForecast d in w.Days.Take(6))
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
                string day = d.Date == DateTime.Today ? "Сегодня" : d.Date.ToString("ddd, d MMM", Ru).TrimEnd('.');
                row.Children.Add(Text(char.ToUpper(day[0]) + day[1..], 13));
                var icon = new WeatherIcon { Symbol = d.Symbol, Width = 22, Height = 22 };
                Grid.SetColumn(icon, 1);
                row.Children.Add(icon);
                var range = Text($"{Math.Round(d.Min):0}° … {Math.Round(d.Max):0}°", 13);
                range.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(range, 2);
                row.Children.Add(range);
                p.Children.Add(row);
            }
        }
        else
        {
            p.Children.Add(Text("Погода", 16, weight: FontWeights.SemiBold));
            p.Children.Add(Text(App.Config.WeatherLat == null ? "Укажите город — погода будет обновляться сама." : "Загружаю…", 12, sub: true));
        }
        p.Children.Add(CitySearch(p));
    }

    /// <summary>Поле «Город»: поиск через геокодер Open-Meteo, выбор из списка.</summary>
    private StackPanel CitySearch(StackPanel owner)
    {
        var box = new TextBox { Style = Res<Style>("GlassTextBox"), Text = "" };
        var find = new Button { Content = "Найти", Style = Res<Style>("PillButton"), Margin = new Thickness(8, 0, 0, 0) };
        var results = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(find, Dock.Right);
        row.Children.Add(find);
        row.Children.Add(box);

        async void Search()
        {
            string q = box.Text.Trim();
            if (q.Length < 2) return;
            results.Children.Clear();
            results.Children.Add(Text("Ищу…", 12, sub: true));
            try
            {
                var found = await WeatherService.SearchAsync(q);
                results.Children.Clear();
                if (found.Count == 0) results.Children.Add(Text("Ничего не найдено", 12, sub: true));
                foreach (CityResult c in found)
                {
                    var pick = new Button
                    {
                        Content = c.Full,
                        Style = Res<Style>("PillButton"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 2, 0, 2),
                    };
                    pick.Click += async (_, _) =>
                    {
                        App.Config.WeatherCity = c.Name;
                        App.Config.WeatherLat = c.Lat;
                        App.Config.WeatherLon = c.Lon;
                        App.Config.Save();
                        results.Children.Clear();
                        await App.Weather.RefreshAsync();
                    };
                    results.Children.Add(pick);
                }
            }
            catch (Exception ex)
            {
                results.Children.Clear();
                results.Children.Add(Text("Нет связи: " + ex.Message, 12, sub: true));
            }
        }

        find.Click += (_, _) => Search();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Search();
        };
        var panel = new StackPanel();
        panel.Children.Add(Text(App.Config.WeatherCity == null ? "Город" : "Другой город", 12, sub: true));
        panel.Children[0].SetValue(MarginProperty, new Thickness(0, 12, 0, 0));
        row.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(row);
        panel.Children.Add(results);
        return panel;
    }
}

// =====================================================================================
// Музыка
// =====================================================================================

public sealed class MusicWidget : WidgetTile
{
    private readonly Border _cover;
    private readonly TextBlock _title;
    private readonly TextBlock _artist;
    private readonly Button _play;
    private StackPanel? _popupContent;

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
        _play = Glyph("", () => App.Media.PlayPause(), baseSize * 0.26);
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
        _play.Content = m.IsPlaying ? "" : "";
        _cover.Background = m.Cover != null
            ? new ImageBrush(m.Cover) { Stretch = Stretch.UniformToFill }
            : Res<Brush>("TileHoverBrush");
        ToolTip = string.IsNullOrEmpty(m.Artist) ? m.Title : $"{m.Artist} — {m.Title}";
        if (IsPopupOpen && _popupContent != null) Fill(_popupContent);
    }

    protected override UIElement BuildPopup()
    {
        _popupContent = new StackPanel { Width = 240 };
        Fill(_popupContent);
        return _popupContent;
    }

    protected override void OnPopupClosed() => _popupContent = null;

    private void Fill(StackPanel p)
    {
        p.Children.Clear();
        MediaInfo? m = App.Media.Current;
        if (m == null) return;
        p.Children.Add(new Border
        {
            Width = 208,
            Height = 208,
            CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = m.Cover != null ? new ImageBrush(m.Cover) { Stretch = Stretch.UniformToFill } : Res<Brush>("TileBrush"),
        });
        var title = Text(m.Title, 15, weight: FontWeights.SemiBold);
        title.Margin = new Thickness(0, 12, 0, 0);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        p.Children.Add(title);
        var artist = Text(m.Artist, 13, sub: true);
        artist.HorizontalAlignment = HorizontalAlignment.Center;
        p.Children.Add(artist);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        controls.Children.Add(Big(Glyph("", () => App.Media.Previous(), 18)));
        controls.Children.Add(Big(Glyph(m.IsPlaying ? "" : "", () => App.Media.PlayPause(), 22)));
        controls.Children.Add(Big(Glyph("", () => App.Media.Next(), 18)));
        p.Children.Add(controls);
    }

    private static Button Big(Button b)
    {
        b.Width = b.Height = 48;
        b.Margin = new Thickness(6, 0, 6, 0);
        return b;
    }
}

// =====================================================================================
// Система
// =====================================================================================

public sealed class SystemWidget : WidgetTile
{
    private readonly Bar[] _bars;
    private StackPanel? _popupContent;
    private TextBlock? _cpuText, _ramText, _gpuText, _netText;
    private Rectangle? _cpuFill, _ramFill, _gpuFill;

    private static readonly Color CpuColor = Color.FromRgb(0x5E, 0xA0, 0xFF);
    private static readonly Color RamColor = Color.FromRgb(0xA7, 0x78, 0xFF);
    private static readonly Color GpuColor = Color.FromRgb(0xFF, 0x9F, 0x43);

    private sealed class Bar
    {
        public readonly Grid Root = new();
        public readonly Border Fill;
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
            Fill = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(baseSize * 0.07),
                Background = new SolidColorBrush(color),
                Height = 0,
            };
            track.Child = Fill;
            var text = Text(label, baseSize * 0.15, sub: true);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.Margin = new Thickness(0, baseSize * 0.04, 0, 0);
            Root.Children.Add(new StackPanel { Children = { track, text } });
        }

        public void Set(double percent) => Fill.Height = Math.Clamp(percent, 0, 100) / 100 * _height;
    }

    public SystemWidget(double baseSize) : base(baseSize, 1.8)
    {
        _bars = new[] { new Bar(baseSize, CpuColor, "ЦП"), new Bar(baseSize, RamColor, "ОЗУ"), new Bar(baseSize, GpuColor, "ГП") };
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

        if (_popupContent == null) return;
        SetRow(_cpuText, _cpuFill, s.Cpu, $"{s.Cpu:0}%");
        SetRow(_ramText, _ramFill, s.Ram, $"{s.RamUsedGb:0.0} / {s.RamTotalGb:0.0} ГБ");
        SetRow(_gpuText, _gpuFill, s.Gpu ?? 0, s.Gpu is double gg ? $"{gg:0}%" : "нет данных");
        if (_netText != null) _netText.Text = $"↓ {SystemStats.Speed(s.Down)}   ↑ {SystemStats.Speed(s.Up)}";
    }

    private const double RowBarWidth = 260;

    private static void SetRow(TextBlock? text, Rectangle? fill, double percent, string value)
    {
        if (text != null) text.Text = value;
        if (fill != null) fill.Width = Math.Clamp(percent, 0, 100) / 100 * RowBarWidth;
    }

    protected override UIElement BuildPopup()
    {
        var p = new StackPanel { Width = RowBarWidth };
        (_cpuText, _cpuFill) = Row(p, "Процессор", CpuColor);
        (_ramText, _ramFill) = Row(p, "Память", RamColor);
        (_gpuText, _gpuFill) = Row(p, "Видеокарта", GpuColor);

        var net = Text("Сеть", 12, sub: true);
        net.Margin = new Thickness(0, 12, 0, 2);
        p.Children.Add(net);
        _netText = Text("", 14);
        p.Children.Add(_netText);

        // громкость системы
        var volTitle = Text("Громкость", 12, sub: true);
        volTitle.Margin = new Thickness(0, 14, 0, 4);
        p.Children.Add(volTitle);
        var volRow = new DockPanel();
        var mute = Glyph(App.Stats.Muted ? "" : "", () => { }, 15);
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = App.Stats.Volume ?? 0, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        var value = Text($"{slider.Value:0}", 13);
        value.Width = 30;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        mute.Click += (_, _) =>
        {
            App.Stats.Muted = !App.Stats.Muted;
            mute.Content = App.Stats.Muted ? "" : "";
        };
        slider.ValueChanged += (_, e) =>
        {
            App.Stats.Volume = e.NewValue;
            value.Text = $"{e.NewValue:0}";
        };
        DockPanel.SetDock(mute, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        volRow.Children.Add(mute);
        volRow.Children.Add(value);
        volRow.Children.Add(slider);
        p.Children.Add(volRow);
        if (App.Stats.Volume == null) volRow.IsEnabled = false;

        _popupContent = p;
        Update();
        return p;
    }

    protected override void OnPopupClosed()
    {
        _popupContent = null;
        _cpuText = _ramText = _gpuText = _netText = null;
        _cpuFill = _ramFill = _gpuFill = null;
    }

    private static (TextBlock value, Rectangle fill) Row(StackPanel p, string name, Color color)
    {
        var head = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
        var value = Text("", 13);
        DockPanel.SetDock(value, Dock.Right);
        head.Children.Add(value);
        head.Children.Add(Text(name, 13));
        p.Children.Add(head);
        var track = new Grid { Height = 6 };
        track.Children.Add(new Rectangle { RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)) });
        var fill = new Rectangle { RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Children.Add(fill);
        p.Children.Add(track);
        return (value, fill);
    }
}
