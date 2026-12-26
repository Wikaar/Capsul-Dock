using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CapsulDock.Services.DiscordVoice;

namespace CapsulDock.Views;

/// <summary>Настройки «Капс в Discord»: ключ бота, приглашение, друзья и живой список — кого сейчас слышно.</summary>
public sealed class DiscordVoicePage : ContentControl
{
    private static DiscordVoiceService Svc => DiscordVoiceService.Instance;
    private static WikarIsland.Services.AppSettings S => WikarIsland.App.Settings;

    private readonly TextBlock _status = UI.Hint("");
    private readonly TextBlock _people = UI.Hint("");
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public DiscordVoicePage()
    {
        var p = new StackPanel();
        var b = new Blocks(p);

        b.Section("Бот");
        b.Add(UI.Hint("Один раз: на странице разработчика Discord нажми New Application, открой раздел Bot, нажми Reset Token и скопируй ключ сюда. " +
                      "Создавай бота с того аккаунта, с которого сидишь в каналах: его владельца Капс считает хозяином. " +
                      "Это отдельный бот, Capsul Radio остаётся для музыки."));
        b.Add(UI.Button("Открыть страницу разработчика Discord",
            () => WikarIsland.Services.ShellHelper.Open("https://discord.com/developers/applications"), left: true));
        PasswordBox token = UI.Password();
        TextBlock note = UI.Hint(S.DiscordVoiceToken.Length > 0 ? "Ключ сохранён (зашифрован)." : "");
        b.Add(UI.Row("Ключ бота", token, UI.Button("Сохранить", () =>
        {
            if (token.Password.Trim().Length == 0) return;
            S.DiscordVoiceToken = token.Password.Trim();
            S.Save();
            token.Clear();
            note.Text = "Ключ сохранён (зашифрован). Теперь пригласи бота на сервер.";
        })));
        b.Add(note);
        b.Add(UI.Button("Пригласить на сервер", async () =>
        {
            note.Text = "Проверяю ключ…";
            (string? url, string text) = await DiscordVoiceService.InviteAsync();
            note.Text = text;
            if (url != null) WikarIsland.Services.ShellHelper.Open(url);
        }, left: true));

        b.Section("Канал");
        b.Add(UI.Hint("Зайди в голосовой канал сам, потом позови: «Капс, зайди ко мне в дискорд», или нажми кнопку. " +
                      "Пока Капс в канале, обычный микрофон Дока выключен. Выйдешь ты — выйдет и он."));
        var buttons = new WrapPanel();
        buttons.Children.Add(UI.Button("Зайти ко мне", async () => await Svc.JoinAsync(), left: true));
        buttons.Children.Add(UI.Button("Выйти", async () => await Svc.LeaveAsync(), left: true));
        b.Add(buttons);
        b.Add(_status);
        b.Add(_people);

        b.Section("Кого слушать");
        b.Add(UI.Check("Друзья в канале могут с ним говорить (только беседа)", S.DiscordVoiceFriends, v =>
        {
            S.DiscordVoiceFriends = v;
            S.Save();
            Svc.SettingsChanged();
        }));
        b.Add(UI.Check("Общая беседа: позвал один — Капс слышит всех", S.DiscordVoiceGroup, v =>
        {
            S.DiscordVoiceGroup = v;
            S.Save();
            Svc.SettingsChanged();
        }));
        b.Add(UI.Hint("В общей беседе речь всех в канале уходит в Google, пока он участвует в разговоре. Помолчали полминуты или полторы минуты говорили не с ним — " +
                      "беседа закрыта, дальше снова по имени. Без галочки он слышит только того, кто позвал."));
        b.Add(UI.Check("Помнить беседу, пока он в канале", S.DiscordVoiceRecap, v =>
        {
            S.DiscordVoiceRecap = v;
            S.Save();
            Svc.SettingsChanged();
        }));
        b.Add(UI.Hint("После паузы он помнит, о чём говорили с друзьями. Расшифровка на диск не пишется и забывается, когда он выходит."));
        b.Add(UI.Check("Живое общение: теплее, с юмором и своим мнением", S.DiscordVoiceLively, v =>
        {
            S.DiscordVoiceLively = v;
            S.Save();
        }));
        b.Add(UI.Hint("Только для Discord, со следующего разговора. Без галочки отвечает коротко и сдержанно. На характер в самом Доке не влияет."));
        b.Add(UI.Hint("Команды компьютеру, память и календарь доступны только тебе. При входе он пишет в чат канала, что слушает и куда уходит звук; " +
                      "там же друг может нажать «Не слушать меня». Включил галочку, когда он уже в канале, — пусть выйдет и зайдёт снова, чтобы предупредить всех."));
        Content = p;

        _timer.Tick += (_, _) => Render();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        Render();
    }

    private void Render()
    {
        _status.Text = Svc.Status;
        var lines = new System.Text.StringBuilder();
        foreach (DiscordPerson person in Svc.People)
        {
            string role = person.Role switch
            {
                DiscordSpeaker.Owner => "ты, все команды",
                DiscordSpeaker.Friend => "друг, только беседа",
                _ => "не слушаю",
            };
            string heard = person.Role == DiscordSpeaker.Ignored ? ""
                : person.HeardAt is not DateTime at ? ", голоса ещё не было"
                : (DateTime.Now - at).TotalSeconds < 1.5 ? ", говорит сейчас"
                : $", последний раз слышно {at:HH:mm:ss}";
            lines.AppendLine($"{person.Name}: {role}{heard}");
        }
        _people.Text = lines.ToString().TrimEnd();
        _people.Visibility = _people.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
