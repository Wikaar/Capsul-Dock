using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WikarIsland.Controls;
using WikarIsland.Services;

namespace WikarIsland.Views;

/// <summary>
/// Окно JARVIS Neural Core: присланный визуализатор (<see cref="NeuralCoreControl"/>) крупно по центру на почти чёрном фоне.
/// Фаза берётся из состояния голосового помощника, пульс — из настоящего звука Капсулки (<see cref="AssistantAudioMeter"/>).
/// Окно одно; закрытие отписывает всё и освобождает визуализатор, следующее открытие создаёт его заново.
/// </summary>
public sealed class NeuralCoreWindow : Window
{
    private static NeuralCoreWindow? _instance;

    private readonly NeuralCoreControl _core = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _status;
    private bool _attached;
    private DateTime _errorUntil = DateTime.MinValue;
    private NeuralCoreState _shown = (NeuralCoreState)(-1);

    public static bool IsOpen => _instance != null;

    /// <summary>Открыть ядро (или вывести уже открытое на передний план).</summary>
    public static void Open()
    {
        if (_instance != null)
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
            return;
        }
        _instance = new NeuralCoreWindow();
        _instance.Show();
        _instance.Activate();
    }

    public static void CloseIfOpen() => _instance?.Close();

    public static void Toggle()
    {
        if (_instance != null) _instance.Close();
        else Open();
    }

    private NeuralCoreWindow()
    {
        Title = "JARVIS — Neural Core";
        Width = 640;
        Height = 660;
        MinWidth = 280;
        MinHeight = 300;
        Background = new SolidColorBrush(Color.FromRgb(4, 6, 10)); // почти чёрный
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        _status = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 18),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(150, 155, 238, 255)),
            IsHitTestVisible = false,
        };
        TextOptions.SetTextFormattingMode(_status, TextFormattingMode.Display);
        Content = new Grid { Children = { _core, _status } };

        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.SetDwmInt(new WindowInteropHelper(this).Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_attached) return;
        _attached = true;
        App.Voice.Changed += UpdateState;
        App.Speech.SpeakingChanged += UpdateState;
        AssistantAudioMeter.Error += OnError;
        AssistantAudioMeter.Attach();
        // значения звука переносятся в ядро на том же кадре отрисовки WPF, на котором оно рисуется (без своего таймера)
        CompositionTarget.Rendering += OnRendering;
        UpdateState();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        Detach();
    }

    protected override void OnClosed(EventArgs e)
    {
        Detach();
        _core.Dispose();
        if (ReferenceEquals(_instance, this)) _instance = null;
        base.OnClosed(e);
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        CompositionTarget.Rendering -= OnRendering;
        App.Voice.Changed -= UpdateState;
        App.Speech.SpeakingChanged -= UpdateState;
        AssistantAudioMeter.Error -= OnError;
        AssistantAudioMeter.Detach();
    }

    /// <summary>Свёрнутое окно не рисуем: визуализатор сам пропускает кадры, когда он не виден.</summary>
    private void OnStateChanged(object? sender, EventArgs e) =>
        _core.Visibility = WindowState == WindowState.Minimized ? Visibility.Hidden : Visibility.Visible;

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_attached) return;
        if (_shown == NeuralCoreState.Error && DateTime.Now >= _errorUntil) UpdateState();
        _core.SetAudioLevel(AssistantAudioMeter.Level);
        _core.SetFrequencyBands(AssistantAudioMeter.Bass, AssistantAudioMeter.Mid, AssistantAudioMeter.High);
    }

    private void OnError()
    {
        _errorUntil = DateTime.Now.AddSeconds(2.5);
        UpdateState();
    }

    /// <summary>
    /// Фаза — по состоянию помощника (оно главное). Вне разговора Капсулка тоже может говорить
    /// (предупреждения, прослушивание голоса в настройках) — тогда тоже «говорю».
    /// </summary>
    private void UpdateState()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(UpdateState));
            return;
        }
        if (!_attached) return;
        NeuralCoreState state = DateTime.Now < _errorUntil ? NeuralCoreState.Error : App.Voice.State switch
        {
            VoiceState.Listening => NeuralCoreState.Listening,
            VoiceState.Thinking => NeuralCoreState.Thinking,
            VoiceState.Speaking => NeuralCoreState.Speaking,
            _ => App.Speech.IsSpeaking ? NeuralCoreState.Speaking : NeuralCoreState.Standby,
        };
        if (state == _shown) return;
        _shown = state;
        _core.SetState(state);
        _status.Text = "JARVIS · " + state switch
        {
            NeuralCoreState.Listening => "СЛУШАЮ",
            NeuralCoreState.Thinking => "ДУМАЮ",
            NeuralCoreState.Speaking => "ГОВОРЮ",
            NeuralCoreState.Error => "СБОЙ",
            _ => "ОЖИДАНИЕ",
        };
    }
}
