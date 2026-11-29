using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>Тёмное окно со скруглёнными углами и своим заголовком.</summary>
public abstract class GlassWindow : Window
{
    protected readonly ContentControl Body = new();

    protected GlassWindow(string title, double width, double height)
    {
        Title = title;
        Width = width;
        Height = height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        Foreground = (Brush)Application.Current.Resources["TextBrush"];

        var head = new DockPanel { Margin = new Thickness(18, 12, 10, 4), Background = Brushes.Transparent };
        var close = new Button { Content = "", Style = (Style)Application.Current.Resources["RoundButton"], FontSize = 11 };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        var layout = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        layout.Children.Add(head);
        Body.Margin = new Thickness(18, 4, 18, 18);
        layout.Children.Add(Body);

        Content = new Border
        {
            Margin = new Thickness(16),
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Color.FromArgb(250, 0x1E, 0x1E, 0x26)),
            BorderBrush = (Brush)Application.Current.Resources["GlassBorderBrush"],
            BorderThickness = new Thickness(1),
            Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["SoftShadow"],
            Child = layout,
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }
}

/// <summary>Ввод одной строки (переименование ярлыка).</summary>
public sealed class InputDialog : GlassWindow
{
    private readonly TextBox _box;

    private InputDialog(string title, string value) : base(title, 420, 190)
    {
        Topmost = true;
        _box = new TextBox { Style = (Style)Application.Current.Resources["GlassTextBox"], Text = value };
        var ok = new Button { Content = "Сохранить", Style = (Style)Application.Current.Resources["AccentButton"], IsDefault = true };
        ok.Click += (_, _) => DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        Body.Content = new StackPanel { Children = { _box, buttons } };
        Loaded += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };
    }

    public static string? Ask(Window owner, string title, string value)
    {
        var d = new InputDialog(title, value) { Owner = owner };
        return d.ShowDialog() == true ? d._box.Text : null;
    }
}

/// <summary>
/// Добавление ярлыков в Launchpad: список программ из меню «Пуск» с галочками и поиском,
/// плюс «Выбрать файл…» для любой программы, папки или файла.
/// </summary>
public sealed class AddAppsWindow : GlassWindow
{
    private readonly TextBox _search;
    private readonly StackPanel _list = new();
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock _count;
    private List<AppItem> _all = new();

    public List<AppItem> Selected { get; } = new();

    public AddAppsWindow() : base("Добавить программы", 560, 640)
    {
        Topmost = true;
        _search = new TextBox { Style = (Style)Application.Current.Resources["GlassTextBox"] };
        _search.TextChanged += (_, _) => Render();
        var searchHint = new TextBlock { Text = "Поиск в меню «Пуск»", Opacity = 0.5, IsHitTestVisible = false, Margin = new Thickness(12, 7, 0, 0), FontSize = 14 };
        _search.TextChanged += (_, _) => searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searchHost = new Grid { Children = { _search, searchHint } };

        var scroll = new ScrollViewer
        {
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 10, 0, 10),
        };

        var browse = new Button { Content = "Выбрать файл…", Style = (Style)Application.Current.Resources["PillButton"] };
        browse.Click += (_, _) => Browse();
        _count = new TextBlock { Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        var add = new Button { Content = "Добавить", Style = (Style)Application.Current.Resources["AccentButton"], IsDefault = true };
        add.Click += (_, _) =>
        {
            Selected.AddRange(_all.Where(a => _checked.Contains(a.Path)));
            DialogResult = true;
        };
        var bottom = new DockPanel();
        DockPanel.SetDock(browse, Dock.Left);
        DockPanel.SetDock(add, Dock.Right);
        bottom.Children.Add(browse);
        bottom.Children.Add(add);
        bottom.Children.Add(_count);

        var layout = new DockPanel();
        DockPanel.SetDock(searchHost, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(searchHost);
        layout.Children.Add(bottom);
        layout.Children.Add(scroll);
        Body.Content = layout;

        Loaded += async (_, _) =>
        {
            _search.Focus();
            _list.Children.Add(new TextBlock { Text = "Читаю меню «Пуск»…", Opacity = 0.6 });
            _all = await Task.Run(StartMenu.Scan);
            // уже добавленные не показываем
            _all = _all.Where(a => !App.Config.Launchpad.Any(x => string.Equals(x.Path, a.Path, StringComparison.OrdinalIgnoreCase))).ToList();
            Render();
        };
        UpdateCount();
    }

    private void Render()
    {
        _list.Children.Clear();
        string q = _search.Text.Trim();
        foreach (AppItem a in _all.Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).Take(400))
        {
            var img = new Image { Width = 28, Height = 28, Margin = new Thickness(6, 0, 10, 0) };
            LoadIcon(img, a.Path);
            var check = new CheckBox
            {
                IsChecked = _checked.Contains(a.Path),
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["GlassCheckBox"],
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { img, new TextBlock { Text = a.Name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            string path = a.Path;
            check.Checked += (_, _) => { _checked.Add(path); UpdateCount(); };
            check.Unchecked += (_, _) => { _checked.Remove(path); UpdateCount(); };
            _list.Children.Add(check);
        }
        if (_list.Children.Count == 0)
            _list.Children.Add(new TextBlock { Text = "Ничего не найдено. Можно выбрать файл вручную.", Opacity = 0.6 });
    }

    private void UpdateCount() => _count.Text = _checked.Count == 0 ? "" : $"Выбрано: {_checked.Count}";

    private static async void LoadIcon(Image img, string path) => img.Source = await IconLoader.GetAsync(path, 64);

    private void Browse()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Программа, ярлык или файл",
            Filter = "Программы и ярлыки|*.exe;*.lnk;*.url;*.bat;*.cmd|Все файлы|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (string f in dlg.FileNames)
            Selected.Add(new AppItem { Path = f, Name = Launcher.DisplayName(f) });
        Selected.AddRange(_all.Where(a => _checked.Contains(a.Path)));
        DialogResult = true;
    }
}
