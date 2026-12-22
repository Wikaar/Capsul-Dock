using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CapsulDock.Services;
using Windows.Devices.Radios;

namespace CapsulDock.Views;

/// <summary>«Пункт управления» верхней панели: Wi-Fi, Bluetooth, тема, микрофон Капсулы, яркость, громкость, музыка.</summary>
internal sealed class ControlCenterPanel : StackPanel
{
    private readonly Action _close;

    public ControlCenterPanel(MonitorInfo monitor, Action close)
    {
        _close = close;
        Width = 300;
        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-4, -4, -4, 4) };
        tiles.Children.Add(RadioTile("\uE701", "Wi-Fi", RadioKind.WiFi, "ms-settings:network-wifi"));
        tiles.Children.Add(RadioTile("\uE702", "Bluetooth", RadioKind.Bluetooth, "ms-settings:bluetooth"));

        Tile theme = new("\uE793", "Тёмная тема");
        theme.Set(WindowsTheme.Dark, WindowsTheme.Dark ? "Включена" : "Выключена");
        theme.Click += () =>
        {
            bool dark = !WindowsTheme.Dark;
            WindowsTheme.Dark = dark;
            theme.Set(dark, dark ? "Включена" : "Выключена");
        };
        tiles.Children.Add(theme);

        Tile mic = new("\uE720", "Микрофон Капсулы");
        void Mic()
        {
            bool started = WikarIsland.App.Started, on = started && !WikarIsland.App.Settings.MicMuted;
            mic.Set(on, !started ? "Капсула не запущена" : on ? "Слушает" : "Выключен");
            mic.IsEnabled = started;
        }
        Mic();
        mic.Click += () =>
        {
            WikarIsland.App.Voice.SetMuted(!WikarIsland.App.Settings.MicMuted);
            Mic();
        };
        tiles.Children.Add(mic);
        Children.Add(tiles);

        AddBrightness(monitor);
        AddVolume();

        if (App.Media.Current != null)
            Children.Add(new Border
            {
                Margin = new Thickness(0, 12, 0, 0),
                Padding = new Thickness(0, 12, 0, 0),
                BorderThickness = new Thickness(0, 1, 0, 0),
                BorderBrush = Res<Brush>("DividerBrush"),
                Child = new MusicPanel(150) { HorizontalAlignment = HorizontalAlignment.Center },
            });

        var links = new WrapPanel { Margin = new Thickness(0, 12, 0, -6) };
        links.Children.Add(Pill("Ночной свет", "ms-settings:nightlight"));
        links.Children.Add(Pill("Экран", "ms-settings:display"));
        links.Children.Add(Pill("Звук", "ms-settings:sound"));
        Children.Add(links);
    }

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    private Tile RadioTile(string glyph, string title, RadioKind kind, string settings)
    {
        var tile = new Tile(glyph, title);
        tile.Set(false, "…");
        async Task Refresh()
        {
            Radio? r = await WikarIsland.Services.RadioService.FindAsync(kind);
            tile.IsEnabled = r != null;
            bool on = r?.State == RadioState.On;
            tile.Set(on, r == null ? "Нет на этом ПК" : on ? "Включён" : "Выключен");
        }
        tile.Click += async () =>
        {
            await WikarIsland.Services.RadioService.ToggleAsync(kind);
            await Refresh();
        };
        tile.MouseRightButtonUp += (_, _) =>
        {
            _close();
            UI.Launch(settings);
        };
        tile.ToolTip = "Щелчок — включить или выключить, правый щелчок — параметры";
        _ = Refresh();
        return tile;
    }

    private async void AddBrightness(MonitorInfo monitor)
    {
        // место занимаем сразу, а показываем, когда монитор ответит
        var holder = new ContentControl { Focusable = false };
        Children.Add(holder);
        double? now = await MonitorBrightness.GetAsync(monitor.Handle);
        if (now is not double value) return;
        holder.Content = SliderRow("\uE706", "Яркость этого монитора", value, v => MonitorBrightness.Set(monitor.Handle, v), null);
    }

    private void AddVolume()
    {
        if (App.Stats.Volume is not double v) return;
        Children.Add(SliderRow(TopBarRules.VolumeGlyph(v, App.Stats.Muted), "Громкость", v, x => App.Stats.Volume = x, b =>
        {
            App.Stats.Muted = !App.Stats.Muted;
            b.Content = TopBarRules.VolumeGlyph(App.Stats.Volume, App.Stats.Muted);
        }));
    }

    private static FrameworkElement SliderRow(string glyph, string tip, double value, Action<double> changed, Action<Button>? click)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), ToolTip = tip };
        Button icon = LivePanel.Glyph(glyph, () => { }, 15);
        if (click != null) icon.Click += (_, _) => click(icon);
        else icon.IsHitTestVisible = false;
        var number = LivePanel.Text($"{value:0}", 13);
        number.Width = 30;
        number.TextAlignment = TextAlignment.Right;
        number.VerticalAlignment = VerticalAlignment.Center;
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = value, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        slider.ValueChanged += (_, e) =>
        {
            number.Text = $"{e.NewValue:0}";
            changed(e.NewValue);
        };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(number);
        row.Children.Add(slider);
        return row;
    }

    private Button Pill(string text, string link)
    {
        var b = new Button { Content = text, Style = Res<Style>("PillButton"), Margin = new Thickness(0, 0, 6, 6) };
        b.Click += (_, _) =>
        {
            _close();
            UI.Launch(link);
        };
        return b;
    }

    /// <summary>Плитка-переключатель: значок в кружке, название и состояние.</summary>
    private sealed class Tile : Border
    {
        private readonly Border _circle;
        private readonly TextBlock _state = LivePanel.Text("", 11, sub: true);

        public event Action? Click;

        public Tile(string glyph, string title)
        {
            var icon = LivePanel.Text(glyph, 14);
            icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            _circle = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = icon, Margin = new Thickness(0, 0, 8, 0) };
            var name = LivePanel.Text(title, 12.5, weight: FontWeights.SemiBold);
            name.TextWrapping = TextWrapping.Wrap;
            name.TextTrimming = TextTrimming.None;
            _state.TextWrapping = TextWrapping.Wrap;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, _state } };
            var row = new DockPanel();
            DockPanel.SetDock(_circle, Dock.Left);
            row.Children.Add(_circle);
            row.Children.Add(text);
            Child = row;
            Margin = new Thickness(4);
            Padding = new Thickness(9);
            MinHeight = 52;
            CornerRadius = new CornerRadius(12);
            Background = Res<Brush>("TileBrush");
            Cursor = Cursors.Hand;
            MouseEnter += (_, _) => Background = Res<Brush>("TileHoverBrush");
            MouseLeave += (_, _) => Background = Res<Brush>("TileBrush");
            MouseLeftButtonUp += (_, _) => Click?.Invoke();
            IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.5;
        }

        public void Set(bool on, string state)
        {
            _circle.Background = Res<Brush>(on ? "AccentBrush" : "TileHoverBrush");
            _state.Text = state;
        }
    }
}
