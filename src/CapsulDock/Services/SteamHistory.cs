using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CapsulDock.Services;

/// <summary>Узел файла настроек Steam (VDF): значение или вложенные узлы.</summary>
public sealed class VdfNode
{
    public string? Value { get; init; }
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode? this[string key] => Children.GetValueOrDefault(key);

    public VdfNode? At(params string[] path)
    {
        VdfNode? n = this;
        foreach (string key in path) n = n?[key];
        return n;
    }

    /// <summary>
    /// Разбор текстового VDF: «"ключ" "значение"» и «"ключ" { … }», комментарии «//», экранирование «\\» и «\"».
    /// Оборванный файл (Steam как раз пишет) читается до места обрыва.
    /// </summary>
    public static VdfNode Parse(string text)
    {
        int i = 0;
        var root = new VdfNode();
        Fill(root, text, ref i, 0);
        return root;
    }

    private static void Fill(VdfNode node, string s, ref int i, int depth)
    {
        string? key = null;
        while (Next(s, ref i) is { } token)
        {
            if (token.Kind == '}')
            {
                if (depth > 0) return;
                continue;
            }
            if (token.Kind == '{')
            {
                var child = new VdfNode();
                if (depth < 64) Fill(child, s, ref i, depth + 1);
                if (key != null) node.Children[key] = child;
                key = null;
            }
            else if (key == null) key = token.Text;
            else
            {
                node.Children[key] = new VdfNode { Value = token.Text };
                key = null;
            }
        }
    }

    private static (char Kind, string Text)? Next(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || c == '\uFEFF') i++;
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                while (i < s.Length && s[i] != '\n') i++;
            else if (c is '{' or '}')
            {
                i++;
                return (c, "");
            }
            else if (c == '"')
            {
                var b = new StringBuilder();
                for (i++; i < s.Length && s[i] != '"'; i++)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) i++;
                    b.Append(s[i]);
                }
                i++;
                return ('s', b.ToString());
            }
            else
            {
                int from = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) i++;
                return ('s', s[from..i]);
            }
        }
        return null;
    }
}

/// <summary>Когда играли и сколько всего.</summary>
public sealed record SteamPlay(int AppId, DateTime LastPlayed, TimeSpan Total);

/// <summary>История игр из файлов Steam: без интернета, ключа и входа в аккаунт.</summary>
public static class SteamHistory
{
    /// <summary>Папка userdata — это номер аккаунта, а в loginusers.vdf лежит SteamID64: отличаются на постоянную.</summary>
    private const long AccountBase = 76561197960265728;

    /// <summary>Кто входил в Steam последним — имя его папки в userdata; null — никто не входил.</summary>
    public static string? LastAccount(string loginUsers)
    {
        VdfNode? users = VdfNode.Parse(loginUsers)["users"];
        if (users == null) return null;
        string? id = users.Children
            .OrderByDescending(u => u.Value["MostRecent"]?.Value == "1")
            .ThenByDescending(u => long.TryParse(u.Value["Timestamp"]?.Value, out long t) ? t : 0)
            .Select(u => u.Key).FirstOrDefault();
        return long.TryParse(id, out long steam64) && steam64 > AccountBase ? (steam64 - AccountBase).ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Игры аккаунта по localconfig.vdf, недавние — первыми.</summary>
    public static List<SteamPlay> Plays(string localConfig)
    {
        var list = new List<SteamPlay>();
        VdfNode? apps = VdfNode.Parse(localConfig).At("UserLocalConfigStore", "Software", "Valve", "Steam", "apps");
        if (apps == null) return list;
        foreach ((string key, VdfNode app) in apps.Children)
        {
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
            // 86400 Steam пишет вместо «никогда»
            if (!long.TryParse(app["LastPlayed"]?.Value, out long at) || at <= 86400 || at > 253402300799) continue;
            _ = int.TryParse(app["Playtime"]?.Value, out int minutes);
            list.Add(new SteamPlay(id, DateTimeOffset.FromUnixTimeSeconds(at).LocalDateTime, TimeSpan.FromMinutes(Math.Max(0, minutes))));
        }
        return list.OrderByDescending(p => p.LastPlayed).ToList();
    }

    public static string Hours(TimeSpan total) =>
        total.TotalMinutes < 1 ? "" : total.TotalHours < 1 ? $"{total.TotalMinutes:0} мин" : string.Create(CultureInfo.InvariantCulture, $"{total.TotalHours:0.#} ч");
}
