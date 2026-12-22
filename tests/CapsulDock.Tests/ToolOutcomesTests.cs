using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CapsulDock.Services.EWeLink;
using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

public class ToolOutcomesTests
{
    private static string Source([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "CapsulDock"));

    [Fact]
    public void EveryToolIsDescribed()
    {
        string assistant = File.ReadAllText(Path.Combine(Source(), "Capsul", "Services", "AssistantService.cs"));
        IEnumerable<string> names = Regex.Matches(assistant, @"\bFn\(""(\w+)""").Select(m => m.Groups[1].Value);
        IEnumerable<string> plugins = Directory.GetFiles(Path.Combine(Source(), "Services"), "*Plugin.cs", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"AddBrainTool\(\s*""(\w+)""")).Select(m => m.Groups[1].Value);
        string[] declared = names.Concat(plugins).Distinct().OrderBy(x => x).ToArray();
        Assert.True(declared.Length > 50);
        Assert.Equal(declared, ToolOutcomes.All.Keys.OrderBy(x => x).ToArray());
        Assert.All(ToolOutcomes.All, x => Assert.True(x.Value.Success.Length > 0 && x.Value.Errors.Length > 0, x.Key));
    }

    [Theory]
    [InlineData("Ошибка: нет доступа", "НЕ получилось: нет доступа")]
    [InlineData("Не получилось, сэр: нет сети", "НЕ получилось: нет сети")]
    [InlineData("НЕ получилось: уже так", "НЕ получилось: уже так")]
    [InlineData("Программа «Slack» не открыта.", "НЕ получилось: Программа «Slack» не открыта.")]
    [InlineData("Открыто: Блокнот, окно готово", "Открыто: Блокнот, окно готово")]
    [InlineData("Задач нет", "Задач нет")]
    [InlineData("Напоминаний нет.", "Напоминаний нет.")]
    [InlineData("", ToolOutcomes.Unconfirmed)]
    [InlineData(null, ToolOutcomes.Unconfirmed)]
    public void Normalize(string? raw, string expected)
    {
        Assert.Equal(expected, ToolOutcomes.Normalize(raw));
        Assert.Equal(expected.StartsWith("НЕ получилось"), ToolOutcomes.IsFailure(ToolOutcomes.Normalize(raw)));
    }

    [Fact]
    public void ExceptionsAreFailures()
    {
        Assert.StartsWith("НЕ получилось: нет связи", ToolOutcomes.FromException(new System.Net.Http.HttpRequestException("x")));
        Assert.Equal("НЕ получилось: плохо", ToolOutcomes.FromException(new InvalidOperationException("плохо")));
    }

    // ---------- Google ----------

    [Fact]
    public void RetriesQuicklyThenSettles()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), GoogleRules.RetryDelay(0));
        Assert.Equal(new double[] { 5, 10, 20, 40, 80, 160, 300, 300 }, Enumerable.Range(1, 8).Select(i => GoogleRules.RetryDelay(i).TotalSeconds));
        Assert.Equal(TimeSpan.FromMinutes(5), GoogleRules.RetryDelay(100000));
    }

    [Fact]
    public void NotJsonIsNotAnException()
    {
        Assert.Null(GoogleRules.ParseJson("<html>Войдите в сеть</html>"));
        Assert.Null(GoogleRules.ParseJson(""));
        Assert.Equal("1", GoogleRules.ParseJson("{\"a\":1}")!["a"]!.ToString());
        Assert.True(GoogleRules.IsExpired("invalid_grant"));
        Assert.False(GoogleRules.IsExpired("503"));
    }

    // ---------- отдельные команды устройств ----------

    private static EWeLinkTarget T(string id, string name, bool? on = false, int? channel = null, string kind = "switch") =>
        new(id, name, true, false, channel, on, kind, 1, null);

    [Fact]
    public void EachDeviceHasItsOwnCommands()
    {
        List<DeviceCommand> c = DeviceCommands.For(new[] { T("a", "Чайник"), T("b", "Датчик", null, kind: ""), T("c", "Лампа"), T("d", "лампа") });
        Assert.Contains(new DeviceCommand("включи чайник", "a", null, HomeAction.On), c);
        Assert.Contains(new DeviceCommand("проверь датчик", "b", null, HomeAction.Status), c);
        Assert.DoesNotContain(c, x => x.Phrase == "включи датчик");   // датчик не включается
        Assert.DoesNotContain(c, x => x.Phrase.Contains("лампа"));    // две одинаковые — пусть переспросит
    }

    [Fact]
    public void NewDevices()
    {
        EWeLinkTarget[] all = { T("a", "Чайник"), T("b", "Лампа") };
        Assert.Empty(DeviceCommands.New(all, null));
        Assert.Equal("Лампа", Assert.Single(DeviceCommands.New(all, new[] { "a" })).Name);
    }

    [Fact]
    public void AnswerIsWhatTheDeviceShows()
    {
        EWeLinkTarget[] asked = { T("a", "Чайник"), T("b", "Лампа"), T("c", "Пропала") };
        EWeLinkTarget[] fresh = { T("a", "Чайник", on: true), T("b", "Лампа", on: false) };
        Assert.Equal(new[] { "Лампа", "Пропала" }, DeviceCommands.NotApplied(asked, fresh, on: true).Select(t => t.Name));
    }
}
