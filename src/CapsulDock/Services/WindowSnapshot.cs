using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CapsulDock.Services;

/// <summary>Снимок окна программы и где оно стояло (физические пиксели). Живёт только в памяти.</summary>
internal sealed record WindowPicture(BitmapSource Image, Native.RECT Bounds)
{
    /// <summary>Копия поменьше — чтобы запомненные снимки свёрнутых окон не занимали сотни мегабайт.</summary>
    public WindowPicture Small(int maxSide = 1600)
    {
        double k = maxSide / (double)Math.Max(Image.PixelWidth, Image.PixelHeight);
        if (k >= 1) return this;
        var small = new CachedBitmap(new TransformedBitmap(Image, new ScaleTransform(k, k)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        small.Freeze();
        return this with { Image = small };
    }
}

internal static class WindowSnapshot
{
    /// <param name="onTop">Окно впереди и ничем не закрыто: берём картинку прямо с экрана — так быстрее и точнее.</param>
    public static WindowPicture? Take(IntPtr hwnd, bool onTop)
    {
        if (Native.IsIconic(hwnd) || !Native.FrameBounds(hwnd, out Native.RECT r) || r.Width < 20 || r.Height < 20) return null;
        IntPtr screen = GetDC(IntPtr.Zero), mem = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            mem = CreateCompatibleDC(screen);
            if (onTop)
            {
                bmp = CreateCompatibleBitmap(screen, r.Width, r.Height);
                old = SelectObject(mem, bmp);
                if (!BitBlt(mem, 0, 0, r.Width, r.Height, screen, r.Left, r.Top, 0x00CC0020 /* SRCCOPY */)) return null;
                return Make(ref old, mem, bmp, new Int32Rect(0, 0, r.Width, r.Height), r);
            }
            // PrintWindow рисует окно вместе с невидимой рамкой — её отрезаем
            if (!Native.GetWindowRect(hwnd, out Native.RECT full) || full.Width <= 0 || full.Height <= 0) return null;
            bmp = CreateCompatibleBitmap(screen, full.Width, full.Height);
            old = SelectObject(mem, bmp);
            if (!PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */)) return null;
            int x = Math.Clamp(r.Left - full.Left, 0, full.Width - 1), y = Math.Clamp(r.Top - full.Top, 0, full.Height - 1);
            return Make(ref old, mem, bmp, new Int32Rect(x, y, Math.Min(r.Width, full.Width - x), Math.Min(r.Height, full.Height - y)), r);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            return null;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static WindowPicture Make(ref IntPtr old, IntPtr mem, IntPtr bmp, Int32Rect part, Native.RECT bounds)
    {
        SelectObject(mem, old);
        old = IntPtr.Zero;
        BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, part, BitmapSizeOptions.FromEmptyOptions());
        // у снимка экрана прозрачность случайная — считаем его непрозрачным
        var opaque = new CachedBitmap(new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        opaque.Freeze();
        return new WindowPicture(opaque, bounds);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hWnd, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint op);
}
