using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace WikarIsland.Services;

public sealed record CityResult(string Name, string Region, string Country, double Lat, double Lon)
{
    public string Full => string.Join(", ", new[] { Name, Region, Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// Погода от MET Norway (api.met.no, Норвежский метеоинститут): бесплатно, без ключа.
/// Их правила требуют представляться в User-Agent. Поиск города — через геокодер Open-Meteo.
/// Один сервис на весь Capsul Dock: погоду показывают и ядро Капсулы, и виджеты дока, город — в настройках ядра.
/// </summary>
public sealed class WeatherService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly TimeSpan Regular = TimeSpan.FromMinutes(20), Retry = TimeSpan.FromMinutes(1);
    private readonly DispatcherTimer _timer = new() { Interval = Regular };

    public WeatherData? Current { get; private set; }
    public event Action? Changed;

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // MET Norway требует представляться: имя программы и ссылка на неё
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CapsulDock (+https://github.com/Wikaar/Capsul-Dock)");
        return http;
    }

    public void Start()
    {
        _timer.Tick += async (_, _) => await RefreshAsync();
        // после сна компьютера — сразу свежая погода
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume)
                Application.Current.Dispatcher.BeginInvoke(new Action(() => _ = RefreshAsync()));
        };
        _timer.Start();
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        AppSettings s = App.Settings;
        if (s.WeatherLat is not double lat || s.WeatherLon is not double lon)
        {
            Current = null;
            Changed?.Invoke();
            return;
        }

        try
        {
            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={0:0.####}&lon={1:0.####}", lat, lon);
            string json = await Http.GetStringAsync(url);
            Current = WeatherParser.Parse(json, s.WeatherCity ?? "", DateTime.Now);
        }
        catch (Exception ex)
        {
            App.LogError(ex); // нет сети — оставляем прошлые данные
        }
        // при включении компьютера сети может ещё не быть — пока погоды нет, пробуем чаще
        TimeSpan next = Current == null ? Retry : Regular;
        if (_timer.Interval != next) _timer.Interval = next;
        Changed?.Invoke();
    }

    /// <summary>Поиск города по названию (на русском или любом другом языке).</summary>
    public static async Task<List<CityResult>> SearchAsync(string query)
    {
        var list = new List<CityResult>();
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=6&language=ru&format=json&name="
                     + Uri.EscapeDataString(query.Trim());
        string json = await Http.GetStringAsync(url);
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out JsonElement results)) return list;

        foreach (JsonElement r in results.EnumerateArray())
        {
            list.Add(new CityResult(
                Str(r, "name"), Str(r, "admin1"), Str(r, "country"),
                r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble()));
        }
        return list;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
