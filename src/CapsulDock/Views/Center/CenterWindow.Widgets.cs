using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CapsulDock.Services;
using CapsulDock.Services.DiscordRpc;

namespace CapsulDock.Views;

/// <summary>«Виджеты»: что лежит на рабочем столе, размер, закрепление и место каждого виджета.</summary>
public sealed partial class CenterWindow
{
    private void BuildWidgetsPage(Blocks b)
    {
        b.Section("Виджеты на рабочем столе");
        b.Add(UI.Hint("Часы, календарь, погода, музыка, таймер, заметки, дела, Steam, звонок Discord и другие — отдельными карточками на рабочем столе. " +
                      "Лежат под окнами и не пропадают по Win+D. Размер меняется и мышью: правый край — ширина, нижний — высота, угол — весь виджет. " +
                      "Закрытые окнами виджеты не обновляются и компьютер не нагружают. Те же виджеты открываются значками на верхней панели: раздел «Шарик Капсулы»."));
        b.Add(UI.Button("Добавить виджет…", App.ShowWidgetGallery, left: true));
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        b.Add(list);

        void Render()
        {
            list.Children.Clear();
            var kinds = DesktopWidgetWindow.Kinds;
            if (App.DesktopWidgetWindows.Count == 0)
            {
                list.Children.Add(UI.Hint("На рабочем столе виджетов нет."));
                return;
            }
            foreach (DesktopWidgetWindow w in App.DesktopWidgetWindows.ToList())
            {
                DesktopWidgetConfig c = w.Config;
                string title = kinds.FirstOrDefault(k => k.Kind == c.Kind).Title ?? c.Kind;
                var card = new StackPanel { Margin = new Thickness(0, 6, 0, 8) };
                card.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                card.Children.Add(UI.Hint($"Место на экране: {c.X}, {c.Y} (пиксели)."));
                card.Children.Add(UI.Check("Закрепить на месте (перетаскивание выключено)", c.Locked, w.SetLocked));

                var scaleText = new TextBlock { Text = $"{c.Scale:0.00}×", Width = 50, VerticalAlignment = VerticalAlignment.Center };
                var slider = new Slider { Minimum = 0.5, Maximum = 2, Value = c.Scale <= 0 ? 1 : c.Scale, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += (_, e) => scaleText.Text = $"{e.NewValue:0.00}×";
                slider.PreviewMouseLeftButtonUp += (_, _) => w.SetScale(Math.Round(slider.Value, 2));
                slider.LostKeyboardFocus += (_, _) => w.SetScale(Math.Round(slider.Value, 2));
                var scaleRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                var label = new TextBlock { Text = "Масштаб", Width = 190, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(label, Dock.Left);
                DockPanel.SetDock(scaleText, Dock.Right);
                scaleRow.Children.Add(label);
                scaleRow.Children.Add(scaleText);
                scaleRow.Children.Add(slider);
                card.Children.Add(scaleRow);

                var buttons = new WrapPanel();
                buttons.Children.Add(UI.Button("Обычный размер", () =>
                {
                    w.ResetSize();
                    Render();
                }, left: true));
                buttons.Children.Add(UI.Button("На основной монитор", () =>
                {
                    w.MoveToPrimary();
                    Render();
                }, left: true));
                buttons.Children.Add(UI.Button("Убрать с рабочего стола", () => App.RemoveDesktopWidget(w), left: true));
                card.Children.Add(buttons);
                list.Children.Add(card);
            }
        }

        Render();
        BuildDiscordCall(b);

        void Changed() => Dispatcher.BeginInvoke(Render);
        App.DesktopWidgetsChanged += Changed;
        Closed += (_, _) => App.DesktopWidgetsChanged -= Changed;
    }

    /// <summary>«Звонок Discord»: своё приложение Discord для виджета.</summary>
    private static void BuildDiscordCall(Blocks b)
    {
        DiscordCallConfig cfg = App.Config.DiscordCall;
        b.Section("Звонок Discord");
        b.Add(UI.Hint("Для виджета «Звонок Discord», один раз. На странице разработчика Discord нажмите New Application, откройте раздел OAuth2, " +
                      "добавьте в Redirects адрес " + DiscordCallService.Redirect + " и сохраните. Там же лежат Client ID и Client Secret (кнопка Reset Secret): скопируйте их сюда. " +
                      "Создавайте приложение с того аккаунта, с которого звоните: чужим аккаунтам Discord доступ к звонку не даёт."));
        b.Add(UI.Button("Открыть страницу разработчика Discord",
            () => WikarIsland.Services.ShellHelper.Open("https://discord.com/developers/applications"), left: true));
        TextBox id = UI.Box(cfg.ClientId);
        PasswordBox secret = UI.Password();
        b.Add(UI.Row("Client ID", id, null));
        b.Add(UI.Row("Client Secret", secret, null));
        TextBlock note = UI.Hint("");
        void Describe(string text = "") => note.Text = text.Length > 0 ? text
            : !DiscordCallService.Configured ? "Пока не настроено."
            : DiscordCallService.SignedIn ? "Секрет сохранён (зашифрован). Вход выполнен."
            : "Секрет сохранён (зашифрован). Теперь нажмите «Войти» в виджете и разрешите доступ в окне Discord.";
        var buttons = new WrapPanel();
        buttons.Children.Add(UI.Button("Сохранить", () =>
        {
            string typed = id.Text.Trim();
            if (typed.Length is < 15 or > 25 || !typed.All(char.IsAsciiDigit))
            {
                Describe("Client ID — это длинное число, например 1234567890123456789.");
                return;
            }
            DiscordCallService.Instance.SaveApp(typed, secret.Password);
            secret.Clear();
            Describe(DiscordCallService.Configured ? "" : "Впишите ещё и Client Secret.");
        }, left: true));
        buttons.Children.Add(UI.Button("Выйти из Discord", () =>
        {
            DiscordCallService.Instance.SignOut();
            Describe();
        }, left: true));
        b.Add(buttons);
        Describe();
        b.Add(note);
        b.Add(UI.Hint("Секрет и вход хранятся зашифрованными для вашей учётной записи Windows. Виджет связан с Discord только пока его видно. " +
                      "Пока он подключён, громкость и микрофон другими такими программами (например, Stream Deck) не меняются: Discord пускает одну."));
    }
}
