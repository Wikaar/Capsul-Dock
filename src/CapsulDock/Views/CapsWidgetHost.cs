using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Виджеты на Капс-экране: те же панели, что у виджетов рабочего стола, в стеклянных карточках на холсте.
/// Перетаскиваются мышью (не за кнопки и ползунки), положение — в долях экрана; ПКМ по виджету —
/// «Закрепить / Убрать», ПКМ по пустому месту — «Добавить виджет ▸».
/// </summary>
public sealed class CapsWidgetHost
{
    private readonly Canvas _layer;
    private readonly CapsScreenConfig _cfg;
    private readonly Dictionary<CapsWidgetPlacement, Border> _cards = new();

    // перетаскивание
    private Border? _drag;
    private Point _dragStart;
    private double _dragLeft, _dragTop;
    private bool _moved;

    public CapsWidgetHost(Canvas layer, CapsScreenConfig cfg)
    {
        _layer = layer;
        _cfg = cfg;
        _layer.SizeChanged += (_, _) => PositionAll();
    }

    /// <summary>Пересоздать все карточки по настройкам.</summary>
    public void Rebuild()
    {
        _layer.Children.Clear();
        _cards.Clear();
        foreach (CapsWidgetPlacement p in _cfg.Widgets.ToList()) AddCard(p);
    }

    /// <summary>Меню пустого места: «Добавить виджет ▸» (уже стоящие виды — неактивны).</summary>
    public ContextMenu BuildAddMenu()
    {
        var menu = new ContextMenu();
        var add = new MenuItem { Header = "Добавить виджет" };
        menu.Items.Add(add);
        menu.Opened += (_, _) =>
        {
            add.Items.Clear();
            foreach ((string kind, string title) in WidgetFactory.Kinds)
            {
                var item = new MenuItem { Header = title, IsEnabled = _cfg.Widgets.All(w => w.Kind != kind) };
                item.Click += (_, _) => Add(kind);
                add.Items.Add(item);
            }
        };
        return menu;
    }

    private void Add(string kind)
    {
        if (!CapsLayout.TryAdd(_cfg.Widgets, kind, out CapsWidgetPlacement placed)) return;
        App.Config.Save();
        AddCard(placed);
    }

    private void Remove(CapsWidgetPlacement p)
    {
        if (!CapsLayout.Remove(_cfg.Widgets, p.Kind)) return;
        App.Config.Save();
        if (_cards.Remove(p, out Border? card)) _layer.Children.Remove(card);
    }

    private void AddCard(CapsWidgetPlacement p)
    {
        UIElement content;
        try
        {
            content = WidgetFactory.Build(p.Kind);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            return;
        }
        var card = new Border
        {
            Padding = new Thickness(18),
            CornerRadius = new CornerRadius(20),
            Background = (Brush)Application.Current.Resources["GlassBrush"],
            BorderBrush = (Brush)Application.Current.Resources["GlassBorderBrush"],
            BorderThickness = new Thickness(1),
            Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["SoftShadow"],
            Child = content,
            Tag = p,
        };
        card.ContextMenu = CardMenu(p);
        // кнопки и ползунки сами помечают нажатие обработанным — сюда доходят только нажатия по «телу» карточки
        card.MouseLeftButtonDown += (_, e) => StartDrag(card, p, e);
        card.MouseMove += (_, e) => DoDrag(card, e);
        card.MouseLeftButtonUp += (_, e) => EndDrag(card, p, e);
        card.LostMouseCapture += (_, _) => { if (ReferenceEquals(_drag, card)) EndDrag(card, p, null); };
        // размер известен только после разметки — тогда и прижимаем к краям
        card.SizeChanged += (_, _) => Position(card, p);
        _cards[p] = card;
        _layer.Children.Add(card);
        Position(card, p);
    }

    private ContextMenu CardMenu(CapsWidgetPlacement p)
    {
        var menu = new ContextMenu();
        var lockItem = new MenuItem();
        lockItem.Click += (_, _) =>
        {
            p.Locked = !p.Locked;
            App.Config.Save();
        };
        menu.Opened += (_, _) => lockItem.Header = p.Locked ? "Открепить" : "Закрепить";
        menu.Items.Add(lockItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(DockWindow.Item("Убрать", () => Remove(p)));
        return menu;
    }

    private void PositionAll()
    {
        foreach (var (p, card) in _cards) Position(card, p);
    }

    /// <summary>Доли экрана → DIP холста; виджет целиком в пределах экрана (смена разрешения, другой монитор).</summary>
    private void Position(Border card, CapsWidgetPlacement p)
    {
        if (ReferenceEquals(_drag, card)) return;
        double w = _layer.ActualWidth, h = _layer.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var (x, y) = CapsLayout.Clamp(p.X, p.Y, card.ActualWidth / w, card.ActualHeight / h);
        Canvas.SetLeft(card, x * w);
        Canvas.SetTop(card, y * h);
    }

    private void StartDrag(Border card, CapsWidgetPlacement p, MouseButtonEventArgs e)
    {
        if (p.Locked || e.ButtonState != MouseButtonState.Pressed) return;
        _drag = card;
        _moved = false;
        _dragStart = e.GetPosition(_layer);
        _dragLeft = Canvas.GetLeft(card);
        _dragTop = Canvas.GetTop(card);
        if (double.IsNaN(_dragLeft)) _dragLeft = 0;
        if (double.IsNaN(_dragTop)) _dragTop = 0;
        card.CaptureMouse();
        e.Handled = true;
    }

    private void DoDrag(Border card, MouseEventArgs e)
    {
        if (!ReferenceEquals(_drag, card) || e.LeftButton != MouseButtonState.Pressed) return;
        Point now = e.GetPosition(_layer);
        Vector d = now - _dragStart;
        if (!_moved && Math.Abs(d.X) < 3 && Math.Abs(d.Y) < 3) return;
        _moved = true;
        double maxX = Math.Max(0, _layer.ActualWidth - card.ActualWidth);
        double maxY = Math.Max(0, _layer.ActualHeight - card.ActualHeight);
        Canvas.SetLeft(card, Math.Clamp(_dragLeft + d.X, 0, maxX));
        Canvas.SetTop(card, Math.Clamp(_dragTop + d.Y, 0, maxY));
    }

    private void EndDrag(Border card, CapsWidgetPlacement p, MouseButtonEventArgs? e)
    {
        if (!ReferenceEquals(_drag, card)) return;
        _drag = null;
        if (card.IsMouseCaptured) card.ReleaseMouseCapture();
        if (e != null) e.Handled = true;
        if (!_moved) return;
        double w = _layer.ActualWidth, h = _layer.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var (x, y) = CapsLayout.Clamp(Canvas.GetLeft(card) / w, Canvas.GetTop(card) / h, card.ActualWidth / w, card.ActualHeight / h);
        p.X = Math.Round(x, 4);
        p.Y = Math.Round(y, 4);
        App.Config.Save();
        Position(card, p);
    }
}
