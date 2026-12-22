using System;
using System.Linq;
using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

public class WeatherTests
{
    private static readonly DateTime Tuesday = new(2026, 12, 22);

    private static WeatherData Week() => new()
    {
        City = "Берлин",
        Temp = 3,
        Feels = 2,
        Symbol = "cloudy",
        Days = Enumerable.Range(0, 7).Select(i => new DayForecast(Tuesday.AddDays(i), 5 + i, i, "rain")).ToList(),
    };

    [Theory]
    [InlineData("погода")]
    [InlineData("какая погода")]
    [InlineData("какая погода в пятницу")]
    [InlineData("погода на завтра")]
    [InlineData("какая завтра погода")]
    [InlineData("какая будет погода завтра")]
    [InlineData("какая завтра будет погода")]
    [InlineData("прогноз погоды на неделю")]
    [InlineData("а какая в субботу погода")]
    public void Weather_question_is_recognised(string text) => Assert.True(WeatherAnswer.IsRequest(text));

    [Theory]
    [InlineData("открой погоду")]
    [InlineData("покажи погоду")]
    [InlineData("включи музыку")]
    public void Other_phrases_are_not(string text) => Assert.False(WeatherAnswer.IsRequest(text));

    [Theory]
    [InlineData("погода на завтра", 1, 1)]
    [InlineData("погода на послезавтра", 2, 1)]
    [InlineData("какая погода в пятницу", 3, 1)]
    [InlineData("погода на неделю", 0, 7)]
    [InlineData("погода на эту неделю", 0, 7)]
    [InlineData("погода на выходные", 4, 2)]
    [InlineData("погода на 3 дня", 0, 3)]
    [InlineData("погода на пять дней", 0, 5)]
    [InlineData("погода на ближайшие дни", 0, 3)]
    public void Period_is_understood(string text, int offset, int days) =>
        Assert.Equal((Tuesday.AddDays(offset), days), WeatherAnswer.Period(text, Tuesday));

    [Theory]
    [InlineData("какая погода")]
    [InlineData("погода сегодня")]
    public void No_period_means_now(string text) => Assert.Null(WeatherAnswer.Period(text, Tuesday));

    [Fact]
    public void Weekend_asked_on_sunday_is_today() =>
        Assert.Equal((Tuesday.AddDays(5), 1), WeatherAnswer.Period("погода на выходные", Tuesday.AddDays(5)));

    [Fact]
    public void Week_answer_lists_every_day()
    {
        string text = WeatherAnswer.Forecast(Week(), Tuesday, 7, Tuesday)!;
        Assert.StartsWith("Берлин. Сегодня: от 0° до 5°, дождь.", text);
        Assert.Contains("Завтра: от 1° до 6°", text);
        Assert.Equal(7, text.Split(" до ").Length - 1);
    }

    [Fact]
    public void Day_beyond_forecast_has_a_reason()
    {
        Assert.Null(WeatherAnswer.Forecast(Week(), Tuesday.AddDays(20), 1, Tuesday));
        Assert.Contains("28 декабря", WeatherAnswer.NoForecast(Week()));
    }

    [Fact]
    public void Parser_builds_seven_days()
    {
        // как у MET Norway: точки по 6 часов на девять дней вперёд
        DateTime start = DateTime.SpecifyKind(Tuesday.AddHours(12), DateTimeKind.Local);
        const string point = """{"time":"TIME","data":{"instant":{"details":{"air_temperature":TEMP,"wind_speed":1,"relative_humidity":80}},"next_6_hours":{"summary":{"symbol_code":"rain"}}}}""";
        string series = string.Join(",", Enumerable.Range(0, 36).Select(i => point
            .Replace("TIME", start.AddHours(6 * i).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"))
            .Replace("TEMP", (i % 4).ToString())));
        WeatherData w = WeatherParser.Parse("""{"properties":{"timeseries":[SERIES]}}""".Replace("SERIES", series), "Берлин", start);
        Assert.Equal(Enumerable.Range(0, 7).Select(i => Tuesday.AddDays(i)), w.Days.Select(d => d.Date));
        Assert.Equal(3, w.Days[1].Max);
        Assert.Equal(0, w.Days[1].Min);
    }
}
