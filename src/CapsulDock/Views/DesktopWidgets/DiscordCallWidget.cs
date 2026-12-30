using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CapsulDock.Services;
using CapsulDock.Services.DiscordRpc;

namespace CapsulDock.Views;

/// <summary>Звонок Discord: участники, микрофон, громкость, отключиться. Соединение держится, пока виджет видно.</summary>
public sealed class DiscordCallWidget : LivePanel
{
    private static readonly Brush Green = Frozen(0x3B, 0xC9, 0x7A), Red = Frozen(0xED, 0x5A, 0x5F);
    private static DiscordCallService Svc => DiscordCallService.Instance;

    private readonly TextBlock _title = Text("Звонок Discord", 14, weight: FontWeights.SemiBold);
    private readonly StackPanel _message = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _members = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _controls = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _failed = WidgetParts.Note("");
    private readonly Dictionary<string, MemberRow> _rows = new();
    private readonly Button _mic, _sound;
    private readonly VolumeSlider _input, _output;
    private string _shown = "?";

    public DiscordCallWidget()
    {
        Width = 290;
        Children.Add(_title);
        Children.Add(_message);
        Children.Add(_members);
        Children.Add(_controls);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 6) };
        _mic = Round("\uE720", () => Do(Svc.SetMuteAsync(!Svc.Call.Muted)));
        _sound = Round("\uE7F6", () => Do(Svc.SetDeafAsync(!Svc.Call.Deafened)));
        Button leave = Round("\uE778", () => Do(Svc.LeaveAsync()));
        leave.Foreground = Red;
        leave.ToolTip = "Отключиться от канала";
        buttons.Children.Add(_mic);
        buttons.Children.Add(_sound);
        buttons.Children.Add(leave);
        _controls.Children.Add(buttons);
        _input = new VolumeSlider("Микрофон", 100, v => Do(Svc.SetInputAsync(v)));
        _output = new VolumeSlider("Звук", 200, v => Do(Svc.SetOutputAsync(v)));
        _controls.Children.Add(_input);
        _controls.Children.Add(_output);
        _failed.Visibility = Visibility.Collapsed;
        _failed.Margin = new Thickness(0, 6, 0, 0);
        _controls.Children.Add(_failed);
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Button Round(string glyph, Action click)
    {
        Button b = Glyph(glyph, click, 17);
        b.Width = b.Height = 44;
        b.Margin = new Thickness(6, 0, 6, 0);
        b.Focusable = false;
        return b;
    }

    protected override void Subscribe()
    {
        Svc.Changed += Refresh;
        Svc.Hold(this);
    }

    protected override void Unsubscribe()
    {
        Svc.Changed -= Refresh;
        Svc.Release(this);
    }

    private async void Do(Task<string?> action)
    {
        string? error = await action;
        _failed.Text = error ?? "";
        _failed.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void Refresh()
    {
        CallState call = Svc.Call;
        bool talk = Svc.Stage == CallStage.Ready && call.InCall;
        _title.Text = talk ? call.ChannelName : "Звонок Discord";
        _members.Visibility = talk ? Visibility.Visible : Visibility.Collapsed;
        _controls.Visibility = Svc.Stage == CallStage.Ready ? Visibility.Visible : Visibility.Collapsed;
        ShowMessage(talk);
        if (Svc.Stage != CallStage.Ready) return;

        _mic.Content = call.Muted ? "\uEC54" : "\uE720";
        _mic.Foreground = call.Muted ? Red : Res<Brush>("TextBrush");
        _mic.ToolTip = call.Muted ? "Включить микрофон" : "Выключить микрофон";
        _sound.Content = call.Deafened ? "\uE74F" : "\uE7F6";
        _sound.Foreground = call.Deafened ? Red : Res<Brush>("TextBrush");
        _sound.ToolTip = call.Deafened ? "Включить звук" : "Выключить звук";
        _input.Show(call.Input);
        _output.Show(call.Output);
        ShowMembers(talk ? call.Members : Array.Empty<CallMember>());
    }

    private void ShowMembers(IReadOnlyList<CallMember> members)
    {
        // строки обновляем на месте: «говорит» меняется несколько раз в секунду
        foreach (string gone in _rows.Keys.Except(members.Select(m => m.Id)).ToList())
        {
            _members.Children.Remove(_rows[gone]);
            _rows.Remove(gone);
        }
        foreach (CallMember m in members)
        {
            if (!_rows.TryGetValue(m.Id, out MemberRow? row))
            {
                _rows[m.Id] = row = new MemberRow(m, v => Do(Svc.SetMemberAsync(m.Id, v)));
                _members.Children.Add(row);
            }
            row.Show(m);
        }
    }

    private void ShowMessage(bool talk)
    {
        string key = $"{Svc.Stage}|{Svc.Problem}|{talk}";
        if (key == _shown) return;
        _shown = key;
        _message.Children.Clear();
        _message.Visibility = talk ? Visibility.Collapsed : Visibility.Visible;
        if (talk) return;

        void Say(string text) => _message.Children.Add(WidgetParts.Note(text));
        void Offer(string text, Action click, bool accent = false)
        {
            Button b = WidgetParts.Pill(text, click, accent);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 10, 0, 0);
            _message.Children.Add(b);
        }

        switch (Svc.Stage)
        {
            case CallStage.NotConfigured:
                Say("Осталось один раз подключить Discord: создать своё приложение на странице разработчика и вписать его Client ID и секрет в настройках.");
                Offer("Открыть настройки", () => CenterWindow.Open("widgets"), accent: true);
                break;
            case CallStage.NoDiscord:
                Say("Discord не запущен. Запустите его, и виджет подключится сам.");
                break;
            case CallStage.Connecting:
                Say("Подключаюсь к Discord…");
                break;
            case CallStage.NeedsLogin:
                Say(Svc.Problem.Length > 0 ? Svc.Problem : "Разрешите виджету видеть звонок и менять громкость: Discord спросит об этом в своём окне.");
                Offer("Войти", Svc.SignIn, accent: true);
                break;
            case CallStage.WaitingForConsent:
                Say("Нажмите «Авторизовать» в окне Discord.");
                break;
            case CallStage.Error:
                Say(Svc.Problem);
                Offer("Попробовать ещё раз", Svc.Retry);
                Offer("Открыть настройки", () => CenterWindow.Open("widgets"));
                break;
            default:
                Say("Вы не в голосовом канале.");
                break;
        }
    }

    /// <summary>Подпись, ползунок и число. Пока его двигают, ответы Discord ползунок не дёргают.</summary>
    private sealed class VolumeSlider : DockPanel
    {
        private readonly Slider _slider;
        private readonly TextBlock _value = Text("", 12, sub: true);
        private readonly DispatcherTimer _send = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private bool _showing;

        public VolumeSlider(string title, double max, Action<double> set)
        {
            Margin = new Thickness(2, 4, 2, 2);
            TextBlock name = Text(title, 12.5, sub: true);
            name.Width = 74;
            name.VerticalAlignment = VerticalAlignment.Center;
            _value.Width = 40;
            _value.TextAlignment = TextAlignment.Right;
            _value.VerticalAlignment = VerticalAlignment.Center;
            SetDock(name, Dock.Left);
            SetDock(_value, Dock.Right);
            _slider = new Slider { Minimum = 0, Maximum = max, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            Children.Add(name);
            Children.Add(_value);
            Children.Add(_slider);
            _slider.ValueChanged += (_, e) =>
            {
                _value.Text = $"{e.NewValue:0}%";
                if (_showing) return;
                _send.Stop();
                _send.Start();
            };
            _send.Tick += (_, _) =>
            {
                _send.Stop();
                set(_slider.Value);
            };
        }

        public void Show(double value)
        {
            if (_send.IsEnabled || _slider.IsMouseCaptureWithin) return;
            _showing = true;
            _slider.Value = value;
            _value.Text = $"{value:0}%";
            _showing = false;
        }
    }

    /// <summary>Участник: картинка (зелёная рамка — говорит), имя, значки; по нажатию — его громкость.</summary>
    private sealed class MemberRow : StackPanel
    {
        private readonly Border _ring;
        private readonly TextBlock _letter = Text("", 13, weight: FontWeights.SemiBold);
        private readonly TextBlock _name = Text("", 13.5);
        private readonly TextBlock _icons;
        private readonly VolumeSlider _volume;
        private string? _avatar;

        public MemberRow(CallMember m, Action<double> setVolume)
        {
            _letter.HorizontalAlignment = HorizontalAlignment.Center;
            _letter.VerticalAlignment = VerticalAlignment.Center;
            _ring = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Background = Res<Brush>("TileBrush"),
                Child = _letter,
                Margin = new Thickness(0, 0, 10, 0),
            };
            _icons = new TextBlock
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = Red,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            _name.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel();
            DockPanel.SetDock(_ring, Dock.Left);
            DockPanel.SetDock(_icons, Dock.Right);
            row.Children.Add(_ring);
            row.Children.Add(_icons);
            row.Children.Add(_name);
            _volume = new VolumeSlider("Громкость", 200, setVolume) { Visibility = Visibility.Collapsed };
            Children.Add(WidgetParts.Tap(row, () =>
                _volume.Visibility = _volume.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible, "Громкость этого участника для меня"));
            Children.Add(_volume);
        }

        public void Show(CallMember m)
        {
            _name.Text = m.Name;
            _icons.Text = (m.Muted ? "\uEC54 " : "") + (m.Deafened || m.MutedByMe ? "\uE74F" : "");
            _ring.BorderBrush = m.Speaking ? Green : Brushes.Transparent;
            _volume.Show(m.Volume);
            if (_avatar == (m.AvatarUrl ?? "")) return;
            _avatar = m.AvatarUrl ?? "";
            _letter.Text = m.Name.Length > 0 ? char.ToUpper(m.Name[0]).ToString() : "?";
            _letter.Visibility = Visibility.Visible;
            _ring.Background = Res<Brush>("TileBrush");
            if (m.AvatarUrl is not { } url) return;
            var img = new BitmapImage(new Uri(url));
            void Ready()
            {
                if (_avatar != url) return;
                _ring.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                _letter.Visibility = Visibility.Collapsed;
            }
            if (img.IsDownloading) img.DownloadCompleted += (_, _) => Ready();
            else Ready();
        }
    }
}
