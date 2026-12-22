using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WikarIsland.Services;

/// <summary>Соединение с Google: когда пробовать снова и как назвать причину. Чистая логика, проверяется тестами.</summary>
public static class GoogleRules
{
    public const string Expired =
        "Вход в Google истёк или отозван — войдите заново: Центр Капсулы → «Календарь». Если это повторяется раз в неделю, " +
        "переведите приложение в Google Cloud в режим «В продакшене» (Publish app).";

    public const string NoNetwork = "Нет связи с Google — подключусь сам, как только появится интернет.";

    /// <summary>Обычное обновление, когда всё в порядке.</summary>
    public static readonly TimeSpan Normal = TimeSpan.FromMinutes(5);

    /// <summary>Первая попытка после запуска Дока.</summary>
    public static readonly TimeSpan First = TimeSpan.FromSeconds(3);

    /// <summary>Пауза перед следующей попыткой после failures неудач подряд: 5, 10, 20, 40 секунд … но не реже обычного.</summary>
    public static TimeSpan RetryDelay(int failures)
    {
        if (failures <= 0) return Normal;
        double seconds = 5 * Math.Pow(2, Math.Min(failures - 1, 10));
        return seconds >= Normal.TotalSeconds ? Normal : TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Ответ — JSON-объект; страница входа гостевого Wi-Fi или пустота — null, а не исключение разбора.</summary>
    public static JsonNode? ParseJson(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { return null; }
    }

    /// <summary>Google сообщил, что ключ обновления больше не действует (нужен новый вход), а не временный сбой.</summary>
    public static bool IsExpired(string? error) => error == "invalid_grant";
}
