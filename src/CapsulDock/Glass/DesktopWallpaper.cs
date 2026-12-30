using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CapsulDock.Services;

namespace CapsulDock.Glass;

/// <summary>Обои одного монитора: картинка (null — просто цвет) и место, где она лежит на экране.</summary>
internal sealed record WallpaperView(ImageSource? Image, ScreenBox Place, bool Tiled, Color Background);

/// <summary>Обои рабочего стола по мониторам. Картинка читается в фоне, одна на все стёкла.</summary>
internal static class DesktopWallpaper
{
    /// <summary>Шире этого не раскрываем: под стеклом мелкие детали не видны, а память они занимают.</summary>
    private const int MaxDecode = 2560;

    private sealed record Source(string Device, string Path, DateTime Written, WallpaperFit Fit, ScreenBox Area, Color Background);

    private static Dictionary<string, WallpaperView> _views = new();
    private static List<Source> _sources = new();
    private static bool _busy, _failed;

    /// <summary>Обои сменились — стёклам перерисоваться.</summary>
    public static event Action? Changed;

    public static WallpaperView? For(string device) => _views.GetValueOrDefault(device);

    /// <summary>Спросить у Windows, что сейчас на рабочем столе; картинки перечитать, только если что-то поменялось.</summary>
    public static async void Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            List<Source> now = Ask();
            if (now.SequenceEqual(_sources)) return;
            Dictionary<string, WallpaperView> views = await Task.Run(() => Load(now));
            _sources = now;
            _views = views;
            _failed = false;
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            // спрашиваем раз в полминуты — одну и ту же ошибку пишем один раз
            if (!_failed) Log.Error(new InvalidOperationException("Стекло: обои не прочитались", ex));
            _failed = true;
        }
        finally
        {
            _busy = false;
        }
    }

    public static void Forget()
    {
        _sources = new();
        _views = new();
    }

    private static List<Source> Ask()
    {
        var list = new List<Source>();
        List<MonitorInfo> monitors = Monitors.All();
        var com = (IDesktopWallpaper)new DesktopWallpaperClass();
        try
        {
            var fit = (WallpaperFit)com.GetPosition();
            uint bgr = com.GetBackgroundColor();
            Color background = Color.FromRgb((byte)bgr, (byte)(bgr >> 8), (byte)(bgr >> 16));
            for (uint i = 0; i < com.GetMonitorDevicePathCount(); i++)
            {
                string id = com.GetMonitorDevicePathAt(i);
                // у отключённого монитора места нет; в списке Windows он остаётся
                if (com.GetMonitorRECT(id, out Native.RECT r) != 0) continue;
                MonitorInfo? m = monitors.FirstOrDefault(x => x.Bounds.Left == r.Left && x.Bounds.Top == r.Top);
                if (m == null) continue;
                if (com.GetWallpaper(id, out string path) != 0) path = "";
                list.Add(new Source(m.Device, path, path.Length > 0 && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default,
                    fit, fit == WallpaperFit.Span ? Whole(monitors) : Box(m.Bounds), background));
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(com);
        }
        return list;
    }

    private static ScreenBox Box(Native.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    private static ScreenBox Whole(List<MonitorInfo> monitors)
    {
        double left = monitors.Min(m => m.Bounds.Left), top = monitors.Min(m => m.Bounds.Top);
        return new ScreenBox(left, top, monitors.Max(m => m.Bounds.Right) - left, monitors.Max(m => m.Bounds.Bottom) - top);
    }

    private static Dictionary<string, WallpaperView> Load(List<Source> sources)
    {
        var images = new Dictionary<string, (ImageSource? Image, double W, double H)>(StringComparer.OrdinalIgnoreCase);
        var views = new Dictionary<string, WallpaperView>();
        foreach (Source s in sources)
        {
            if (!images.TryGetValue(s.Path, out var image)) images[s.Path] = image = Read(s.Path);
            views[s.Device] = new WallpaperView(image.Image, GlassRules.Image(s.Fit, s.Area, image.W, image.H), s.Fit == WallpaperFit.Tile, s.Background);
        }
        return views;
    }

    private static (ImageSource?, double, double) Read(string path)
    {
        if (path.Length == 0 || !File.Exists(path)) return default;
        try
        {
            using FileStream file = File.OpenRead(path);
            BitmapFrame head = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int w = head.PixelWidth, h = head.PixelHeight;
            file.Position = 0;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            img.StreamSource = file;
            if (w > MaxDecode) img.DecodePixelWidth = MaxDecode;
            img.EndInit();
            img.Freeze();
            return (img, w, h);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or COMException)
        {
            Log.Error(new InvalidOperationException("Стекло: картинка обоев не открылась", ex));
            return default;
        }
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass
    {
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Native.RECT rect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
    }
}
