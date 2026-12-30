using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Кнопка панели Капсулы между глазами и значком телефона: открывает «Главную» (погода, плеер, громкость, быстрые
/// кнопки, календарь, ярлыки) над этим доком, повторный щелчок закрывает. Нарисована как значок телефона рядом.
/// </summary>
internal sealed class PanelTile : Border
{
    private static readonly Brush Line = Frozen(Color.FromArgb(230, 255, 255, 255));
    private readonly DockWindow _dock;
    private readonly Border _body;
    private bool _pressed, _wasOpen;

    public PanelTile(DockWindow dock, double size)
    {
        _dock = dock;
        Width = size * 0.8;
        Height = size;
        VerticalAlignment = VerticalAlignment.Bottom;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        ToolTip = "Панель Капсулы: погода, плеер, заметки, ярлыки";

        // окошко с полоской вкладок и плитками — уменьшенная сама панель
        var grid = new Grid { Margin = new Thickness(4) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Cell(int row, int column, int rowSpan, int columnSpan, byte alpha)
        {
            var cell = new Border { CornerRadius = new CornerRadius(1.5), Margin = new Thickness(1), Background = Frozen(Color.FromArgb(alpha, 255, 255, 255)) };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            Grid.SetRowSpan(cell, rowSpan);
            Grid.SetColumnSpan(cell, columnSpan);
            grid.Children.Add(cell);
        }
        Cell(0, 0, 1, 2, 190);
        Cell(1, 0, 2, 1, 90);
        Cell(1, 1, 1, 1, 90);
        Cell(2, 1, 1, 1, 90);

        _body = new Border
        {
            Width = 42,
            Height = 34,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(2),
            BorderBrush = Line,
            Background = new LinearGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x48), Color.FromRgb(0x1C, 0x1C, 0x26), 90),
            Child = grid,
        };
        Child = new Viewbox
        {
            Child = new Grid { Width = 46, Height = 52, Children = { _body } },
            Margin = new Thickness(size * 0.04, size * 0.12, size * 0.04, size * 0.12),
        };

        MouseEnter += (_, _) => _body.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
        MouseLeave += (_, _) => _body.BorderBrush = Line;
        // открыта ли панель, смотрим при нажатии: к отпусканию она могла начать закрываться от потери фокуса
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _pressed = true;
            _wasOpen = OpenHere();
        };
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!_pressed) return;
            _pressed = false;
            App.TogglePanel(_dock, _wasOpen);
        };
        MouseLeave += (_, _) => _pressed = false;

        var menu = new ContextMenu();
        menu.Items.Add(DockWindow.Item("Открыть панель Капсулы", () => App.TogglePanel(_dock, wasOpenHere: false)));
        menu.Items.Add(DockWindow.Item("Центр Капсулы…", () => CenterWindow.Open("control")));
        menu.Items.Add(new Separator());
        menu.Items.Add(DockWindow.Item("Убрать кнопку из дока", () =>
        {
            App.Config.ShowPanelButton = false;
            App.Config.Save();
            App.RebuildDocks();
        }));
        ContextMenu = menu;
    }

    /// <summary>Панель открыта на мониторе этого дока.</summary>
    private bool OpenHere()
    {
        if (!WikarIsland.App.Started || !WikarIsland.App.Panel.IsVisible) return false;
        IntPtr panel = new WindowInteropHelper(WikarIsland.App.Panel).Handle;
        return Native.MonitorFromWindow(panel, Native.MONITOR_DEFAULTTONEAREST) == Native.MonitorFromWindow(new WindowInteropHelper(_dock).Handle, Native.MONITOR_DEFAULTTONEAREST);
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
