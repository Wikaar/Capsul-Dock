using System;
using System.IO;
using System.Linq;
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
/// </summary>
public sealed class MediaService
{
    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _coverKey = "";
    private ImageSource? _cover;

    public MediaInfo? Current { get; private set; }
    public event Action? Changed;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => _ui.BeginInvoke(Attach);
            _manager.SessionsChanged += (_, _) => _ui.BeginInvoke(Attach);
            // события от неактивных сессий не приходят — раз в 2 с проверяем, кто играет
            _poll.Tick += (_, _) => Attach();
            _poll.Start();
            Attach();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    private GlobalSystemMediaTransportControlsSession? PickSession()
    {
        if (_manager == null) return null;
        try
        {
            var sessions = _manager.GetSessions();
            var playing = sessions.FirstOrDefault(s =>
                s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
            return playing ?? _manager.GetCurrentSession() ?? sessions.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private void Attach()
    {
        var next = PickSession();
        if (next?.SourceAppUserModelId != _session?.SourceAppUserModelId)
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnSessionChanged;
                _session.PlaybackInfoChanged -= OnSessionChanged;
            }
            _session = next;
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnSessionChanged;
                _session.PlaybackInfoChanged += OnSessionChanged;
            }
        }
        _ = RefreshAsync();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) =>
        _ui.BeginInvoke(() => _ = RefreshAsync());

    private async Task RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var s = _session;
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
            string key = s.SourceAppUserModelId + "|" + props.Title + "|" + props.Artist;
            if (key != _coverKey)
            {
                _coverKey = key;
                _cover = await ReadImageAsync(props.Thumbnail);
            }
            var info = new MediaInfo
            {
                Title = props.Title,
                Artist = props.Artist ?? "",
                IsPlaying = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Cover = _cover,
            };
            // обновляем, только если что-то изменилось — иначе виджет перерисовывается каждые 2 с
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

    private static async Task<ImageSource?> ReadImageAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;
        try
        {
            using IRandomAccessStreamWithContentType stream = await reference.OpenReadAsync();
            using Stream net = stream.AsStreamForRead();
            var ms = new MemoryStream();
            await net.CopyToAsync(ms);
            if (ms.Length == 0) return null;
            ms.Position = 0;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.DecodePixelWidth = 200;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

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
