using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>Заметки Капсулы на рабочем столе — тот же список, что в её панели.</summary>
public sealed class NotesWidget : CapsulPanel, IFlexWidget
{
    private const double DefaultHeight = 240, Header = 44;

    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBox _editor;
    private readonly Grid _editorHost;
    private readonly DockPanel _head = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private Note? _open;
    private bool _editing, _dirty, _filling;

    private static NotesService Notes => WikarIsland.App.Notes;

    public NotesWidget()
    {
        Width = 300;
        _editor = WidgetParts.Input("Текст заметки", out _editorHost);
        _editor.AcceptsReturn = true;
        _editor.TextWrapping = TextWrapping.Wrap;
        _editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _editor.VerticalContentAlignment = VerticalAlignment.Top;
        _editor.TextChanged += (_, _) => Typed();
        _editor.LostKeyboardFocus += (_, _) => Flush();
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        foreach (TextBlock ghost in _editorHost.Children.OfType<TextBlock>())
        {
            ghost.VerticalAlignment = VerticalAlignment.Top;
            ghost.Margin = new Thickness(12, 7, 8, 0);
        }
        _scroll = WidgetParts.Scroll(_list, DefaultHeight);
        Children.Add(_head);
        Children.Add(_scroll);
        Children.Add(_editorHost);
        FitHeight(0);
        _save.Tick += (_, _) => Flush();
    }

    public void FitHeight(double height) =>
        _scroll.Height = _editorHost.Height = height > 0 ? Math.Max(90, height - Header) : DefaultHeight;

    protected override void Attach() => Notes.Changed += OnChanged;

    protected override void Detach()
    {
        Flush();
        Notes.Changed -= OnChanged;
    }

    private void OnChanged()
    {
        // пока печатают здесь, список под редактором не трогаем
        if (!_editor.IsKeyboardFocused) Refresh();
    }

    protected override void Render()
    {
        if (_editing && _open != null && !Notes.Notes.Contains(_open) && !_editor.IsKeyboardFocused) Reset(); // удалили в панели
        _head.Children.Clear();
        _scroll.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
        _editorHost.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;

        if (_editing)
        {
            Button delete = Glyph("\uE74D", Delete);
            delete.ToolTip = "Удалить заметку";
            DockPanel.SetDock(delete, Dock.Right);
            _head.Children.Add(delete);
            Button back = Glyph("\uE72B", Close);
            back.ToolTip = "К списку";
            DockPanel.SetDock(back, Dock.Left);
            _head.Children.Add(back);
            _head.Children.Add(Title("Заметка"));
            if (_open != null && _editor.Text != _open.Text && !_editor.IsKeyboardFocused) Fill(_open.Text);
            return;
        }

        Button add = Glyph("\uE710", () => Open(null));
        add.ToolTip = "Новая заметка";
        DockPanel.SetDock(add, Dock.Right);
        _head.Children.Add(add);
        _head.Children.Add(Title("Заметки"));

        _list.Children.Clear();
        var notes = Notes.Notes.Where(n => !string.IsNullOrWhiteSpace(n.Text)).OrderByDescending(n => n.Updated).ToList();
        if (notes.Count == 0) _list.Children.Add(WidgetParts.Note("Заметок пока нет. Нажмите «+», чтобы написать первую."));
        foreach (Note n in notes)
        {
            var card = new StackPanel();
            card.Children.Add(Text(n.Title, 13.5));
            string preview = n.Preview;
            card.Children.Add(Text(WidgetParts.Ago(n.Updated, DateTime.Now) + (preview.Length > 0 ? " · " + preview : ""), 12, sub: true));
            _list.Children.Add(WidgetParts.Tap(card, () => Open(n), padding: new Thickness(8, 6, 8, 7)));
        }
    }

    private static TextBlock Title(string text)
    {
        TextBlock t = Text(text, 14, weight: FontWeights.SemiBold);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(4, 0, 0, 0);
        return t;
    }

    private void Open(Note? note)
    {
        _open = note;
        _editing = true;
        Fill(note?.Text ?? "");
        Refresh();
        WidgetParts.BeginTyping(_editor);
        _editor.CaretIndex = _editor.Text.Length;
    }

    private void Close()
    {
        Flush();
        Reset();
        Refresh();
    }

    private void Reset()
    {
        _save.Stop();
        _dirty = false;
        _editing = false;
        _open = null;
    }

    private void Fill(string text)
    {
        _filling = true;
        _editor.Text = text;
        _filling = false;
    }

    private void Typed()
    {
        if (_filling) return;
        _dirty = true;
        _save.Stop();
        _save.Start();
    }

    /// <summary>Записать набранное. Новая заметка появляется в списке только с первым словом.</summary>
    private void Flush()
    {
        _save.Stop();
        if (!_dirty || !_editing) return;
        _dirty = false;
        if (_open == null)
        {
            if (string.IsNullOrWhiteSpace(_editor.Text)) return;
            _open = new Note();
        }
        // панель Капсулы убирает из списка опустевшие заметки — эту могли убрать, пока текст стирали и писали заново
        if (!Notes.Notes.Contains(_open)) Notes.Notes.Insert(0, _open);
        _open.Text = _editor.Text;
        _open.Updated = DateTime.Now;
        Notes.Save();
    }

    private void Delete()
    {
        Note? note = _open;
        Reset();
        if (note != null) Notes.Delete(note);
        Refresh();
    }
}
