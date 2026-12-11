using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsulDock.Services;
using WikarIsland.Services;
using WikarIsland.Services.Habits;
using WikarIsland.Services.Learning;

namespace CapsulDock.Views;

/// <summary>
/// Привычки и обучение для раздела «Память и обучение» Центра Капсулы: переключатели журнала, карточек и голосовых вопросов,
/// тихие часы, пороги, список найденных привычек и выученных правил и команд с удалением каждого, полная очистка.
/// </summary>
internal static class LearningPage
{
    private static Style Res(string key) => (Style)Application.Current.Resources[key];

    public static FrameworkElement Build()
    {
        var root = new StackPanel();
        var habitsList = new StackPanel();
        var rulesList = new StackPanel();
        var status = new TextBlock { Style = Res("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        var styleText = new TextBlock { Style = Res("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

        void Refresh()
        {
            if (!root.Dispatcher.CheckAccess())
            {
                root.Dispatcher.BeginInvoke(Refresh);
                return;
            }
            FillHabits(habitsList);
            FillRules(rulesList);
            long n = ActivityLog.Count();
            int found = HabitSuggester.Patterns.Count;
            status.Text = !WikarIsland.App.Settings.HabitsLog
                ? "Журнал выключен: Капсулка не замечает привычки. Найденное раньше остаётся, пока его не удалить."
                : $"В журнале записей: {n}. Найдено привычек: {found}. Анализ — раз в сутки в фоне; привычка появляется, когда повторилась " +
                  $"не меньше {WikarIsland.App.Settings.HabitMinRepeats} разных дней.";
            int st = WikarIsland.App.Settings.LearningStyle;
            styleText.Text = st <= -2 ? $"Стиль ответов: короче ({st})." : st >= 2 ? $"Стиль ответов: подробнее (+{st})." : $"Стиль ответов: обычный ({st:+0;-0;0}).";
        }

        // ---------- привычки ----------
        root.Children.Add(Title("Привычки"));
        root.Children.Add(Sub("Капсулка замечает, что и когда вы запускаете, и предлагает это сама. В журнал попадают только имена программ и время: " +
                              "без заголовков и содержимого окон, буфера обмена, паролей и ключей. Всё хранится только на этом компьютере (habits.db в папке Дока)."));
        root.Children.Add(Check("Вести журнал активности (программы, игры, голосовые команды)", WikarIsland.App.Settings.HabitsLog, v =>
        {
            WikarIsland.App.Settings.HabitsLog = v;
            Save();
            Refresh();
        }));
        root.Children.Add(Check("Подсказки карточкой над глазами и строкой «Предложения» в Launchpad", WikarIsland.App.Settings.HabitCards, v =>
        {
            WikarIsland.App.Settings.HabitCards = v;
            Save();
        }));
        root.Children.Add(Check("Голосовые вопросы: «Сэр, пятница, вечер. Запустить Valheim и Discord?» — ответ без слова-активатора", WikarIsland.App.Settings.HabitVoice, v =>
        {
            WikarIsland.App.Settings.HabitVoice = v;
            Save();
        }));
        root.Children.Add(Sub("Голосом не спрашиваю в игре, на полном экране, при выключенном микрофоне, во время звонка в Discord, в «Не беспокоить» и полчаса после «засыпай»."));

        var quietFrom = TimeBox(WikarIsland.App.Settings.HabitQuietFrom, v => WikarIsland.App.Settings.HabitQuietFrom = v);
        var quietTo = TimeBox(WikarIsland.App.Settings.HabitQuietTo, v => WikarIsland.App.Settings.HabitQuietTo = v);
        root.Children.Add(Row(Label("Тихие часы: с"), quietFrom, Label("до"), quietTo));

        root.Children.Add(Row(Label("Привычка — не меньше"),
            Combo(new[] { 2, 3, 4, 5, 7, 10 }, WikarIsland.App.Settings.HabitMinRepeats, x => $"{x} дн.", v =>
            {
                WikarIsland.App.Settings.HabitMinRepeats = v;
                Save();
            }),
            Label("и не реже чем"),
            Combo(new[] { 40, 50, 60, 70, 80, 90 }, (int)Math.Round(WikarIsland.App.Settings.HabitMinConfidence * 100), x => $"{x} %", v =>
            {
                WikarIsland.App.Settings.HabitMinConfidence = v / 100.0;
                Save();
            }),
            Label("таких дней")));
        root.Children.Add(Row(Label("Не чаще одной подсказки за"),
            Combo(new[] { 15, 30, 60, 120, 240 }, WikarIsland.App.Settings.HabitIntervalMinutes, x => x < 60 ? $"{x} мин" : $"{x / 60} ч", v =>
            {
                WikarIsland.App.Settings.HabitIntervalMinutes = v;
                Save();
            })));
        root.Children.Add(status);
        root.Children.Add(Row(Button("Пересчитать привычки сейчас", () =>
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                HabitSuggester.Analyze();
                Refresh();
            });
        })));

        root.Children.Add(Title("Найденные привычки", top: 18));
        root.Children.Add(Sub("Отказ снижает вес привычки, три отказа подряд отключают её. ✕ — удалить привычку совсем."));
        root.Children.Add(habitsList);

        // ---------- обучение в общении ----------
        root.Children.Add(Title("Обучение в общении", top: 18));
        root.Children.Add(Sub("Поправки («нет, я имел в виду…», «делай по-другому») становятся правилами; если команда не распозналась, а после " +
                              "переформулировки сработала, Капсулка запоминает «ваши слова → действие». Разбор — через Groq, нужен ключ Groq."));
        root.Children.Add(Check("Учиться на поправках и просьбах «короче» / «подробнее»", WikarIsland.App.Settings.LearningEnabled, v =>
        {
            WikarIsland.App.Settings.LearningEnabled = v;
            Save();
        }));
        root.Children.Add(Check("Запоминать переформулировки как свои команды", WikarIsland.App.Settings.LearningPhrases, v =>
        {
            WikarIsland.App.Settings.LearningPhrases = v;
            Save();
        }));
        root.Children.Add(Check("Подсказывать мозгу, что открыто и что вы обычно делаете в это время", WikarIsland.App.Settings.LearningContext, v =>
        {
            WikarIsland.App.Settings.LearningContext = v;
            Save();
        }));
        root.Children.Add(Row(styleText, Button("Сбросить стиль", () =>
        {
            WikarIsland.App.Settings.LearningStyle = 0;
            Save();
            Refresh();
        })));

        root.Children.Add(Title("Выученные правила и команды", top: 18));
        root.Children.Add(rulesList);
        root.Children.Add(Row(Button("Открыть файл правил", () =>
        {
            try
            {
                Directory.CreateDirectory(LongMemory.Folder);
                string file = Path.Combine(LongMemory.Folder, "Правила.md");
                Process.Start(new ProcessStartInfo(File.Exists(file) ? file : LongMemory.Folder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        })));

        // ---------- очистка ----------
        root.Children.Add(Title("Очистка", top: 18));
        root.Children.Add(Row(Button("Очистить всё: журнал, привычки, правила и выученные команды", () =>
        {
            if (MessageBox.Show("Удалить журнал активности, найденные привычки, выученные правила, выученные команды и стиль ответов? " +
                                "Долгая память («Память.md») останется. Это нельзя отменить.",
                    "Память и обучение", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            HabitSuggester.ClearAll();
            LearningService.ClearAll();
            Refresh();
        })));

        Action onChange = Refresh;
        root.Loaded += (_, _) =>
        {
            HabitSuggester.Changed += onChange;
            LearningService.Changed += onChange;
            Refresh();
        };
        root.Unloaded += (_, _) =>
        {
            HabitSuggester.Changed -= onChange;
            LearningService.Changed -= onChange;
        };
        return root;
    }

    private static void Save() => WikarIsland.App.Settings.Save();

    private static void FillHabits(StackPanel list)
    {
        list.Children.Clear();
        IReadOnlyList<HabitPattern> patterns = HabitSuggester.Patterns;
        if (patterns.Count == 0)
        {
            list.Children.Add(Sub("Пока ничего: нужно несколько дней журнала."));
            return;
        }
        foreach (HabitPattern p in patterns.OrderBy(p => p.Type).ThenBy(p => p.Day).ThenBy(p => p.Slot))
        {
            HabitState? s = HabitSuggester.StateOf(p.Key);
            string state = s?.Disabled == true ? " · отключена"
                : p.Type == "voice" ? ""
                : s != null && s.Weight < 1 ? $" · вес {s.Weight:0.##}" : "";
            string text = $"{HabitSuggester.Describe(p)} ({Math.Round(p.Confidence * 100)} %, {p.Support} раз){state}";
            var buttons = new List<FrameworkElement>();
            if (s?.Disabled == true) buttons.Add(Button("Включить", () => HabitSuggester.Enable(p.Key)));
            buttons.Add(Button("✕", () => HabitSuggester.Forget(p.Key), "Удалить привычку"));
            list.Children.Add(Item(text, buttons));
        }
    }

    private static void FillRules(StackPanel list)
    {
        list.Children.Clear();
        List<LearnedRule> rules = LearningService.Rules();
        IReadOnlyList<UserCommand> commands = LearningService.LearnedCommands;
        if (rules.Count == 0 && commands.Count == 0)
        {
            list.Children.Add(Sub("Пока ничего не выучено."));
            return;
        }
        foreach (LearnedRule r in rules)
            list.Children.Add(Item("Правило: " + r.Line, new FrameworkElement[] { Button("✕", () => LearningService.RemoveRule(r), "Удалить правило") }));
        foreach (UserCommand c in commands)
            list.Children.Add(Item($"Команда: «{string.Join("», «", c.Phrases)}» → «{c.Value}»", new FrameworkElement[]
            {
                Button("✕", () =>
                {
                    CustomCommands.Remove(c.Id);
                    FillRules(list);
                }, "Удалить выученную команду"),
            }));
    }

    // ---------- элементы ----------

    private static TextBlock Title(string text, double top = 0) =>
        new() { Text = text, Style = Res("DockSectionTitle"), Margin = new Thickness(0, top, 0, 6) };

    private static TextBlock Sub(string text) =>
        new() { Text = text, Style = Res("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };

    private static TextBlock Label(string text) =>
        new() { Text = text, Style = Res("Body"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

    private static CheckBox Check(string text, bool value, Action<bool> set)
    {
        var box = new CheckBox
        {
            Style = Res("GlassCheckBox"),
            IsChecked = value,
            Margin = new Thickness(0, 4, 0, 4),
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
        };
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
        return box;
    }

    private static Button Button(string text, Action click, string? tip = null)
    {
        var b = new Button { Content = text, Style = Res("PillButton"), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    private static WrapPanel Row(params FrameworkElement[] items)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        foreach (FrameworkElement i in items)
        {
            i.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(i);
        }
        return row;
    }

    private static FrameworkElement Item(string text, IEnumerable<FrameworkElement> buttons)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = text, Style = Res("Body"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(label);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (FrameworkElement b in buttons) panel.Children.Add(b);
        Grid.SetColumn(panel, 1);
        grid.Children.Add(panel);
        return new Border
        {
            Child = grid,
            Padding = new Thickness(10, 6, 6, 0),
            Margin = new Thickness(0, 0, 0, 4),
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["TileBrush"],
        };
    }

    private static TextBox TimeBox(string value, Action<string> set)
    {
        var box = new TextBox { Style = Res("GlassTextBox"), Text = value, Width = 70, Margin = new Thickness(0, 0, 8, 0), ToolTip = "ЧЧ:ММ" };
        box.LostFocus += (_, _) =>
        {
            if (TimeSpan.TryParseExact(box.Text.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out TimeSpan t) && t < TimeSpan.FromDays(1))
            {
                value = $"{t:hh\\:mm}";
                box.Text = value;
                set(value);
                Save();
            }
            else
            {
                box.Text = value;
            }
        };
        return box;
    }

    private static ComboBox Combo(int[] values, int current, Func<int, string> label, Action<int> set)
    {
        var combo = new ComboBox { MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        int pick = values.OrderBy(v => Math.Abs(v - current)).First();
        foreach (int v in values) combo.Items.Add(new ComboBoxItem { Content = label(v), Tag = v, IsSelected = v == pick });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: int v }) set(v);
        };
        return combo;
    }
}
