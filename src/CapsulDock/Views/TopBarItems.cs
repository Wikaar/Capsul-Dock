using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Значок справа в верхней панели: нажатие открывает под ним окошко или сразу выполняет действие.</summary>
internal sealed class TopBarItem : WidgetTile
{
    private readonly TextBlock _text;
    private readonly Func<TopBarItem, UIElement>? _popup;
    private readonly Action? _click;

    private TopBarItem(string text, bool glyph, string tip, Func<TopBarItem, UIElement>? popup, Action? click) : base(TopBarWindow.BarHeight - 6, 1)
    {
        _popup = popup;
        _click = click;
        Width = double.NaN;
        VerticalAlignment = VerticalAlignment.Center;
        CornerRadius = new CornerRadius(5);
        Padding = new Thickness(7, 0, 7, 0);
        Background = Brushes.Transparent;
        Cursor = Cursors.Arrow;
        ToolTip = tip.Length > 0 ? tip : null;
        ToolTipService.SetPlacement(this, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        ToolTipService.SetVerticalOffset(this, 6);
        _text = Text(text, glyph ? 14 : 12.5, weight: glyph ? FontWeights.Normal : FontWeights.Medium);
        if (glyph) _text.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _text.VerticalAlignment = VerticalAlignment.Center;
        Child = _text;
    }

    public static TopBarItem Glyphed(string glyph, string tip, Func<TopBarItem, UIElement> popup) => new(glyph, true, tip, popup, null);
    public static TopBarItem Glyphed(string glyph, string tip, Action click) => new(glyph, true, tip, null, click);
    public static TopBarItem Lettered(string text, string tip, Func<TopBarItem, UIElement> popup) => new(text, false, tip, popup, null);
    public static TopBarItem Lettered(string text, string tip, Action click) => new(text, false, tip, null, click);

    protected override Brush IdleBrush => Brushes.Transparent;
    protected override bool OpensDown => true;

    public string Label
    {
        get => _text.Text;
        set { if (_text.Text != value) _text.Text = value; }
    }

    public string Tip
    {
        set { if (!Equals(ToolTip, value)) ToolTip = value; }
    }

    protected override UIElement BuildPopup() => _popup!(this);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_click == null)
        {
            base.OnMouseLeftButtonUp(e);
            return;
        }
        e.Handled = true;
        _click();
    }
}
