using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Прозрачное окно поверх экрана, в котором снимок программы «стекает» в значок дока или вытекает из него.
/// Клики проходят насквозь. Форму считает <see cref="GenieMath"/>, рисует видеокарта (сетка с текстурой).
/// </summary>
internal sealed class GenieWindow : Window
{
    private const int Rows = 56, Columns = 10;
    private const double Hidden = 1 / 255.0;

    private readonly string _effect;
    private readonly GenieBox _from, _to;
    private readonly Native.RECT _area;
    private readonly MeshGeometry3D _mesh = new();
    private readonly Viewport3D _view;
    private readonly Stopwatch _clock = new();
    private double _start, _end, _ms;
    private Action? _done;
    private TimeSpan _lastFrame = TimeSpan.MinValue;

    /// <summary>Сколько кадров показано за последнее проигрывание — для журнала.</summary>
    public int Frames { get; private set; }

    public GenieWindow(WindowPicture picture, Native.RECT icon, string effect)
    {
        _effect = effect;
        Native.RECT w = picture.Bounds;
        _area = new Native.RECT
        {
            Left = Math.Min(w.Left, icon.Left), Top = Math.Min(w.Top, icon.Top),
            Right = Math.Max(w.Right, icon.Right), Bottom = Math.Max(w.Bottom, icon.Bottom),
        };
        _from = Box(w);
        _to = Box(icon);

        Title = "Capsul Dock — анимация окна";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        // почти невидимо, но не ноль: при нуле WPF не готовит картинку, и первый кадр запаздывает
        Opacity = Hidden;

        var brush = new ImageBrush(picture.Image) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) };
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        BuildMesh();
        _view = new Viewport3D
        {
            ClipToBounds = false,
            // ширина камеры — в пикселях экрана, поэтому масштаб монитора здесь не важен
            Camera = new OrthographicCamera(new Point3D(0, 0, 10), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), Math.Max(1, _area.Width)),
            Children =
            {
                new ModelVisual3D
                {
                    Content = new Model3DGroup
                    {
                        Children = { new AmbientLight(Colors.White), new GeometryModel3D(_mesh, new DiffuseMaterial(brush)) },
                    },
                },
            },
        };
        Content = new Grid { Children = { _view } };
        Closed += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    private GenieBox Box(Native.RECT r) => new(r.Left - _area.Left, r.Top - _area.Top, r.Right - _area.Left, r.Bottom - _area.Top);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr h = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(h);
        Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE);
        Place(h);
    }

    private void Place(IntPtr h) =>
        Native.SetWindowPos(h, Native.HWND_TOPMOST, _area.Left, _area.Top, _area.Width, _area.Height, Native.SWP_NOACTIVATE);

    /// <summary>Создать окно заранее, но ничего не показывать: картинка готова, первый кадр не запаздывает.</summary>
    /// <param name="t">С какого момента эффект начнётся: 0 — окно на месте, 1 — в значке.</param>
    public void Prepare(double t)
    {
        Shape(t);
        Show();
        // после показа WPF мог пересчитать размер под масштаб монитора
        Place(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Проиграть от одного положения к другому.</summary>
    public void Play(double from, double to, double ms, Action done)
    {
        _start = from;
        _end = to;
        _ms = Math.Max(1, ms);
        _done = done;
        Frames = 0;
        Shape(from);
        Opacity = 1;
        _clock.Restart();
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // WPF иногда вызывает событие дважды за кадр
        if (e is RenderingEventArgs r)
        {
            if (r.RenderingTime == _lastFrame) return;
            _lastFrame = r.RenderingTime;
        }
        Frames++;
        double k = Math.Min(1, _clock.Elapsed.TotalMilliseconds / _ms);
        double t = _start + (_end - _start) * k;
        Shape(t);
        // у самого значка картинка растворяется в нём
        _view.Opacity = t > 0.9 ? Math.Max(0, (1 - t) / 0.1) : 1;
        if (k < 1) return;
        CompositionTarget.Rendering -= OnFrame;
        Action? done = _done;
        _done = null;
        done?.Invoke();
    }

    private void BuildMesh()
    {
        var tex = new PointCollection((Rows + 1) * (Columns + 1));
        var tri = new Int32Collection(Rows * Columns * 6);
        for (int y = 0; y <= Rows; y++)
            for (int x = 0; x <= Columns; x++)
                tex.Add(new Point(x / (double)Columns, y / (double)Rows));
        for (int y = 0; y < Rows; y++)
            for (int x = 0; x < Columns; x++)
            {
                int a = y * (Columns + 1) + x, b = a + 1, c = a + Columns + 1, d = c + 1;
                foreach (int i in new[] { a, c, b, b, c, d }) tri.Add(i);
            }
        tex.Freeze();
        tri.Freeze();
        _mesh.TextureCoordinates = tex;
        _mesh.TriangleIndices = tri;
    }

    private void Shape(double t)
    {
        var points = new Point3DCollection((Rows + 1) * (Columns + 1));
        double cx = _area.Width / 2.0, cy = _area.Height / 2.0;
        for (int y = 0; y <= Rows; y++)
        {
            GenieRow r = GenieMath.Row(_effect, t, y / (double)Rows, _from, _to);
            for (int x = 0; x <= Columns; x++)
                points.Add(new Point3D(r.Left + (r.Right - r.Left) * x / Columns - cx, cy - r.Y, 0));
        }
        points.Freeze();
        _mesh.Positions = points;
    }
}
