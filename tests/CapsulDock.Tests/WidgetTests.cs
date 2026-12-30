using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CapsulDock.Services;
using CapsulDock.Services.DiscordRpc;
using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

public class StopwatchTests
{
    [Fact]
    public void PauseDoesNotCount()
    {
        TimeSpan now = TimeSpan.FromHours(5);
        var w = new StopwatchService(() => now);
        w.Toggle();
        now += TimeSpan.FromSeconds(10);
        w.Lap();
        now += TimeSpan.FromSeconds(5);
        w.Toggle();
        now += TimeSpan.FromMinutes(30); // пауза
        Assert.Equal(TimeSpan.FromSeconds(15), w.Elapsed);
        w.Lap(); // на паузе круга нет
        w.Toggle();
        now += TimeSpan.FromSeconds(1);
        Assert.Equal(TimeSpan.FromSeconds(16), w.Elapsed);
        Assert.Equal(new[] { TimeSpan.FromSeconds(10) }, w.Laps);
        w.Reset();
        Assert.False(w.Running);
        Assert.Equal(TimeSpan.Zero, w.Elapsed);
        Assert.Empty(w.Laps);
    }

    [Theory]
    [InlineData(0, "0:00.0")]
    [InlineData(65.37, "1:05.3")]
    [InlineData(3725, "1:02:05")]
    public void Format(double seconds, string text) => Assert.Equal(text, StopwatchService.Format(TimeSpan.FromSeconds(seconds)));
}

public sealed class TodoTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("todo").FullName;
    private string FilePath => Path.Combine(_dir, "sub", "todo.json");

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void ListSurvivesRestartAndDoneGoesDown()
    {
        var todo = new TodoService(FilePath);
        todo.Add("  Купить хлеб ");
        todo.Add("   ");
        todo.Add("Позвонить");
        todo.SetDone(todo.Items[0], true);
        var again = new TodoService(FilePath);
        Assert.Equal(new[] { "Позвонить", "Купить хлеб" }, again.Items.Select(i => i.Text));
        Assert.Equal(1, again.Left);
        again.ClearDone();
        Assert.Equal(new[] { "Позвонить" }, new TodoService(FilePath).Items.Select(i => i.Text));
    }

    [Fact]
    public void BrokenFileIsKeptAside()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "[{\"Text\": \"важ");
        var errors = new List<Exception>();
        var todo = new TodoService(FilePath, errors.Add);
        Assert.Empty(todo.Items);
        Assert.Single(errors);
        todo.Add("новое");
        Assert.Contains("важ", File.ReadAllText(FilePath + ".broken"));
    }
}

public class ProcessRankTests
{
    private const long Second = 10_000_000;

    [Fact]
    public void ProcessesOfOneProgramAreSummed()
    {
        var before = new[] { new ProcessSample(10, 1, "chrome.exe", 0, 0), new ProcessSample(11, 1, "Chrome.exe", 5 * Second, 0), new ProcessSample(0, 0, "", 0, 0) };
        var now = new[]
        {
            new ProcessSample(0, 0, "", 900 * Second, 0),
            new ProcessSample(4, 1, "System", 0, 100),
            new ProcessSample(10, 1, "chrome.exe", 2 * Second, 300),
            new ProcessSample(11, 1, "Chrome.exe", 7 * Second, 200),
        };
        List<ProgramLoad> all = ProcessRank.Group(before, now, 2 * Second, 4);
        Assert.Equal(2, all.Count); // «Бездействие» не программа
        ProgramLoad chrome = ProcessRank.Top(all, byMemory: false, 1).Single();
        Assert.Equal(("chrome", 2, 50.0, 500L), (chrome.Name, chrome.Count, chrome.CpuPercent, chrome.Memory));
    }

    [Fact]
    public void NewProcessWithAnOldNumberIsNotCharged()
    {
        // номер 10 занял другой процесс: разность с чужим временем была бы ерундой
        var before = new[] { new ProcessSample(10, 1, "a.exe", 100 * Second, 0) };
        var now = new[] { new ProcessSample(10, 2, "b.exe", 500 * Second, 0) };
        Assert.Equal(0, ProcessRank.Group(before, now, Second, 1).Single().CpuPercent);
    }

    [Theory]
    [InlineData(300L << 20, "300 МБ")]
    [InlineData(3L << 30, "3.0 ГБ")]
    [InlineData(1000L << 20, "1.0 ГБ")]
    [InlineData(2L << 40, "2.0 ТБ")]
    public void Size(long bytes, string text) => Assert.Equal(text, ProcessRank.Size(bytes));
}

public class SteamHistoryTests
{
    [Fact]
    public void LastSignedInAccountIsUsed()
    {
        const string users = """
            "users"
            {
                "76561197960265729" { "AccountName" "a" "MostRecent" "0" "Timestamp" "1700000000" }
                "76561198000000000" { "AccountName" "b \"q\"" "MostRecent" "1" "Timestamp" "1600000000" }
            }
            """;
        Assert.Equal("39734272", SteamHistory.LastAccount(users));
        Assert.Null(SteamHistory.LastAccount("\"users\" { }"));
        Assert.Null(SteamHistory.LastAccount(""));
    }

    [Fact]
    public void PlaysAreSortedAndNeverPlayedSkipped()
    {
        const string config = """
            "UserLocalConfigStore"
            {
                // пути с обратной чертой не ломают разбор
                "path" "C:\\Games\\"
                "Software" { "valve" { "Steam" { "Apps"
                {
                    "570" { "LastPlayed" "1700000000" "Playtime" "90" }
                    "730" { "LastPlayed" "1760000000" "Playtime" "6000" "cloud" { "x" "1" } }
                    "440" { "LastPlayed" "86400" "Playtime" "5" }
                    "10"  { "Playtime" "5" }
                    "bad" { "LastPlayed" "1760000000" }
                } } } }
            }
            """;
        List<SteamPlay> plays = SteamHistory.Plays(config);
        Assert.Equal(new[] { 730, 570 }, plays.Select(p => p.AppId));
        Assert.Equal("100 ч", SteamHistory.Hours(plays[0].Total));
        Assert.Equal("1.5 ч", SteamHistory.Hours(plays[1].Total));
    }

    [Fact]
    public void CutFileIsReadUpToTheCut() =>
        Assert.Equal("1", VdfNode.Parse("\"a\" { \"b\" \"1\" \"c\" { \"d").At("a", "b")!.Value);
}

public class DiscordRpcTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    private const string Channel = """
        {"id":"55","name":"Общий","voice_states":[
          {"nick":"Аня","mute":false,"volume":100,"voice_state":{"mute":false,"deaf":false,"self_mute":true,"self_deaf":false,"suppress":false},"user":{"id":"1","username":"anya","avatar":"abc","bot":false}},
          {"nick":null,"mute":true,"volume":63.4,"voice_state":{"mute":false,"deaf":false,"self_mute":false,"self_deaf":true,"suppress":false},"user":{"id":"2","username":"friend","global_name":"Друг","avatar":null}}]}
        """;

    [Fact]
    public void FrameIsHeaderAndUtf8Json()
    {
        byte[] f = DiscordFrame.Encode(DiscordFrame.Handshake, "{\"я\":1}");
        Assert.Equal((0, 8), DiscordFrame.Header(f)!.Value);
        Assert.Equal("{\"я\":1}", Encoding.UTF8.GetString(f, 8, 8));
        Assert.Null(DiscordFrame.Header(new byte[] { 1, 0, 0, 0, 255, 255, 255, 255 }));
        Assert.Null(DiscordFrame.Header(new byte[] { 9, 0, 0, 0, 1, 0, 0, 0 }));
    }

    [Fact]
    public void LeaveCommandKeepsTheNullChannel()
    {
        JsonElement c = J(DiscordFrame.Command("n1", "SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = null }));
        Assert.Equal(JsonValueKind.Null, c.GetProperty("args").GetProperty("channel_id").ValueKind);
        Assert.False(c.TryGetProperty("evt", out _));
    }

    [Fact]
    public void PipesAreFoundInOrder() => Assert.Equal(new[] { "discord-ipc-0", "discord-ipc-2" },
        DiscordFrame.Pipes(new[] { @"\\.\pipe\discord-ipc-2", @"\\.\pipe\chrome.1", @"\\.\pipe\discord-ipc-x", @"\\.\pipe\discord-ipc-0" }));

    [Fact]
    public void ChannelAndEventsBuildTheCall()
    {
        var call = new CallState();
        call.SetChannel(J(Channel));
        Assert.True(call.InCall);
        Assert.Equal(new[] { "Аня", "Друг" }, call.Members.Select(m => m.Name));
        Assert.True(call.Members[0].Muted);
        Assert.True(call.Members[1] is { Deafened: true, MutedByMe: true, Volume: 63, AvatarUrl: null });

        Assert.True(call.Apply("SPEAKING_START", J("""{"user_id":"2"}""")));
        Assert.False(call.Apply("SPEAKING_START", J("""{"user_id":"2"}"""))); // уже говорит
        Assert.False(call.Apply("SPEAKING_START", J("""{"user_id":"99"}""")));
        Assert.True(call.Apply("VOICE_STATE_UPDATE", J("""{"nick":"Друг","voice_state":{"self_mute":true},"user":{"id":"2","username":"friend"}}""")));
        Assert.True(call.Members[1] is { Speaking: true, Muted: true, Deafened: false });
        Assert.True(call.Apply("VOICE_STATE_CREATE", J("""{"nick":"Третий","user":{"id":"3","username":"t"}}""")));
        Assert.True(call.Apply("VOICE_STATE_DELETE", J("""{"user":{"id":"1"}}""")));
        Assert.Equal(new[] { "2", "3" }, call.Members.Select(m => m.Id));

        call.SetChannel(J("null"));
        Assert.False(call.InCall);
        Assert.Empty(call.Members);
    }

    [Fact]
    public void PartialVoiceSettingsKeepTheRest()
    {
        var call = new CallState();
        call.SetVoice(J("""{"input":{"volume":80},"output":{"volume":150},"mute":true,"deaf":false}"""));
        call.Apply("VOICE_SETTINGS_UPDATE", J("""{"output":{"volume":20}}"""));
        Assert.Equal((80, 20, true), (call.Input, call.Output, call.Muted));
    }

    [Fact]
    public void SameCodeMeansDifferentThingsOnClose()
    {
        Assert.True(new DiscordRpcException(4000, "Invalid Client ID", closing: true).BadClient);
        Assert.False(new DiscordRpcException(4000, "Unknown Error").BadClient);
        Assert.Equal("Вы отказали в доступе в окне Discord.", new DiscordRpcException(5000, "OAuth2 Error: access_denied: The resource owner denied").Message);
    }
}
