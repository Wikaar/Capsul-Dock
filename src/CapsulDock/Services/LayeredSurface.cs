using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using WF = System.Windows.Forms;

namespace CapsulDock.Services;

/// <summary>
/// Окно с попиксельной прозрачностью, которому кадр отдают готовым (UpdateLayeredWindow). Поверх остальных, без фокуса
/// и кнопки на панели задач. Там, где пиксель совсем прозрачный, мышь попадает в окна под ним.
/// </summary>
internal sealed class LayeredSurface : WF.NativeWindow, IDisposable
{
    /// <summary>Сообщение окна: вернуть результат или null — обработать как обычно.</summary>
    public delegate IntPtr? MessageHandler(int msg, IntPtr wParam, IntPtr lParam);

    private readonly MessageHandler? _handler;
    private IntPtr _dc, _bitmap, _old, _bits;
    private int _width, _height;
    private bool _disposed;

    public LayeredSurface(string title, bool clickThrough, MessageHandler? handler = null)
    {
        _handler = handler;
        const int popup = unchecked((int)0x80000000), layered = 0x80000, toolWindow = 0x80, topmost = 8;
        CreateHandle(new WF.CreateParams
        {
            Caption = title,
            Style = popup,
            ExStyle = layered | toolWindow | topmost | Native.WS_EX_NOACTIVATE | (clickThrough ? Native.WS_EX_TRANSPARENT : 0),
        });
    }

    /// <summary>Показать кадр (BGRA, прозрачность умножена) в точке экрана: место, размер и содержимое меняются разом.</summary>
    public void Update(byte[] pixels, int width, int height, int x, int y)
    {
        if (_disposed) return;
        if (width != _width || height != _height) Resize(width, height);
        Marshal.Copy(pixels, 0, _bits, width * height * 4);
        var at = new Native.POINT { X = x, Y = y };
        var size = new Native.POINT { X = width, Y = height };
        var zero = new Native.POINT();
        var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
        if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref at, ref size, _dc, ref zero, 0, ref blend, 2 /* ULW_ALPHA */))
            throw new Win32Exception();
    }

    public void Move(int x, int y) =>
        Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

    public void Show(bool visible)
    {
        const uint show = 0x40, hide = 0x80;
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE | (visible ? show : hide));
    }

    private void Resize(int width, int height)
    {
        Free();
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height /* строки сверху вниз */, Planes = 1, BitCount = 32 };
        _dc = CreateCompatibleDC(IntPtr.Zero);
        _bitmap = CreateDIBSection(_dc, ref info, 0, out _bits, IntPtr.Zero, 0);
        if (_dc == IntPtr.Zero || _bitmap == IntPtr.Zero)
        {
            Free();
            throw new InvalidOperationException($"Windows не дала память под кадр {width}×{height}");
        }
        _old = SelectObject(_dc, _bitmap);
        _width = width;
        _height = height;
    }

    private void Free()
    {
        if (_old != IntPtr.Zero) SelectObject(_dc, _old);
        if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
        if (_dc != IntPtr.Zero) DeleteDC(_dc);
        _dc = _bitmap = _old = _bits = IntPtr.Zero;
        _width = _height = 0;
    }

    protected override void WndProc(ref WF.Message m)
    {
        try
        {
            if (_handler?.Invoke(m.Msg, m.WParam, m.LParam) is { } result)
            {
                m.Result = result;
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex); // исключение не должно уйти в Windows
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DestroyHandle();
        Free();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important, Colors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr screen, ref Native.POINT at, ref Native.POINT size, IntPtr source,
        ref Native.POINT from, int key, ref BlendFunction blend, int flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
}
