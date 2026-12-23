using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using CapsulDock.Plugins;

namespace CapsulDock.Services.DiscordVoice;

/// <summary>
/// Встроенный плагин «Капсулка в Discord»: «зайди ко мне в дискорд», «выйди из канала»; для мозга — discord_voice.
/// Настройки (ключ бота, друзья, кого слышно) — «Центр Капсулы» → «Плагины» → «Настройки».
/// </summary>
public sealed class DiscordVoicePlugin : ICapsulPlugin, ICapsulPluginSettings, ICapsulPluginIcon
{
    public string Id => "dock-discord-voice";
    public string Glyph => "\uE720";
    public string Name => "Капсулка в Discord";
    public string Description => "Заходит в твой голосовой канал Discord, слушает и отвечает голосом. Команды компьютеру — только от тебя, друзьям — беседа.";

    private static DiscordVoiceService Svc => DiscordVoiceService.Instance;

    public FrameworkElement CreateSettingsPage() => new Views.DiscordVoicePage();

    public void Start(IPluginHost host)
    {
        host.AddCommand(new[]
        {
            "зайди в дискорд", "зайди ко мне в дискорд", "зайди в канал", "зайди ко мне в канал", "зайди в голосовой канал",
            "зайди в discord", "зайди ко мне в discord", "подключись к дискорду", "иди в дискорд", "приходи в дискорд",
        }, async _ => await Svc.JoinAsync(), "Зайти в твой голосовой канал Discord");
        host.AddCommand(new[]
        {
            "выйди из дискорда", "выйди из канала", "выйди из голосового канала", "выйди из discord", "уйди из дискорда", "уйди из канала",
        }, _ => Task.FromResult<string?>(LeaveSoon()), "Выйти из голосового канала");
        host.AddBrainTool("discord_voice",
            "Зайти самой в голосовой канал Discord, где сидит пользователь, и разговаривать там (action=join), или выйти из него (action=leave). " +
            "Вызывай на «зайди ко мне в дискорд», «выйди из канала». Перейти в другой канал самому пользователю — это go_to_chat, не этот инструмент.",
            new Dictionary<string, string> { ["action"] = "join — зайти, leave — выйти" },
            async args => args.TryGetValue("action", out string? a) && a.Trim().Equals("leave", StringComparison.OrdinalIgnoreCase)
                ? LeaveSoon()
                : await Svc.JoinAsync());
    }

    /// <summary>Просят голосом из самого канала — сначала договорить ответ, потом выйти.</summary>
    private static string LeaveSoon()
    {
        if (!Svc.Connected) return "Я и так не в голосовом канале.";
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            await Svc.LeaveAsync();
        });
        return "Выхожу из канала.";
    }

    // в потоке окна: ждём недолго, чтобы бот не остался висеть в канале после закрытия Дока
    public void Stop() => Task.Run(() => Svc.LeaveAsync()).Wait(TimeSpan.FromSeconds(4));
}
