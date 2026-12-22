using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;
using CapsulDock.Services.EWeLink;

namespace CapsulDock.Views;

/// <summary>Устройства eWeLink с кнопками «Вкл» и «Выкл»: панель плагина в окне Капсулы и виджет рабочего стола.</summary>
public sealed class EWeLinkDevicesPanel : LivePanel
{
    private static EWeLinkService Svc => EWeLinkService.Instance;
    private string? _error;

    public EWeLinkDevicesPanel() => Width = 300;

    protected override void Subscribe()
    {
        Svc.Changed += OnChanged;
        if (Svc.SignedIn) _ = Svc.RefreshAsync();
    }

    protected override void Unsubscribe() => Svc.Changed -= OnChanged;

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);

    protected override void Refresh()
    {
        Children.Clear();
        if (!Svc.SignedIn)
        {
            _error = null; // ошибка прежнего входа
            Children.Add(Note("Умный дом ещё не подключён."));
            var connect = new Button
            {
                Content = "Подключить…",
                Style = Res<Style>("PillButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0),
            };
            connect.Click += (_, _) => CenterWindow.Open("devices", "ПРИЛОЖЕНИЕ EWELINK");
            Children.Add(connect);
            return;
        }
        if ((_error ?? Svc.LastError) is { } error) Children.Add(Note(error));
        if (Svc.Targets.Count == 0)
        {
            Children.Add(Note(Svc.LastRead == DateTime.MinValue ? "Загружаю…" : "В аккаунте нет устройств."));
            return;
        }
        foreach (EWeLinkTarget t in Svc.Targets.OrderBy(t => t.IsGroup).ThenBy(t => t.DeviceId).ThenBy(t => t.Channel ?? -1))
            Children.Add(Row(t));
    }

    private FrameworkElement Row(EWeLinkTarget t)
    {
        bool online = t.Online || t.IsGroup;
        string state = !online ? "не в сети" : t.On == true ? "включено" : t.On == false ? "выключено" : "";
        if (online && t.Reading != null) state += (state.Length > 0 ? ", " : "") + t.Reading;

        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        if (t.Switchable && online)
        {
            bool next = t.On != true;
            var button = new Button { Content = next ? "Вкл" : "Выкл", MinWidth = 64, Style = Res<Style>("PillButton"), Margin = new Thickness(8, 0, 0, 0) };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    var (_, failed) = await Svc.SetPowerAsync(new[] { t }, next);
                    _error = failed.Count > 0 ? $"«{t.Name}»: {failed[0].error}" : null;
                }
                catch (Exception ex)
                {
                    Log.Error(ex);
                    _error = $"«{t.Name}»: {ex.Message}";
                }
                Refresh();
            };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text((t.IsGroup ? "Группа: " : "") + t.Name, 13.5));
        if (state.Length > 0)
        {
            TextBlock s = Text(state, 12, sub: true);
            if (online && t.On == true) s.Foreground = Brushes.LightGreen;
            text.Children.Add(s);
        }
        row.Children.Add(text);
        return row;
    }

    private static TextBlock Note(string text)
    {
        TextBlock t = Text(text, 12.5, sub: true);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }
}
