using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Виджет на данных Капсулы (таймер, заметки, Steam). Виджеты рабочего стола появляются раньше, чем она запускается,
/// — тогда виджет ждёт её и собирается сам.
/// </summary>
public abstract class CapsulPanel : LivePanel
{
    private readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _attached;

    protected CapsulPanel()
    {
        _wait.Tick += (_, _) =>
        {
            if (!WikarIsland.App.Started) return;
            Subscribe();
            Refresh();
        };
    }

    /// <summary>Капсула работает и виджет видно: подписаться на данные.</summary>
    protected abstract void Attach();
    protected abstract void Detach();
    protected abstract void Render();

    protected sealed override void Subscribe()
    {
        if (!WikarIsland.App.Started)
        {
            _wait.Start();
            return;
        }
        _wait.Stop();
        _attached = true;
        Attach();
    }

    protected sealed override void Unsubscribe()
    {
        _wait.Stop();
        if (!_attached) return;
        _attached = false;
        Detach();
    }

    protected sealed override void Refresh()
    {
        if (_attached) Render();
    }
}

/// <summary>Мелкие детали виджетов: полоска, вкладки, строка-кнопка, поле ввода.</summary>
internal static class WidgetParts
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    /// <summary>Кнопка-пилюля поменьше, чем в окнах: на виджете их несколько в ряд.</summary>
    public static Button Pill(string text, Action click, bool accent = false)
    {
        var b = new Button
        {
            Content = text,
            FontSize = 12.5,
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 0, 6, 6),
            Focusable = false,
            Style = Res<Style>(accent ? "AccentButton" : "PillButton"),
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Любое содержимое, на которое можно нажать: подсветка под мышью, перетаскивание виджета не начинается.</summary>
    public static Button Tap(UIElement content, Action click, string? tip = null, double radius = 10, Thickness? padding = null)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var b = new Button
        {
            Content = content,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = border },
            Background = Brushes.Transparent,
            Padding = padding ?? new Thickness(6, 4, 6, 4),
            Cursor = Cursors.Hand,
            Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = tip,
        };
        b.MouseEnter += (_, _) => b.Background = Res<Brush>("TileBrush");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Поле ввода виджета: щелчок по нему даёт окну фокус (обычно виджет его не держит).</summary>
    public static TextBox Input(string hint, out Grid host)
    {
        var box = new TextBox { Style = Res<Style>("GlassTextBox"), FontSize = 13, Padding = new Thickness(9, 5, 9, 5) };
        var ghost = new TextBlock
        {
            Text = hint,
            FontSize = 13,
            FontFamily = Res<FontFamily>("UiFont"),
            Foreground = Res<Brush>("SubTextBrush"),
            Opacity = 0.75,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        box.TextChanged += (_, _) => ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.PreviewMouseLeftButtonDown += (_, _) => BeginTyping(box);
        host = new Grid();
        host.Children.Add(box);
        host.Children.Add(ghost);
        return box;
    }

    public static void BeginTyping(TextBox box)
    {
        (Window.GetWindow(box) as ITypingHost)?.BeginTyping();
        box.Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            Keyboard.Focus(box);
        }, DispatcherPriority.Input);
    }

    public static TextBlock Note(string text)
    {
        TextBlock t = LivePanel.Text(text, 12.5, sub: true);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    public static ScrollViewer Scroll(UIElement content, double height) => new()
    {
        Height = height,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
        Content = content,
    };

    /// <summary>«только что», «5 мин назад», «вчера», «12 марта».</summary>
    public static string Ago(DateTime at, DateTime now)
    {
        TimeSpan d = now - at;
        if (d < TimeSpan.FromMinutes(1)) return "только что";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} мин назад";
        if (at.Date == now.Date) return $"сегодня, {at:HH:mm}";
        if (at.Date == now.Date.AddDays(-1)) return "вчера";
        return at.ToString(at.Year == now.Year ? "d MMMM" : "d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
    }
}

/// <summary>Полоска «сколько из скольких» шириной с виджет.</summary>
internal sealed class Meter : Grid
{
    private readonly ColumnDefinition _full = new(), _rest = new();

    public Meter(Color color)
    {
        Height = 6;
        var track = new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)) };
        SetColumnSpan(track, 2);
        ColumnDefinitions.Add(_full);
        ColumnDefinitions.Add(_rest);
        Children.Add(track);
        Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(color) });
        Value = 0;
    }

    /// <summary>Доля 0…1.</summary>
    public double Value
    {
        set
        {
            double v = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            _full.Width = new GridLength(v, GridUnitType.Star);
            _rest.Width = new GridLength(1 - v, GridUnitType.Star);
        }
    }
}

/// <summary>Вкладки виджета: выбранная — светлее.</summary>
internal sealed class WidgetTabs : WrapPanel
{
    private readonly List<(string Key, Button Button)> _tabs = new();

    public string Current { get; private set; }

    /// <summary>Вкладку выбрал человек.</summary>
    public event Action? Picked;

    public WidgetTabs(params (string Key, string Title)[] tabs)
    {
        Margin = new Thickness(0, 0, 0, 6);
        Current = tabs[0].Key;
        foreach ((string key, string title) in tabs)
        {
            Button b = WidgetParts.Pill(title, () =>
            {
                Select(key);
                Picked?.Invoke();
            });
            _tabs.Add((key, b));
            Children.Add(b);
        }
        Select(Current);
    }

    public void Select(string key)
    {
        Current = key;
        foreach ((string k, Button b) in _tabs)
        {
            b.Background = k == key ? (Brush)Application.Current.Resources["TileHoverBrush"] : Brushes.Transparent;
            b.Opacity = k == key ? 1 : 0.7;
        }
    }
}
