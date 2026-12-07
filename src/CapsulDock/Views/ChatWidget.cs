using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CapsulDock.Services;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>Одна реплика чата: кто сказал и что (текст ответа дописывается, пока он приходит).</summary>
public sealed class ChatMessage
{
    public bool Mine { get; init; }
    public string Text { get; set; } = "";
    public DateTime At { get; init; } = DateTime.Now;
}

/// <summary>
/// Виджет «Чат с Капсулкой»: пишешь ей текстом — она отвечает здесь же тем мозгом, что выбран в настройках
/// (Groq, Gemini, Claude, ChatGPT), выполняет команды и, если включён динамик, говорит ответ голосом.
/// Переписка общая для всех копий виджета (рабочий стол, Капс-экран) и живёт, пока запущен док.
/// </summary>
public sealed class ChatPanel : LivePanel
{
    private const double PanelWidth = 340;
    private const int MaxMessages = 60;

    private static readonly List<ChatMessage> History = new();
    private static bool _busy;
    private static event Action? HistoryChanged;

    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input;
    private readonly Button _send, _voice;
    private readonly TextBlock _status;

    public ChatPanel()
    {
        Width = PanelWidth;

        // шапка: имя, состояние, динамик, очистка
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var clear = Glyph("", ClearHistory, 13);
        clear.ToolTip = "Очистить переписку";
        _voice = Glyph("", ToggleVoice, 14);
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(_voice, Dock.Right);
        head.Children.Add(clear);
        head.Children.Add(_voice);
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Text("Капсулка", 15, weight: FontWeights.SemiBold));
        _status = Text("", 11.5, sub: true);
        title.Children.Add(_status);
        head.Children.Add(title);
        Children.Add(head);

        _scroll = new ScrollViewer
        {
            Height = 270,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _list,
            Focusable = false,
        };
        Children.Add(_scroll);

        // поле ввода и кнопка отправки
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        _send = Glyph("", () => _ = SendAsync(), 15);
        _send.ToolTip = "Отправить (Enter)";
        _send.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(_send, Dock.Right);
        row.Children.Add(_send);
        _input = new TextBox
        {
            Style = Res<Style>("GlassTextBox"),
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 90,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ToolTip = "Enter — отправить, Shift+Enter — новая строка",
        };
        _input.PreviewKeyDown += OnInputKey;
        // виджет обычно не берёт фокус (лежит под окнами) — по клику в поле он берёт клавиатуру, пока не потеряет фокус
        _input.PreviewMouseLeftButtonDown += (_, _) => FocusInput();
        row.Children.Add(_input);
        Children.Add(row);
    }

    protected override void Subscribe() => HistoryChanged += Refresh;
    protected override void Unsubscribe() => HistoryChanged -= Refresh;

    protected override void Refresh()
    {
        _voice.Content = App.Config.ChatVoice ? "" : "";
        _voice.ToolTip = App.Config.ChatVoice ? "Ответы звучат голосом — выключить" : "Ответы только текстом — включить голос";
        _status.Text = _busy ? "думает…" : BrainName();
        _send.IsEnabled = !_busy;

        _list.Children.Clear();
        if (History.Count == 0)
        {
            var hint = Text("Напишите Капсулке: вопрос («что такое квазар?») или команду («включи радио джаз», «следи за ценой Cyberpunk в Steam»).", 12.5, sub: true);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            hint.Margin = new Thickness(2, 6, 2, 0);
            _list.Children.Add(hint);
        }
        foreach (ChatMessage m in History) _list.Children.Add(Bubble(m));
        _scroll.ScrollToEnd();
    }

    /// <summary>Каким мозгом сейчас отвечает Капсулка — видно под именем.</summary>
    private static string BrainName()
    {
        if (!WikarIsland.App.Started) return "запускается…";
        return AssistantService.AiConfigured ? AssistantService.Preset.Name : "мозг не подключён — вопросы откроются в ChatGPT";
    }

    private static FrameworkElement Bubble(ChatMessage m)
    {
        bool typing = !m.Mine && m.Text.Length == 0;
        var text = new TextBlock
        {
            Text = typing ? "•••" : m.Text,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = Res<FontFamily>("UiFont"),
            Foreground = Res<Brush>(typing ? "SubTextBrush" : "TextBrush"),
        };
        if (typing)
            text.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(600))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
            });

        var bubble = new Border
        {
            Child = text,
            Padding = new Thickness(11, 7, 11, 8),
            Margin = m.Mine ? new Thickness(48, 3, 2, 3) : new Thickness(2, 3, 48, 3),
            HorizontalAlignment = m.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            CornerRadius = m.Mine ? new CornerRadius(14, 14, 4, 14) : new CornerRadius(14, 14, 14, 4),
            Background = m.Mine ? MineBrush : Res<Brush>("TileBrush"),
            ToolTip = m.At.ToString("HH:mm"),
        };
        if (!typing) bubble.ContextMenu = CopyMenu(m.Text);
        return bubble;
    }

    /// <summary>Свои сообщения — полупрозрачным акцентом темы.</summary>
    private static Brush MineBrush
    {
        get
        {
            Color accent = Res<SolidColorBrush>("AccentBrush").Color;
            return new SolidColorBrush(Color.FromArgb(0x70, accent.R, accent.G, accent.B));
        }
    }

    private static ContextMenu CopyMenu(string text)
    {
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "Копировать" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); } catch { /* буфер занят */ }
        };
        menu.Items.Add(copy);
        return menu;
    }

    private void FocusInput()
    {
        (Window.GetWindow(this) as ITypingHost)?.BeginTyping();
        Dispatcher.BeginInvoke(() =>
        {
            _input.Focus();
            Keyboard.Focus(_input);
        }, DispatcherPriority.Input);
    }

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        _ = SendAsync();
    }

    private void ToggleVoice()
    {
        App.Config.ChatVoice = !App.Config.ChatVoice;
        App.Config.Save();
        if (!App.Config.ChatVoice) WikarIsland.App.Speech?.Stop();
        HistoryChanged?.Invoke();
    }

    private static void ClearHistory()
    {
        if (_busy) return;
        History.Clear();
        HistoryChanged?.Invoke();
    }

    private static void Add(ChatMessage m)
    {
        History.Add(m);
        while (History.Count > MaxMessages) History.RemoveAt(0);
    }

    private async Task SendAsync()
    {
        string text = _input.Text.Trim();
        if (text.Length == 0 || _busy) return;
        if (!WikarIsland.App.Started)
        {
            _status.Text = "Капсулка ещё запускается — секунду…";
            return;
        }
        _input.Clear();
        Add(new ChatMessage { Mine = true, Text = text });
        var reply = new ChatMessage { Mine = false };
        Add(reply);
        _busy = true;
        HistoryChanged?.Invoke();

        Dispatcher ui = Dispatcher;
        bool voice = App.Config.ChatVoice;
        var streamed = new StringBuilder();
        Channel<string>? sentences = voice ? Channel.CreateUnbounded<string>() : null;
        Task? speaking = null;

        // ответ ИИ приходит по предложениям — показываем (и говорим) сразу, не дожидаясь конца
        void OnSentence(string sentence) => ui.BeginInvoke(() =>
        {
            if (streamed.Length > 0) streamed.Append(' ');
            streamed.Append(sentence.Trim());
            reply.Text = streamed.ToString();
            HistoryChanged?.Invoke();
            if (sentences != null)
            {
                speaking ??= WikarIsland.App.Speech.SpeakStreamAsync(sentences.Reader);
                sentences.Writer.TryWrite(sentence);
            }
        });

        try
        {
            AssistantReply r = await WikarIsland.App.Assistant.HandleAsync(text, OnSentence);
            await ui.InvokeAsync(() => { }, DispatcherPriority.Background); // дождаться последних предложений
            string final = r.Text.Trim();
            if (final.Length > 0 && (!r.Spoken || streamed.Length == 0))
            {
                reply.Text = final;
                // ответ пришёл целиком (быстрая команда или короткий ответ) — тоже вслух, если включён голос
                if (sentences != null && !r.Spoken)
                {
                    speaking ??= WikarIsland.App.Speech.SpeakStreamAsync(sentences.Reader);
                    sentences.Writer.TryWrite(final);
                }
            }
            if (reply.Text.Length == 0) reply.Text = "Готово.";
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            reply.Text = "Не получилось: " + ex.Message;
        }
        finally
        {
            sentences?.Writer.TryComplete();
            _busy = false;
            HistoryChanged?.Invoke();
            if (_input.IsKeyboardFocusWithin || Window.GetWindow(this)?.IsActive == true) _input.Focus();
        }
    }
}
