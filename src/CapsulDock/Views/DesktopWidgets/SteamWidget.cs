using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;
using SteamService = WikarIsland.Services.SteamService;

namespace CapsulDock.Views;

/// <summary>Steam: во что играли недавно и вся установленная библиотека. Нажатие запускает игру.</summary>
public sealed class SteamWidget : CapsulPanel, IFlexWidget
{
    private const double DefaultHeight = 300, Header = 46;
    private const int RecentCount = 8;

    private sealed record Data(bool Installed, List<SteamGame> Library, List<SteamPlay> Plays);

    /// <summary>Библиотеку перечитываем не чаще раза в пять минут: на диске сотни файлов.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
    private static Data? _data;
    private static DateTime _readAt;
    private static Task<Data>? _reading;

    private readonly WidgetTabs _tabs = new(("recent", "Недавние"), ("library", "Библиотека"));
    private readonly TextBlock _now = Text("", 12.5, sub: true);
    private readonly ContentControl _body = new() { Focusable = false };
    private readonly ScrollViewer _scroll;
    private string _shown = "";
    private int _running;

    public SteamWidget()
    {
        Width = 320;
        Children.Add(_tabs);
        _now.Margin = new Thickness(4, 0, 0, 6);
        Children.Add(_now);
        _scroll = WidgetParts.Scroll(_body, DefaultHeight);
        Children.Add(_scroll);
        _tabs.Picked += Refresh;
    }

    public void FitHeight(double height) => _scroll.Height = height > 0 ? Math.Max(120, height - Header) : DefaultHeight;

    protected override void Attach()
    {
        WikarIsland.App.Steam.Changed += OnSteam;
        _running = WikarIsland.App.Steam.RunningAppId;
        _ = LoadAsync(force: false);
    }

    protected override void Detach() => WikarIsland.App.Steam.Changed -= OnSteam;

    private void OnSteam()
    {
        int running = WikarIsland.App.Steam.RunningAppId;
        if (running == _running) return;
        _running = running;
        Refresh();
        _ = LoadAsync(force: running == 0); // вышли из игры — Steam записал новое время
    }

    private async Task LoadAsync(bool force)
    {
        if (_data != null && !force && DateTime.Now - _readAt < Fresh) return;
        try
        {
            // виджетов Steam может быть несколько — читает один
            Task<Data> read = _reading ??= Task.Run(Read);
            Data fresh = await read;
            if (_reading == read) _reading = null;
            _data = fresh;
            _readAt = DateTime.Now;
            _shown = "";
        }
        catch (Exception ex)
        {
            _reading = null;
            Log.Error(ex);
        }
        if (Live) Refresh();
    }

    private static Data Read()
    {
        if (GameScanner.SteamPath() is not { } steam) return new Data(false, new(), new());
        List<SteamGame> library = GameScanner.SteamLibrary();
        var plays = new List<SteamPlay>();
        string users = Path.Combine(steam, "config", "loginusers.vdf");
        string? account = File.Exists(users) ? SteamHistory.LastAccount(File.ReadAllText(users)) : null;
        string config = Path.Combine(steam, "userdata", account ?? "", "config", "localconfig.vdf");
        if (account != null && File.Exists(config))
        {
            using var stream = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            plays = SteamHistory.Plays(reader.ReadToEnd());
        }
        return new Data(true, library, plays);
    }

    protected override void Render()
    {
        SteamService steam = WikarIsland.App.Steam;
        _now.Text = steam.RunningAppId != 0 ? $"Сейчас запущена {steam.RunningName}" : "";
        _now.Visibility = steam.RunningAppId != 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_data == null)
        {
            _body.Content = WidgetParts.Note("Читаю библиотеку Steam…");
            return;
        }
        if (_shown == _tabs.Current) return;
        _shown = _tabs.Current;
        _body.Content = !_data.Installed ? WidgetParts.Note("Steam на этом компьютере не найден.")
            : _data.Library.Count == 0 ? WidgetParts.Note("Установленных игр Steam нет.")
            : _tabs.Current == "recent" ? Recent(_data) : Library(_data);
        _scroll.ScrollToTop();
    }

    private static UIElement Recent(Data data)
    {
        var panel = new StackPanel();
        foreach (SteamPlay play in data.Plays)
        {
            // удалённые игры не показываем: запускать нечего
            if (data.Library.FirstOrDefault(g => g.Id == play.AppId) is not { } game) continue;
            var row = new DockPanel();
            Border cover = Cover(game, 34, 51, 6);
            cover.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(cover, Dock.Left);
            row.Children.Add(cover);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Text(game.Name, 13.5));
            string total = SteamHistory.Hours(play.Total);
            text.Children.Add(Text(WidgetParts.Ago(play.LastPlayed, DateTime.Now) + (total.Length > 0 ? $" · всего {total}" : ""), 12, sub: true));
            row.Children.Add(text);
            panel.Children.Add(WidgetParts.Tap(row, () => SteamService.Launch(game.Id), "Запустить " + game.Name));
            if (panel.Children.Count == RecentCount) break;
        }
        if (panel.Children.Count == 0) panel.Children.Add(WidgetParts.Note("Steam пока не записал, во что вы играли. Все игры — на вкладке «Библиотека»."));
        return panel;
    }

    private static UIElement Library(Data data)
    {
        var wrap = new WrapPanel();
        foreach (SteamGame game in data.Library)
            wrap.Children.Add(WidgetParts.Tap(Cover(game, 84, 126, 8), () => SteamService.Launch(game.Id), game.Name, padding: new Thickness(4)));
        return wrap;
    }

    /// <summary>Обложка; пока не загрузилась или её нет — название на плитке.</summary>
    private static Border Cover(SteamGame game, double width, double height, double radius)
    {
        TextBlock name = Text(width > 60 ? game.Name : "", 11.5);
        name.TextWrapping = TextWrapping.Wrap;
        name.TextAlignment = TextAlignment.Center;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(5);
        var item = new AppItem { Name = game.Name, Image = game.Cover };
        var b = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(radius), Background = Res<Brush>("TileBrush"), Child = ItemImages.HasCover(item) ? null : name };
        ItemImages.LoadCoverInto(b, item);
        return b;
    }
}
