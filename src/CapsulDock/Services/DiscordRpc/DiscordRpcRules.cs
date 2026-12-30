using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CapsulDock.Services.DiscordRpc;

/// <summary>Сообщения локального канала программы Discord: 8 байт заголовка (вид и длина) и JSON.</summary>
public static class DiscordFrame
{
    public const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
    public const int HeaderSize = 8;
    /// <summary>Длиннее сообщений у Discord не бывает — это сбой, а не данные.</summary>
    public const int MaxSize = 4 * 1024 * 1024;

    public static byte[] Encode(int op, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[HeaderSize + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, HeaderSize);
        return frame;
    }

    /// <summary>null — заголовок испорчен.</summary>
    public static (int Op, int Length)? Header(ReadOnlySpan<byte> header)
    {
        int op = BinaryPrimitives.ReadInt32LittleEndian(header), length = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        return op is >= Handshake and <= Pong && length is >= 0 and <= MaxSize ? (op, length) : null;
    }

    public static string Command(string nonce, string cmd, JsonObject? args, string? evt = null)
    {
        var o = new JsonObject { ["nonce"] = nonce, ["cmd"] = cmd, ["args"] = args ?? new JsonObject() };
        if (evt != null) o["evt"] = evt;
        return o.ToJsonString();
    }

    /// <summary>Каналы Discord среди имён каналов Windows, по порядку номеров (обычный, PTB и Canary занимают разные).</summary>
    public static IEnumerable<string> Pipes(IEnumerable<string> names) => names
        .Select(n => n[(n.LastIndexOf('\\') + 1)..])
        .Where(n => n.StartsWith("discord-ipc-", StringComparison.Ordinal) && int.TryParse(n["discord-ipc-".Length..], out _))
        .OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal);
}

/// <summary>Участник голосового канала.</summary>
public sealed record CallMember(string Id, string Name, string? Avatar, bool Bot, bool Muted, bool Deafened, bool MutedByMe, int Volume)
{
    public bool Speaking { get; init; }

    /// <summary>Картинка профиля; null — своей нет.</summary>
    public string? AvatarUrl => Avatar is { Length: > 0 } a ? $"https://cdn.discordapp.com/avatars/{Id}/{a}.png?size=64" : null;
}

/// <summary>Что сейчас со звонком Discord. Меняется только по ответам и событиям самого Discord.</summary>
public sealed class CallState
{
    private readonly List<CallMember> _members = new();

    public string ChannelId { get; private set; } = "";
    public string ChannelName { get; private set; } = "";
    public bool InCall => ChannelId.Length > 0;
    public IReadOnlyList<CallMember> Members => _members;

    public bool Muted { get; private set; }
    public bool Deafened { get; private set; }
    /// <summary>Громкость микрофона 0…100 и звука 0…200, как в самом Discord.</summary>
    public double Input { get; private set; } = 100;
    public double Output { get; private set; } = 100;

    /// <summary>Ответ GET_SELECTED_VOICE_CHANNEL: канал целиком или null — ни в каком.</summary>
    public void SetChannel(JsonElement? channel)
    {
        if (channel is not { ValueKind: JsonValueKind.Object } c || Str(c, "id") is not { Length: > 0 } id)
        {
            _members.Clear();
            ChannelId = ChannelName = "";
            return;
        }
        var speaking = id == ChannelId ? _members.Where(m => m.Speaking).Select(m => m.Id).ToHashSet() : new HashSet<string>();
        _members.Clear();
        ChannelId = id;
        ChannelName = Str(c, "name") is { Length: > 0 } name ? name : "Личный звонок";
        if (c.TryGetProperty("voice_states", out JsonElement states) && states.ValueKind == JsonValueKind.Array)
            foreach (JsonElement s in states.EnumerateArray())
                if (Member(s) is { } m) _members.Add(m with { Speaking = speaking.Contains(m.Id) });
    }

    /// <summary>Настройки голоса; приходит и часть полей — остальные не меняются.</summary>
    public void SetVoice(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) return;
        Muted = Flag(v, "mute") ?? Muted;
        Deafened = Flag(v, "deaf") ?? Deafened;
        if (v.TryGetProperty("input", out JsonElement i) && Num(i, "volume") is double input) Input = Math.Clamp(input, 0, 100);
        if (v.TryGetProperty("output", out JsonElement o) && Num(o, "volume") is double output) Output = Math.Clamp(output, 0, 200);
    }

    /// <summary>Событие канала. true — что-то изменилось и виджет надо перерисовать.</summary>
    public bool Apply(string evt, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return false;
        switch (evt)
        {
            case "VOICE_SETTINGS_UPDATE":
                SetVoice(data);
                return true;
            case "SPEAKING_START" or "SPEAKING_STOP":
                int s = Find(Str(data, "user_id"));
                bool speaks = evt == "SPEAKING_START";
                if (s < 0 || _members[s].Speaking == speaks) return false;
                _members[s] = _members[s] with { Speaking = speaks };
                return true;
            case "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE":
                if (!InCall || Member(data) is not { } m) return false;
                int at = Find(m.Id);
                if (at < 0) _members.Add(m);
                else _members[at] = m with { Speaking = _members[at].Speaking };
                return true;
            case "VOICE_STATE_DELETE":
                return data.TryGetProperty("user", out JsonElement u) && _members.RemoveAll(x => x.Id == Str(u, "id")) > 0;
            default:
                return false;
        }
    }

    private int Find(string? id) => _members.FindIndex(m => m.Id == id);

    private static CallMember? Member(JsonElement e)
    {
        if (!e.TryGetProperty("user", out JsonElement u) || Str(u, "id") is not { Length: > 0 } id) return null;
        JsonElement state = e.TryGetProperty("voice_state", out JsonElement vs) ? vs : default;
        // имя на сервере, затем общее имя, затем логин
        string name = new[] { Str(e, "nick"), Str(u, "global_name"), Str(u, "username") }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? id;
        return new CallMember(id, name, Str(u, "avatar"), Flag(u, "bot") == true,
            Muted: Flag(state, "mute") == true || Flag(state, "self_mute") == true || Flag(state, "suppress") == true,
            Deafened: Flag(state, "deaf") == true || Flag(state, "self_deaf") == true,
            MutedByMe: Flag(e, "mute") == true,
            Volume: (int)Math.Round(Math.Clamp(Num(e, "volume") ?? 100, 0, 200)));
    }

    private static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? Flag(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static double? Num(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}

/// <summary>Отказ Discord: код и что с ним делать человеку.</summary>
public sealed class DiscordRpcException : Exception
{
    public int Code { get; }

    /// <param name="closing">Код пришёл с закрытием соединения: у таких кодов свои значения.</param>
    public DiscordRpcException(int code, string message, bool closing = false) : base(closing ? ExplainClose(code, message) : Explain(code, message))
    {
        Code = code;
        BadClient = closing ? code is 4000 or 4001 : code is 4007 or 4008;
    }

    /// <summary>Client ID не подходит: повторять без новых настроек бессмысленно.</summary>
    public bool BadClient { get; }

    private const string UnknownClient = "Discord не узнал Client ID. Проверьте его в настройках.";
    private const string BadOrigin = "Discord не разрешил этому приложению подключиться. Проверьте адрес http://localhost в разделе OAuth2.";

    private static string ExplainClose(int code, string message) => code switch
    {
        4000 => UnknownClient,
        4001 => BadOrigin,
        4002 => "Discord просит подождать: слишком много подключений.",
        4003 => "Доступ отозван в настройках Discord. Войдите ещё раз.",
        _ => $"Discord закрыл соединение ({code}): {message}",
    };

    private static string Explain(int code, string message) => code switch
    {
        4007 => UnknownClient,
        4008 => BadOrigin,
        4006 or 4009 => "Вход в Discord устарел, войдите ещё раз.",
        5000 => message.Contains("denied", StringComparison.OrdinalIgnoreCase) ? "Вы отказали в доступе в окне Discord." : "Discord не дал доступ: " + message,
        _ => $"Discord ответил ошибкой {code}: {message}",
    };
}
