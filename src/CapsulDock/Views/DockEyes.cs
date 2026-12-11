using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WikarIsland.Controls;

namespace CapsulDock.Views;

/// <summary>
/// Глаза Капсулы по центру дока — вместо пилюли сверху экрана. Следят за курсором, моргают и засыпают,
/// как в самой Капсуле. Клик — открыть или закрыть панель Капсулы со всем управлением (она вырастает над глазами),
/// правый клик — меню: Neural Core и настройки Капсулы.
/// </summary>
internal sealed class DockEyes : Border
{
    private readonly EyesControl _eyes = new();

    public DockEyes(double size)
    {
        Width = size * 1.45;
        Height = size;
        VerticalAlignment = VerticalAlignment.Bottom;
        Background = Brushes.Transparent; // ловим клик по всей плитке, а не только по зрачкам
        Cursor = Cursors.Hand;
        ToolTip = "Капсула — нажмите, чтобы открыть";
        Child = new Viewbox
        {
            Child = _eyes,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(size * 0.1, size * 0.18, size * 0.1, size * 0.18),
        };
        ApplyStyle();

        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            App.EyesClicked(this);
        };

        var core = new MenuItem();
        core.Click += (_, _) => WikarIsland.Views.NeuralCoreWindow.Toggle();
        var settings = new MenuItem { Header = "Настройки Капсулы" };
        settings.Click += (_, _) =>
        {
            App.LastEyes = this;
            WikarIsland.App.Panel.ShowTab("settings", activate: true);
        };
        // микрофон помощника: выключить — он перестаёт слушать слово-активатор
        var mic = new MenuItem();
        mic.Click += (_, _) => WikarIsland.App.Voice.SetMuted(!WikarIsland.App.Settings.MicMuted);
        var assistant = new MenuItem { Header = "Голосовой помощник…" };
        assistant.Click += (_, _) => AssistantSettingsWindow.ShowSingle();
        var screen = new MenuItem { Header = "Что у меня на экране?" };
        screen.Click += (_, _) => Services.ScreenAsk.Start("что у меня на экране", Services.ScreenAskRules.DefaultQuestion);
        var menu = new ContextMenu();
        menu.Items.Add(screen);
        menu.Items.Add(new Separator());
        menu.Items.Add(mic);
        menu.Items.Add(new Separator());
        menu.Items.Add(core);
        menu.Items.Add(assistant);
        menu.Items.Add(settings);
        menu.Opened += (_, _) =>
        {
            bool ready = WikarIsland.App.Started;
            core.IsEnabled = settings.IsEnabled = mic.IsEnabled = assistant.IsEnabled = ready;
            screen.Visibility = App.Config.ScreenAskEnabled ? Visibility.Visible : Visibility.Collapsed;
            screen.IsEnabled = ready;
            mic.Header = ready && WikarIsland.App.Settings.MicMuted ? "Включить микрофон" : "Выключить микрофон";
            core.Header = WikarIsland.Views.NeuralCoreWindow.IsOpen ? "Закрыть Neural Core" : "Neural Core (Капсуль)";
        };
        ContextMenu = menu;
    }

    /// <summary>Стиль глаз — из настроек Капсулы (Настройки → Капсула → Глаза).</summary>
    public void ApplyStyle()
    {
        // настройки Капсулы читаются раньше, чем она дозапустится (Started), — поэтому проверяем сами настройки
        if (WikarIsland.App.Settings is { } settings) _eyes.EyeStyle = settings.EyeStyle;
    }

    /// <summary>Где глаза на экране (DIP): по ширине — плитка глаз, по высоте — вся полка дока.</summary>
    public Rect? ScreenRect(FrameworkElement shelf)
    {
        if (!IsVisible || PresentationSource.FromVisual(this) == null) return null;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Point eyes = PointToScreen(new Point(0, 0));
        Point top = shelf.PointToScreen(new Point(0, 0));
        return new Rect(eyes.X / dpi.DpiScaleX, top.Y / dpi.DpiScaleY,
            ActualWidth, shelf.ActualHeight);
    }
}
