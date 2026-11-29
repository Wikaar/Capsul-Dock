using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace CapsulDock.Services;

/// <summary>Что играет сейчас — снимок для виджета.</summary>
public sealed class MediaInfo
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public bool IsPlaying { get; init; }
    public ImageSource? Cover { get; init; }
}

/// <summary>
/// Системные медиа-контролы Windows (как во всплывающем окне громкости): Яндекс Музыка, Spotify,
/// браузеры с YouTube, встроенный плеер Капсулы и т. д.
///
/// У одной программы может быть несколько сессий сразу — у Капсулы своя на радио, на Яндекс Музыку и т. д.,
/// и все с одинаковым именем приложения. Поэтому сессия выбирается заново при каждом обновлении:
/// из играющих — та, что начала играть последней.
/// </summary>
public sealed class MediaService
{
    private static readonly HttpClient Http = CreateHttp();
    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    /// <summary>Подписанные сессии по их адресу в Windows (обёртки .NET могут создаваться заново при каждом опросе).</summary>
    private readonly Dictionary<IntPtr, GlobalSystemMediaTransportControlsSession> _subscribed = new();
    /// <summary>Когда сессия начала играть — чтобы из нескольких играющих брать последнюю.</summary>
    private readonly Dictionary<IntPtr, DateTime> _startedAt = new();
    private readonly Dictionary<string, ImageSource?> _covers = new();
    private readonly HashSet<string> _lookups = new();

    public MediaInfo? Current { get; private set; }
    public event Action? Changed;

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CapsulDock (+https://github.com/Wikaar/Capsul-Dock)");
        return h;
    }

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => _ui.BeginInvoke(() => _ = RefreshAsync());
            _manager.SessionsChanged += (_, _) => _ui.BeginInvoke(() => _ = RefreshAsync());
            // события приходят не от всех плееров — подстраховываемся опросом
            _poll.Tick += (_, _) => _ = RefreshAsync();
            _poll.Start();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    /// <summary>Постоянный «адрес» сессии: один и тот же для одной сессии, какой бы обёрткой её ни вернул Windows.</summary>
    private static IntPtr Id(GlobalSystemMediaTransportControlsSession s)
    {
        try { return ((WinRT.IWinRTObject)s).NativeObject.ThisPtr; }
        catch { return IntPtr.Zero; }
    }

    private void Subscribe(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        var alive = new HashSet<IntPtr>();
        foreach (var s in sessions)
        {
            IntPtr id = Id(s);
            alive.Add(id);
            if (_subscribed.ContainsKey(id)) continue;
            _subscribed[id] = s;
            s.MediaPropertiesChanged += OnSessionChanged;
            s.PlaybackInfoChanged += OnSessionChanged;
            if (IsPlaying(s)) MarkStarted(s);
        }
        // закрытые сессии — отписываемся
        foreach (IntPtr gone in _subscribed.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            var old = _subscribed[gone];
            try
            {
                old.MediaPropertiesChanged -= OnSessionChanged;
                old.PlaybackInfoChanged -= OnSessionChanged;
            }
            catch
            {
                // сессия уже уничтожена
            }
            _subscribed.Remove(gone);
            _startedAt.Remove(gone);
        }
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        // заиграла — запоминаем момент: эта сессия теперь «главная»; встала на паузу — забываем
        bool playing = IsPlaying(sender);
        IntPtr id = Id(sender);
        _ui.BeginInvoke(() =>
        {
            if (playing)
            {
                if (!_startedAt.TryGetValue(id, out DateTime at) || at == DateTime.MinValue) _startedAt[id] = DateTime.UtcNow;
            }
            else
            {
                _startedAt[id] = DateTime.MinValue;
            }
            _ = RefreshAsync();
        });
    }

    private void MarkStarted(GlobalSystemMediaTransportControlsSession s) => _startedAt[Id(s)] = DateTime.UtcNow;

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }

    private GlobalSystemMediaTransportControlsSession? PickSession()
    {
        if (_manager == null) return null;
        try
        {
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = _manager.GetSessions();
            Subscribe(sessions);
            var playing = sessions.Where(IsPlaying).ToList();
            if (playing.Count > 0)
            {
                // сессия, которая заиграла последней (Яндекс Музыка после радио и т. п.)
                foreach (var p in playing)
                {
                    // играет, но момент начала не застали (опрос) — считаем, что начала сейчас
                    IntPtr id = Id(p);
                    if (!_startedAt.TryGetValue(id, out DateTime at) || at == DateTime.MinValue) _startedAt[id] = DateTime.UtcNow;
                }
                return playing.OrderByDescending(p => _startedAt[Id(p)]).First();
            }
            // ничего не играет — оставляем ту, что была (на паузе), иначе текущую по мнению Windows
            if (_session != null)
            {
                IntPtr cur = Id(_session);
                GlobalSystemMediaTransportControlsSession? same = sessions.FirstOrDefault(x => Id(x) == cur);
                if (same != null) return same;
            }
            return _manager.GetCurrentSession() ?? sessions.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private async Task RefreshAsync()
    {
        if (!await _gate.WaitAsync(0)) return; // обновление уже идёт
        try
        {
            var s = PickSession();
            _session = s;
            if (s == null)
            {
                Publish(null);
                return;
            }
            var props = await s.TryGetMediaPropertiesAsync();
            if (props == null || string.IsNullOrWhiteSpace(props.Title))
            {
                Publish(null);
                return;
            }
            string title = props.Title;
            string artist = props.Artist ?? "";
            string key = s.SourceAppUserModelId + "|" + title + "|" + artist;
            if (!_covers.TryGetValue(key, out ImageSource? cover))
            {
                cover = await ReadImageAsync(props.Thumbnail);
                _covers[key] = cover;
                if (_covers.Count > 60) _covers.Remove(_covers.Keys.First());
                // плеер не дал обложку (или её не прочитать из другой программы) — ищем по названию песни
                if (cover == null) _ = LookupCoverAsync(key, artist, title);
            }
            var info = new MediaInfo
            {
                Title = title,
                Artist = artist,
                IsPlaying = IsPlaying(s),
                Cover = cover,
            };
            // обновляем, только если что-то изменилось — иначе виджет перерисовывается при каждом опросе
            if (Current == null || Current.Title != info.Title || Current.Artist != info.Artist
                || Current.IsPlaying != info.IsPlaying || Current.Cover != info.Cover)
                Publish(info);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Publish(MediaInfo? info)
    {
        if (info == null && Current == null) return;
        Current = info;
        Changed?.Invoke();
    }

    // ---------- обложки ----------

    private static async Task<ImageSource?> ReadImageAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;
        try
        {
            using IRandomAccessStreamWithContentType stream = await reference.OpenReadAsync();
            using Stream net = stream.AsStreamForRead();
            var ms = new MemoryStream();
            await net.CopyToAsync(ms);
            return FromBytes(ms.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? FromBytes(byte[] bytes)
    {
        if (bytes.Length < 16) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(bytes);
            img.DecodePixelWidth = 300;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Обложка песни из каталога iTunes (как у радио в Капсуле): только если совпал исполнитель.</summary>
    private async Task LookupCoverAsync(string key, string artist, string title)
    {
        if (!_lookups.Add(key)) return;
        // у радио исполнитель часто записан в названии: «Исполнитель - Песня»
        if (string.IsNullOrWhiteSpace(artist))
        {
            foreach (string sep in new[] { " - ", " – ", " — " })
            {
                int i = title.IndexOf(sep, StringComparison.Ordinal);
                if (i > 0)
                {
                    artist = title[..i].Trim();
                    title = title[(i + sep.Length)..].Trim();
                    break;
                }
            }
        }
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title)) return;
        try
        {
            string term = Uri.EscapeDataString($"{artist} {title}");
            string json = await Http.GetStringAsync($"https://itunes.apple.com/search?term={term}&media=music&entity=song&limit=5");
            string? url = null;
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.TryGetProperty("results", out JsonElement results))
                {
                    foreach (JsonElement r in results.EnumerateArray())
                    {
                        string? found = r.TryGetProperty("artistName", out JsonElement a) ? a.GetString() : null;
                        string? art = r.TryGetProperty("artworkUrl100", out JsonElement u) ? u.GetString() : null;
                        if (art == null || !SameArtist(found, artist)) continue;
                        url = art.Replace("100x100bb", "600x600bb", StringComparison.Ordinal);
                        break;
                    }
                }
            }
            if (url == null) return;
            ImageSource? cover = FromBytes(await Http.GetByteArrayAsync(url));
            if (cover == null) return;
            _ui.Invoke(() =>
            {
                _covers[key] = cover;
                _ = RefreshAsync();
            });
        }
        catch
        {
            // нет сети или не нашли — без обложки
        }
    }

    private static string Norm(string? s) => new((s ?? "").ToLowerInvariant().Replace('ё', 'е').Where(char.IsLetterOrDigit).ToArray());

    private static bool SameArtist(string? found, string wanted)
    {
        string x = Norm(found), y = Norm(wanted);
        if (x.Length < 2 || y.Length < 2) return false;
        return x == y || x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal);
    }

    // ---------- управление ----------

    public async void PlayPause()
    {
        try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { }
    }

    public async void Next()
    {
        try { if (_session != null) await _session.TrySkipNextAsync(); } catch { }
    }

    public async void Previous()
    {
        try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { }
    }
}
