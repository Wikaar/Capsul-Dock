using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Настройки голосового помощника в Доке: микрофон, имя (слово-активатор) и пол, язык ввода, долгая память,
/// команды (встроенные, свои фразы, свои команды) и DLL-плагины. Применяются сразу.
/// </summary>
public sealed class AssistantSettingsWindow : GlassWindow
{
    private static AssistantSettingsWindow? _open;

    public static void ShowSingle()
    {
        if (_open is { IsLoaded: true })
        {
            _open.Activate();
            return;
        }
        _open = new AssistantSettingsWindow();
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private static AppSettings S => WikarIsland.App.Settings;

    private AssistantSettingsWindow() : base("Голосовой помощник", 520, 820)
    {
        var p = new StackPanel();

        // ---------- микрофон ----------
        p.Children.Add(UI.Section("Микрофон"));
        var mic = UI.Check("Микрофон включён — помощник слушает слово-активатор", !S.MicMuted, v => WikarIsland.App.Voice.SetMuted(!v));
        p.Children.Add(mic);
        p.Children.Add(UI.Hint("Выключить можно и в меню глаз дока, в трее, кнопкой в чате или голосом: «выключи микрофон». " +
                               "Включить — там же или горячей клавишей помощника (" + S.VoiceHotkey + ")."));
        void SyncMic() => Dispatcher.BeginInvoke(() =>
        {
            if (mic.IsChecked != !S.MicMuted) mic.IsChecked = !S.MicMuted;
        });
        WikarIsland.App.Voice.Changed += SyncMic;
        Closed += (_, _) => WikarIsland.App.Voice.Changed -= SyncMic;

        // ---------- имя и пол ----------
        p.Children.Add(UI.Section("Имя и пол"));
        var name = new TextBox { Style = (Style)Application.Current.Resources["GlassTextBox"], Text = S.AssistantName, Width = 220 };
        var nameNote = UI.Hint("");
        void NameNote()
        {
            string n = name.Text.Trim();
            nameNote.Text = n.Length == 0 || AssistantName.IsBuiltInName(n)
                ? "Сейчас — «Капсулка» (и Капсуль, Капсула, Капс). Своё имя станет словом-активатором."
                : $"Слово-активатор — «{n}». Офлайн-распознавание может не знать редкое имя: если помощник не откликается, " +
                  "выберите имя попроще или оставьте отклик на «Капсулка» ниже. Имя берётся и в подсказку мозгу.";
        }
        NameNote();
        var applyName = UI.Button("Сохранить имя", () =>
        {
            S.AssistantName = name.Text.Trim();
            S.Save();
            AssistantIdentity.Apply();
            NameNote();
        });
        p.Children.Add(UI.Row("Имя помощника", name, applyName));
        p.Children.Add(nameNote);
        p.Children.Add(UI.Check("Откликаться и на «Капсулка»", S.AssistantKeepBuiltInName, v =>
        {
            S.AssistantKeepBuiltInName = v;
            S.Save();
            AssistantIdentity.Apply();
        }));

        var genderNote = UI.Hint("");
        p.Children.Add(UI.Row("Пол", UI.Choice(new[] { ("", "Как в файле личности"), ("male", "Мужской"), ("female", "Женский") }, S.AssistantGender, v =>
        {
            S.AssistantGender = v;
            S.Save();
            string? voice = AssistantIdentity.MatchVoiceToGender();
            genderNote.Text = voice != null ? "Подобран голос того же пола: " + voice + "." : "Голос не менялся.";
        }), null));
        p.Children.Add(UI.Hint("Пол — как помощник говорит о себе («я готов» / «я готова») и какой голос ему подходит. " +
                               "Свой голос Fish Audio не меняется — он ваш."));
        p.Children.Add(genderNote);

        // ---------- язык ввода ----------
        p.Children.Add(UI.Section("Язык ввода"));
        var langNote = UI.Hint("");
        void LangNote() => langNote.Text = S.InputLanguage == "de"
            ? (VoiceService.GermanModelAvailable
                ? "Говорите по-немецки: слово-активатор и команды распознаются на немецком (офлайн-модель Vosk и Whisper). " +
                  "Быстрые команды — русские, немецкие фразы понимает мозг; отвечает по-русски, если не попросить иначе."
                : "Немецкой офлайн-модели в этой сборке нет — слово-активатор пока слушается по-русски, Whisper — по-немецки.")
            : "Говорите по-русски.";
        LangNote();
        p.Children.Add(UI.Row("Я говорю", UI.Choice(new[] { ("ru", "Русский"), ("de", "Deutsch") }, S.InputLanguage, v =>
        {
            S.InputLanguage = v;
            S.Save();
            WikarIsland.App.Voice.ReloadLanguage();
            LangNote();
        }), null));
        p.Children.Add(langNote);

        // ---------- память ----------
        p.Children.Add(UI.Section("Долгая память"));
        p.Children.Add(UI.Check("Запоминать сама — без «запомни» и без переспроса", S.MemoryDirect, v =>
        {
            S.MemoryDirect = v;
            S.Save();
        }));
        p.Children.Add(UI.Hint("Факты о вас из разговоров (Groq разбирает их после беседы) сразу попадают в «Память», а мозг сам вызывает " +
                               "«запомнить», когда вы рассказываете о себе. Выключено — найденное ждёт во «Входящих». " +
                               "Пароли, ключи и номера карт не запоминаются. Папка памяти: " + LongMemory.Folder));
        p.Children.Add(UI.Button("Открыть папку памяти", () => UI.Open(LongMemory.Folder), left: true));

        // ---------- команды ----------
        p.Children.Add(UI.Section("Команды"));
        p.Children.Add(UI.Hint("Встроенные команды и фразы активации, свои фразы для встроенных команд и свои команды: " +
                               "открыть программу или сайт, выполнить PowerShell, сказать несколько команд подряд, просто ответить."));
        p.Children.Add(UI.Button("Команды помощника…", CommandsWindow.ShowSingle, left: true));

        // ---------- плагины ----------
        p.Children.Add(UI.Section("Плагины"));
        var plugins = new StackPanel();
        p.Children.Add(plugins);
        void RenderPlugins() => Dispatcher.BeginInvoke(() =>
        {
            plugins.Children.Clear();
            IReadOnlyList<PluginInfo> list = PluginHost.Plugins;
            if (list.Count == 0) plugins.Children.Add(UI.Hint("Плагинов нет. Положите папку плагина (его DLL) в папку плагинов и нажмите «Найти новые»."));
            foreach (PluginInfo info in list)
            {
                string id = info.Id;
                plugins.Children.Add(UI.Check($"{info.Name} {info.Version}", info.Enabled, v => PluginHost.SetEnabled(id, v)));
                string details = info.Description;
                if (info.Phrases.Count > 0) details += (details.Length > 0 ? " " : "") + "Фразы: " + string.Join(", ", info.Phrases.Take(6)) + ".";
                if (info.Error != null) details += (details.Length > 0 ? " " : "") + "Ошибка: " + info.Error;
                if (details.Length > 0)
                {
                    var hint = UI.Hint(details);
                    hint.Margin = new Thickness(28, 0, 0, 4);
                    plugins.Children.Add(hint);
                }
            }
        });
        RenderPlugins();
        PluginHost.Changed += RenderPlugins;
        Closed += (_, _) => PluginHost.Changed -= RenderPlugins;
        var pluginButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        pluginButtons.Children.Add(UI.Button("Папка плагинов", () => UI.Open(PluginHost.Folder), left: true));
        pluginButtons.Children.Add(UI.Button("Найти новые", PluginHost.LoadAll, left: true));
        p.Children.Add(pluginButtons);
        p.Children.Add(UI.Hint("Плагин — библиотека .NET (C#), которая ссылается на CapsulDock.PluginApi.dll (лежит рядом с CapsulDock.exe): " +
                               "добавляет голосовые команды, виджеты и инструменты мозга. Пример и инструкция — в папке plugins репозитория Capsul-Dock. " +
                               "Плагины выполняют свой код с вашими правами — ставьте только те, которым доверяете."));

        Body.Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

/// <summary>Общие кирпичики окон настроек помощника.</summary>
internal static class UI
{
    public static TextBlock Section(string text) => new() { Text = text.ToUpperInvariant(), Style = (Style)Application.Current.Resources["DockSectionTitle"] };

    public static TextBlock Hint(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["Sub"],
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0),
    };

    public static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var c = new CheckBox
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            IsChecked = value,
            Style = (Style)Application.Current.Resources["GlassCheckBox"],
        };
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    public static Button Button(string text, Action click, bool left = false)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.Resources["PillButton"],
            Margin = left ? new Thickness(0, 6, 6, 0) : new Thickness(8, 0, 0, 0),
            HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Выбор одного из вариантов кнопками: выбранная — акцентная.</summary>
    public static FrameworkElement Choice((string value, string title)[] options, string current, Action<string> picked)
    {
        var panel = new WrapPanel();
        var buttons = new List<(Button b, string v)>();
        void Mark(string v)
        {
            foreach ((Button b, string bv) in buttons)
                b.Style = (Style)Application.Current.Resources[bv == v ? "AccentButton" : "PillButton"];
        }
        foreach ((string value, string title) in options)
        {
            var b = new Button { Content = title, Margin = new Thickness(0, 2, 6, 2) };
            string v = value;
            b.Click += (_, _) =>
            {
                Mark(v);
                picked(v);
            };
            buttons.Add((b, v));
            panel.Children.Add(b);
        }
        Mark(options.Any(o => o.value == current) ? current : options[0].value);
        return panel;
    }

    public static FrameworkElement Row(string title, FrameworkElement field, FrameworkElement? action)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = false };
        var name = new TextBlock { Text = title, Width = 130, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        DockPanel.SetDock(field, Dock.Left);
        field.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(field);
        if (action != null)
        {
            DockPanel.SetDock(action, Dock.Left);
            row.Children.Add(action);
        }
        return row;
    }

    public static PasswordBox Password() => new()
    {
        Width = 220,
        Padding = new Thickness(8, 5, 8, 5),
        Background = (Brush)Application.Current.Resources["TileBrush"],
        Foreground = (Brush)Application.Current.Resources["TextBrush"],
        BorderBrush = (Brush)Application.Current.Resources["GlassBorderBrush"],
        CaretBrush = Brushes.White,
    };

    public static void Open(string path)
    {
        try
        {
            System.IO.Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }
}
