using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>Список дел: добавить, отметить сделанное, убрать.</summary>
public sealed class TodoWidget : LivePanel, IFlexWidget
{
    private const double DefaultHeight = 210, Header = 84;

    private readonly TextBlock _title = Text("", 14, weight: FontWeights.SemiBold);
    private readonly Button _clear;
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;

    private static TodoService Todo => WikarIsland.App.Todo;

    public TodoWidget()
    {
        Width = 290;
        var head = new DockPanel { Margin = new Thickness(4, 0, 0, 8), MinHeight = 30 };
        _clear = WidgetParts.Pill("Убрать сделанные", Todo.ClearDone);
        _clear.Margin = default;
        DockPanel.SetDock(_clear, Dock.Right);
        head.Children.Add(_clear);
        _title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_title);
        Children.Add(head);

        TextBox box = WidgetParts.Input("Новое дело и Enter", out Grid input);
        box.MaxLength = 300;
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            string text = box.Text;
            box.Clear();
            Todo.Add(text);
        };
        input.Margin = new Thickness(0, 0, 0, 8);
        Children.Add(input);
        _scroll = WidgetParts.Scroll(_list, DefaultHeight);
        Children.Add(_scroll);
    }

    public void FitHeight(double height) => _scroll.Height = height > 0 ? Math.Max(60, height - Header) : DefaultHeight;

    protected override void Subscribe() => Todo.Changed += Refresh;
    protected override void Unsubscribe() => Todo.Changed -= Refresh;

    protected override void Refresh()
    {
        IReadOnlyList<TodoItem> items = Todo.Items;
        _title.Text = Todo.Left == 0 ? "Дела" : $"Дела · {Todo.Left}";
        _clear.Visibility = items.Any(i => i.Done) ? Visibility.Visible : Visibility.Hidden;
        _list.Children.Clear();
        if (items.Count == 0) _list.Children.Add(WidgetParts.Note("Дел нет."));
        foreach (TodoItem item in items) _list.Children.Add(Row(item));
    }

    private static UIElement Row(TodoItem item)
    {
        var row = new DockPanel { Background = System.Windows.Media.Brushes.Transparent };
        Button remove = Glyph("\uE711", () => Todo.Remove(item), 10);
        remove.Width = remove.Height = 26;
        remove.ToolTip = "Удалить";
        remove.Visibility = Visibility.Hidden;
        row.MouseEnter += (_, _) => remove.Visibility = Visibility.Visible;
        row.MouseLeave += (_, _) => remove.Visibility = Visibility.Hidden;
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);

        TextBlock text = Text(item.Text, 13.5, sub: item.Done);
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        if (item.Done) text.TextDecorations = TextDecorations.Strikethrough;
        var check = new CheckBox { Style = Res<Style>("GlassCheckBox"), IsChecked = item.Done, Content = text, Focusable = false, VerticalContentAlignment = VerticalAlignment.Center };
        check.Click += (_, _) => Todo.SetDone(item, check.IsChecked == true);
        row.Children.Add(check);
        return row;
    }
}
