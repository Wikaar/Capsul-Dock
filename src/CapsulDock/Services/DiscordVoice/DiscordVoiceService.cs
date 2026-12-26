using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.Voice;
using NetCord.Logging;
using NetCord.Rest;
using Vosk;
using WikarIsland.Services;
using Capsul = WikarIsland.App;
using Channel = System.Threading.Channels.Channel;
using VoiceState = NetCord.Gateway.VoiceState;

namespace CapsulDock.Services.DiscordVoice;

/// <summary>Человек в канале — для страницы настроек.</summary>
public sealed record DiscordPerson(string Name, DiscordSpeaker Role, DateTime? HeardAt);

/// <summary>
/// Помощник в голосовом канале Discord: заходит туда, где сидит хозяин, слышит каждого отдельно и отвечает голосом.
/// Discord отдаёт звук каждого аккаунта отдельным потоком — роль определяется по номеру аккаунта, а не по голосу.
/// Имя помощника ловит офлайн-Vosk на этом компьютере; в Gemini звук уходит, только пока идёт разговор.
/// Хозяин — владелец бота в Discord. Наедине с ним разговор сразу с инструментами компьютера.
/// Есть друзья — беседа общая: слышно всех, инструментов и личного нет. Просьбу хозяина выполняет отдельный разговор
/// с правами («поручение»), и в него попадает только голос хозяина, — друзья до инструментов не дотягиваются.
/// </summary>
public sealed class DiscordVoiceService
{
    public static DiscordVoiceService Instance { get; } = new();

    private const int IdleSeconds = 15;       // столько тишины — и разговор закрыт, дальше снова по имени
    private const int GroupIdleSeconds = 30;  // в компании паузы длиннее
    private const int NotToMeSeconds = 90;    // люди говорят, а он всё молчит — беседа не с ним, звук в сеть больше не шлём
    private const int ErrandIdleSeconds = 5;  // поручение хозяина выполнено — назад в общую беседу
    private const int QuietMs = 120;          // пакетов нет дольше — человек замолчал
    private const int RecentBytes = 16000 * 2 * 3 / 2; // полторы секунды перед срабатыванием: само имя и начало фразы

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Connection? _connection;

    public bool Connected => _connection != null;
    public string Status { get; private set; } = "Не в канале.";

    public IReadOnlyList<DiscordPerson> People => _connection?.People() ?? Array.Empty<DiscordPerson>();

    private void SetStatus(string text)
    {
        Status = text;
        Capsul.LogVoice("Discord: " + text);
    }

    // ---------- вход и выход ----------

    /// <summary>Зайти в канал, где сейчас хозяин. Возвращает фразу для ответа.</summary>
    public async Task<string> JoinAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_connection != null) return "Я уже в голосовом канале.";
            string? problem = Missing();
            if (problem != null)
            {
                SetStatus(problem);
                return "Не получилось зайти в Discord: " + problem;
            }
            SetStatus("Подключаюсь к Discord…");
            var c = new Connection(this);
            try
            {
                string channel = await c.OpenAsync(Capsul.Settings.DiscordVoiceToken);
                _connection = c;
                if (c.Lost is string lost) c.LeaveLater(lost); // отключили, пока заходили
                _ = SuspendWhenAnsweredAsync(c);
                SetStatus($"В канале «{channel}»." + (c.Warning.Length > 0 ? " " + c.Warning : ""));
                return AssistantIdentity.Said("Зашёл", "Зашла") + $" в канал «{channel}»." + (c.Warning.Length > 0 ? " " + c.Warning : "");
            }
            catch (Exception ex)
            {
                await c.CloseAsync();
                string text = Explain(ex);
                if (ex is not DiscordVoiceException) Log.Error(new InvalidOperationException("Discord: вход в канал", ex));
                SetStatus(text);
                return "Не получилось зайти в Discord: " + text;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> LeaveAsync(string? reason = null)
    {
        string why = reason ?? AssistantIdentity.Said("Вышел из канала.", "Вышла из канала.");
        await _gate.WaitAsync();
        try
        {
            Connection? c = _connection;
            if (c == null) return "Я и так не в канале.";
            _connection = null;
            await c.CloseAsync();
            // не ждём окно: при выходе из программы оно само ждёт нас
            _ = SuspendMicrophoneAsync(false);
            SetStatus(why);
            return why;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Позвали голосом с этого компьютера: сначала пусть договорит «зашёл в канал», потом обычный микрофон замолкает.</summary>
    private async Task SuspendWhenAnsweredAsync(Connection c)
    {
        await Task.Delay(5000);
        if (ReferenceEquals(_connection, c)) await SuspendMicrophoneAsync(true);
    }

    private static Task SuspendMicrophoneAsync(bool on) =>
        System.Windows.Application.Current.Dispatcher.InvokeAsync(() => Capsul.Voice.Suspended = on).Task;

    /// <summary>Чего не хватает, чтобы зайти. null — всё на месте.</summary>
    private static string? Missing()
    {
        if (Capsul.Settings.DiscordVoiceToken.Length == 0)
            return "Нет ключа бота: Центр Капсулы → «Плагины» → «Капс в Discord» → «Настройки».";
        if (GeminiLiveService.Key.Length == 0)
            return "В канале я говорю через Gemini Live, а ключа Gemini нет: добавь его в настройках помощника.";
        if (!VoiceService.ModelAvailable)
            return "Нет модели распознавания (папка vosk рядом с программой).";
        if (!NativeLibrary.TryLoad("libdave", typeof(DiscordVoiceService).Assembly, null, out _))
            return "Не загрузилась libdave.dll, без неё Discord не пускает в голосовые каналы. Поставь сборку целиком.";
        return null;
    }

    private static string Explain(Exception ex) => ex switch
    {
        DiscordVoiceException => ex.Message,
        RestException { StatusCode: HttpStatusCode.Unauthorized } => "Discord не принял ключ бота. Проверь его в настройках.",
        TimeoutException or OperationCanceledException => "Discord не ответил вовремя. Проверь, что бот может подключаться к этому каналу.",
        _ => ex.Message,
    };

    /// <summary>Проверить ключ и получить ссылку-приглашение. Ошибка — понятным текстом.</summary>
    public static async Task<(string? Url, string Text)> InviteAsync()
    {
        try
        {
            if (Capsul.Settings.DiscordVoiceToken.Length == 0) return (null, "Сначала вставь ключ бота и сохрани.");
            using var rest = new RestClient(new BotToken(Capsul.Settings.DiscordVoiceToken));
            CurrentApplication app = await rest.GetCurrentApplicationAsync();
            return (DiscordVoiceRules.InviteUrl(app.Id), $"Ключ подошёл, бот «{app.Name}». В браузере выбери сервер.");
        }
        catch (Exception ex)
        {
            return (null, Explain(ex));
        }
    }

    /// <summary>Настройки поменялись (друзья можно/нельзя) — действует сразу.</summary>
    public void SettingsChanged() => _connection?.DropForbiddenTalk();

    private sealed class DiscordVoiceException(string message) : Exception(message);

    // ---------- подключение ----------

    private readonly record struct Packet(ulong User, ushort Sequence, byte[]? Opus); // Opus == null — такт 100 мс

    /// <summary>Человек, которого слышим: свой декодер и свой распознаватель имени.</summary>
    private sealed class Listener : IDisposable
    {
        public required ulong UserId { get; init; }
        public required VoskRecognizer Wake { get; init; }
        public DiscordVoiceDecoder Decoder { get; } = new();
        public MemoryStream Recent { get; } = new();
        public DateTime LastPacket { get; set; }
        public DateTime SilenceUntil { get; set; } // до какого момента тишина уже дослана
        public bool Dirty { get; set; }            // в распознавателе есть незаконченная фраза

        public void Reset()
        {
            Wake.Reset();
            Recent.SetLength(0);
            Dirty = false;
        }

        public void Dispose() => Wake.Dispose();
    }

    private sealed class Talk
    {
        public required GeminiLiveService Live { get; init; }
        public required ulong UserId { get; init; }  // кто позвал
        public required DiscordSpeaker Role { get; init; }
        public bool Group { get; init; }             // общая беседа: слышно всех
        public DateTime SpokeAt { get; set; } = DateTime.Now;
        public volatile bool Ending;
        public bool Busy => Live.IsSpeaking || Live.Working || (DateTime.Now - Live.LastActivity).TotalSeconds < 3;
    }

    private sealed class Connection
    {
        private readonly DiscordVoiceService _owner;
        private readonly CancellationTokenSource _cts = new();
        private readonly Channel<Packet> _packets = Channel.CreateBounded<Packet>(new BoundedChannelOptions(1000)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest, // компьютер не успевает — лучше потерять звук, чем отставать
        });
        private readonly ConcurrentDictionary<ulong, DateTime> _heard = new();
        private readonly Dictionary<ulong, Listener> _listeners = new(); // только из цикла Listen
        private readonly object _talkLock = new();
        private GatewayClient? _client;
        private VoiceClient? _voice;
        private Model? _model;
        private volatile Talk? _talk;
        private volatile Talk? _errand; // просьба хозяина из общей беседы: разговор с правами, слышит только его
        private readonly DiscordMixer _mixer = new(QuietMs); // только из цикла Listen
        private readonly DiscordLastPhrase _ownerPhrase = new();
        private Task _listening = Task.CompletedTask, _speaking = Task.CompletedTask;
        private ulong _ownerId, _guildId, _channelId;
        private readonly DiscordRecap _recap = new(); // о чём говорили в канале; живёт, пока он в канале
        private bool _noticeSent, _groupAnnounced, _recapAnnounced;
        private int _closed;

        public Connection(DiscordVoiceService owner) => _owner = owner;

        /// <summary>Зашли, но не всё удалось (например, нельзя писать в чат канала).</summary>
        public string Warning { get; private set; } = "";

        /// <summary>Почему соединения больше нет. null — всё работает.</summary>
        public string? Lost { get; private set; }

        // ---------- вход ----------

        public async Task<string> OpenAsync(string token)
        {
            var logger = new DiscordLog();
            _client = new GatewayClient(new BotToken(token), new GatewayClientConfiguration
            {
                Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates, // текст сообщений боту не нужен
                Logger = logger,
            });
            _client.VoiceStateUpdate += OnVoiceStateAsync;
            _client.InteractionCreate += OnInteractionAsync;

            CurrentApplication app = await _client.Rest.GetCurrentApplicationAsync();
            _ownerId = app.Team?.OwnerId ?? app.Owner?.Id ?? 0; // хозяин — тот, кто создал бота
            if (_ownerId == 0) throw new DiscordVoiceException("Discord не сказал, чей это бот.");

            await _client.StartAsync();
            VoiceState place = await FindOwnerAsync();
            _guildId = place.GuildId;
            _channelId = place.ChannelId!.Value;

            _model = await Task.Run(() =>
            {
                Vosk.Vosk.SetLogLevel(-1);
                return new Model(VoiceService.ModelPath);
            });

            _voice = await _client.JoinVoiceChannelAsync(_guildId, _channelId, new VoiceClientConfiguration
            {
                Logger = logger,
                CacheProvider = ConcurrentVoiceClientCacheProvider.Empty,
            }, TimeSpan.FromSeconds(10));
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _voice.Ready += () =>
            {
                ready.TrySetResult();
                return default;
            };
            _voice.Disconnect += e =>
            {
                if (!e.Reconnect) LeaveLater("Discord отключил меня от канала.");
                return default;
            };
            _voice.VoiceReceive += OnVoice;
            await _voice.StartAsync();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));

            // без предупреждения в чате друзей не слушаем
            await SendNoticeAsync();
            _listening = Task.Run(ListenAsync);
            _speaking = Task.Run(SpeakAsync);
            _ = Task.Run(TickAsync);
            return Guild()?.Channels.TryGetValue(_channelId, out IGuildChannel? ch) == true ? ch.Name : "голосовой";
        }

        /// <summary>Серверы приходят после входа не сразу — ждём, пока найдётся канал хозяина.</summary>
        private async Task<VoiceState> FindOwnerAsync()
        {
            DateTime until = DateTime.Now.AddSeconds(10);
            while (DateTime.Now < until)
            {
                foreach (Guild g in _client!.Cache.Guilds.Values)
                    if (g.VoiceStates.TryGetValue(_ownerId, out VoiceState? s) && s.ChannelId != null) return s;
                await Task.Delay(200, _cts.Token);
            }
            throw new DiscordVoiceException(_client!.Cache.Guilds.Count == 0
                ? "Бота ещё не пригласили ни на один сервер: кнопка «Пригласить на сервер» в настройках."
                : "Не вижу тебя в голосовых каналах. Зайди в канал с того аккаунта Discord, на котором создан бот, и позови меня ещё раз.");
        }

        private async Task SendNoticeAsync()
        {
            bool friends = Capsul.Settings.DiscordVoiceFriends, group = friends && Capsul.Settings.DiscordVoiceGroup,
                recap = friends && Capsul.Settings.DiscordVoiceRecap;
            var message = new MessageProperties { Content = DiscordVoiceRules.Notice(AssistantName.Name, friends, group, recap, AssistantIdentity.Female) };
            if (friends)
                message.Components = new IMessageComponentProperties[]
                {
                    new ActionRowProperties
                    {
                        new ButtonProperties(DiscordVoiceRules.OptOutButton, "Не слушать меня", ButtonStyle.Secondary),
                        new ButtonProperties(DiscordVoiceRules.OptInButton, "Можно слушать", ButtonStyle.Secondary),
                    },
                };
            try
            {
                await _client!.Rest.SendMessageAsync(_channelId, message);
                _noticeSent = friends;
                _groupAnnounced = group;
                _recapAnnounced = recap;
            }
            catch (Exception ex)
            {
                Log.Error(new InvalidOperationException("Discord: предупреждение в чат канала не отправлено", ex));
                if (friends) Warning = "В чат канала написать не дали, поэтому друзей не слушаю, только тебя.";
            }
        }

        // ---------- люди ----------

        private Guild? Guild() => _client != null && _client.Cache.Guilds.TryGetValue(_guildId, out Guild? g) ? g : null;

        private GuildUser? Person(ulong id)
        {
            Guild? g = Guild();
            if (g == null) return null;
            if (g.VoiceStates.TryGetValue(id, out VoiceState? s) && s.User != null) return s.User;
            return g.Users.TryGetValue(id, out GuildUser? u) ? u : null;
        }

        private static string NameOf(GuildUser? u) => u?.Nickname ?? u?.GlobalName ?? u?.Username ?? "гость";

        private DiscordSpeaker RoleOf(ulong id)
        {
            GuildUser? u = Person(id);
            return DiscordVoiceRules.Who(id, _ownerId, _noticeSent && Capsul.Settings.DiscordVoiceFriends,
                knownPerson: u is { IsBot: false }, Capsul.Settings.DiscordVoiceOptOut);
        }

        public IReadOnlyList<DiscordPerson> People()
        {
            Guild? g = Guild();
            if (g == null) return Array.Empty<DiscordPerson>();
            return g.VoiceStates.Values
                .Where(s => s.ChannelId == _channelId && s.UserId != _client!.Id)
                .Select(s => new DiscordPerson(NameOf(Person(s.UserId)), RoleOf(s.UserId), _heard.TryGetValue(s.UserId, out DateTime at) ? at : null))
                .OrderByDescending(p => p.Role).ThenBy(p => p.Name).ToList();
        }

        private ValueTask OnVoiceStateAsync(VoiceState s)
        {
            if (_voice == null || _channelId == 0 || s.GuildId != _guildId) return default;
            // без хозяина в канале не остаёмся; если бота перенесли или выгнали — тоже выходим
            if (s.UserId == _ownerId && s.ChannelId != _channelId) LeaveLater("Ты вышел из канала, я тоже.");
            else if (s.UserId == _client!.Id && s.ChannelId != _channelId) LeaveLater("Меня убрали из канала.");
            return default;
        }

        private async ValueTask OnInteractionAsync(Interaction interaction)
        {
            if (interaction is not ButtonInteraction { Data.CustomId: DiscordVoiceRules.OptOutButton or DiscordVoiceRules.OptInButton } b) return;
            try
            {
                bool off = b.Data.CustomId == DiscordVoiceRules.OptOutButton;
                ulong id = b.User.Id;
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    // новый список, а не правка старого: его читают из других потоков
                    List<ulong> list = Capsul.Settings.DiscordVoiceOptOut.Where(x => x != id).ToList();
                    if (off && id != _ownerId) list.Add(id);
                    Capsul.Settings.DiscordVoiceOptOut = list;
                    Capsul.Settings.Save();
                });
                if (off && id != _ownerId) _recap.Clear(); // чьи там слова, не разобрать — забываем всё
                DropForbiddenTalk();
                string answer = id == _ownerId ? "Хозяина я слушаю всегда. Чтобы я " + AssistantIdentity.Said("ушёл", "ушла") + ", скажи «выйди из канала»."
                    : off ? "Хорошо, больше тебя не слушаю." : "Хорошо, снова тебя слушаю. Позови по имени.";
                await b.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties { Content = answer, Flags = MessageFlags.Ephemeral }));
            }
            catch (Exception ex)
            {
                Log.Error(new InvalidOperationException("Discord: кнопка в чате канала", ex));
            }
        }

        /// <summary>Помнить беседу можно, если это включено и об этом предупредили в чате канала.</summary>
        private bool MayRecap => _recapAnnounced && Capsul.Settings.DiscordVoiceRecap && Capsul.Settings.DiscordVoiceFriends;

        /// <summary>Тому, с кем идёт разговор, это больше нельзя — закрываем.</summary>
        public void DropForbiddenTalk()
        {
            if (!MayRecap) _recap.Clear();
            if (_talk is not { } t) return;
            // из общей беседы один человек просто выпадает (его пакеты отброшены по роли); закрываем, если её выключили
            bool allowed = t.Group ? Capsul.Settings.DiscordVoiceFriends && Capsul.Settings.DiscordVoiceGroup : RoleOf(t.UserId) == t.Role;
            if (!allowed) EndTalk(t, "нельзя слушать");
        }

        // ---------- слух ----------

        /// <summary>Пакет из сети. Здесь только копия и роль — работа в отдельном цикле, чтобы не терять соседние пакеты.</summary>
        private ValueTask OnVoice(VoiceReceiveEventArgs args)
        {
            if (_voice?.Cache.SsrcUsers.TryGetValue(args.Ssrc, out ulong user) != true) return default;
            if (RoleOf(user) == DiscordSpeaker.Ignored) return default; // не слушаем — даже не распаковываем
            _packets.Writer.TryWrite(new Packet(user, args.SequenceNumber, args.Frame.ToArray()));
            return default;
        }

        private async Task TickAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try
            {
                while (await timer.WaitForNextTickAsync(_cts.Token)) _packets.Writer.TryWrite(default);
            }
            catch (OperationCanceledException)
            {
                // вышли из канала
            }
        }

        private async Task ListenAsync()
        {
            try
            {
                await foreach (Packet p in _packets.Reader.ReadAllAsync(_cts.Token))
                {
                    try
                    {
                        if (p.Opus == null) Tick();
                        else Hear(p);
                    }
                    catch (Exception ex)
                    {
                        // битый пакет не должен оглушить её до конца звонка
                        Log.Error(new InvalidOperationException("Discord: звук собеседника", ex));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // вышли из канала
            }
        }

        private void Hear(Packet p)
        {
            if (!_listeners.TryGetValue(p.User, out Listener? l))
                _listeners[p.User] = l = new Listener { UserId = p.User, Wake = new VoskRecognizer(_model, DiscordVoiceDecoder.SampleRate) };
            byte[] pcm = l.Decoder.Decode(p.Opus, p.Sequence);
            if (pcm.Length == 0) return;
            DateTime now = DateTime.Now;
            l.LastPacket = now;
            l.SilenceUntil = now;
            _heard[p.User] = now;
            if (p.User == _ownerId && _talk is { Group: true } && _errand == null) _ownerPhrase.Add(pcm, now);
            Feed(l, pcm, now);
        }

        /// <summary>
        /// Замолчавший в Discord не шлёт ничего, а Gemini и Vosk ждут тишину, чтобы понять конец фразы, — досылаем её сами.
        /// Заодно закрываем разговор, в котором давно молчат.
        /// </summary>
        private void Tick()
        {
            DateTime now = DateTime.Now;
            foreach (Listener l in _listeners.Values)
            {
                double quiet = (now - l.LastPacket).TotalMilliseconds;
                if (quiet < QuietMs) continue;
                bool talking = _errand != null ? _errand.UserId == l.UserId : _talk is { Group: false } solo && solo.UserId == l.UserId;
                if (!talking && !l.Dirty) continue;
                if (!talking && quiet > 1000)
                {
                    l.Reset();
                    continue;
                }
                int ms = (int)Math.Clamp((now - l.SilenceUntil).TotalMilliseconds, 0, 300);
                l.SilenceUntil = now;
                if (ms > 0) Feed(l, new byte[ms * DiscordVoiceDecoder.SampleRate / 1000 * 2], now);
            }

            if (_talk is not { } t) return;
            if (_errand is { } e)
            {
                if (e.Live.IsSpeaking || e.Live.Working) e.SpokeAt = now;
                DateTime busy = e.SpokeAt > e.Live.LastActivity ? e.SpokeAt : e.Live.LastActivity;
                if (e.Ending && !e.Live.IsSpeaking && (now - e.SpokeAt).TotalMilliseconds > 400) EndErrand(e, "выполнено");
                else if (e.Live.Ready && (now - busy).TotalSeconds > ErrandIdleSeconds) EndErrand(e, "тишина");
                return;
            }
            if (t.Live.IsSpeaking || t.Live.Working) t.SpokeAt = now;
            if (t.Group)
            {
                byte[] all = _mixer.Read(now);
                if (all.Length > 0) t.Live.SendAudio(all, all.Length);
            }
            DateTime last = t.SpokeAt > t.Live.LastActivity ? t.SpokeAt : t.Live.LastActivity;
            if (t.Ending && !t.Live.IsSpeaking && (now - t.SpokeAt).TotalMilliseconds > 400) EndTalk(t, "попрощались");
            else if ((now - last).TotalSeconds > (t.Group ? GroupIdleSeconds : IdleSeconds)) EndTalk(t, "тишина");
            else if (t.Group && (now - t.SpokeAt).TotalSeconds > NotToMeSeconds) EndTalk(t, "говорят не с ним");
        }

        private void Feed(Listener l, byte[] pcm, DateTime now)
        {
            // звук уходит в интернет только здесь и в Tick (общая беседа), и только пока идёт разговор
            if (_errand is { } e)
            {
                // у поручения есть инструменты компьютера: в него идёт только голос хозяина
                if (l.UserId == e.UserId) e.Live.SendAudio(pcm, pcm.Length);
                return;
            }
            if (_talk is { Group: true })
            {
                _mixer.Add(l.UserId, pcm, now);
                return;
            }
            if (_talk is { } t && t.UserId == l.UserId)
            {
                t.Live.SendAudio(pcm, pcm.Length);
                return;
            }
            Remember(l.Recent, pcm);
            l.Dirty = true;
            bool final = l.Wake.AcceptWaveform(pcm, pcm.Length);
            string text = final ? TextOf(l.Wake.Result(), "text") : TextOf(l.Wake.PartialResult(), "partial");
            if (!AssistantName.Wake.IsMatch(text)) return;
            byte[] head = l.Recent.ToArray();
            l.Reset();
            StartTalk(l.UserId, head);
        }

        private static void Remember(MemoryStream recent, byte[] pcm)
        {
            recent.Write(pcm, 0, pcm.Length);
            if (recent.Length <= RecentBytes * 2) return;
            byte[] tail = recent.ToArray()[^RecentBytes..];
            recent.SetLength(0);
            recent.Write(tail, 0, tail.Length);
        }

        private static string TextOf(string json, string key)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(key, out JsonElement v) ? v.GetString() ?? "" : "";
        }

        // ---------- разговор ----------

        private void StartTalk(ulong user, byte[] head)
        {
            DiscordSpeaker role = RoleOf(user);
            Talk? current = _talk;
            if (!DiscordVoiceRules.MayStart(role, current != null, current?.Busy == true)) return;
            if (current != null) EndTalk(current, "позвал другой");

            List<string> friends = Friends();
            bool group = DiscordVoiceRules.IsGroup(Capsul.Settings.DiscordVoiceGroup, _groupAnnounced, friends.Count);
            bool computer = !group && DiscordVoiceRules.MayUseComputer(role);
            string language = AssistantIdentity.InputLanguageRule(), gender = AssistantIdentity.GenderRule();
            bool lively = Capsul.Settings.DiscordVoiceLively;
            string before = !computer && MayRecap ? _recap.Prompt() : "";
            LiveChannel channel =
                group ? new LiveChannel(DiscordVoiceRules.GroupPrompt(AssistantName.Name, DiscordVoiceRules.CleanName(NameOf(Person(_ownerId))), friends, language, gender, lively) + before,
                    Tools: false, new LiveChannelTool(DiscordVoiceRules.OwnerRequestTool, DiscordVoiceRules.OwnerRequestDescription, StartErrand))
                : computer ? new LiveChannel(AssistantService.LiveSystemPrompt() + DiscordVoiceRules.OwnerPrompt + (lively ? DiscordVoiceRules.Manner : ""), Tools: true)
                : new LiveChannel(DiscordVoiceRules.FriendPrompt(AssistantName.Name, DiscordVoiceRules.CleanName(NameOf(Person(user))), language, gender, lively) + before, Tools: false);
            var live = new GeminiLiveService(channel);
            var talk = new Talk { Live = live, UserId = user, Role = role, Group = group };
            live.EndRequested += () => talk.Ending = true;
            live.Failed += message =>
            {
                EndTalk(talk, "сбой");
                _owner.SetStatus("Gemini Live не ответил: " + message);
            };
            if (computer) RememberOwner(live);
            else live.TurnFinished += (said, answer) =>
            {
                if (MayRecap) _recap.Add(said, answer);
            };
            if (group)
            {
                // дальше имя не ловим: слышим всех
                foreach (Listener l in _listeners.Values) l.Reset();
                _mixer.Clear();
                _ownerPhrase.Take(DateTime.Now);
                if (user == _ownerId) _ownerPhrase.Add(head, DateTime.Now); // просьба может быть в той же фразе, что и имя
            }
            lock (_talkLock)
            {
                if (_closed != 0) return;
                _talk = talk;
            }
            live.Open();
            int from = Math.Max(0, head.Length - RecentBytes);
            byte[] start = head[from..];
            live.SendAudio(start, start.Length);
            Capsul.LogVoice("Discord: позвал " + (role == DiscordSpeaker.Owner ? "хозяин" : "друг") + (group ? $" (общая беседа, друзей: {friends.Count})" : computer ? "" : " (только беседа)"));
        }

        /// <summary>Имена друзей, которых сейчас слышим, — для подсказки мозгу.</summary>
        private List<string> Friends() =>
            People().Where(p => p.Role == DiscordSpeaker.Friend).Select(p => DiscordVoiceRules.CleanName(p.Name)).Take(12).ToList();

        /// <summary>Разговор слышит только хозяина — его слова идут в память и подсказки, как обычно.</summary>
        private static void RememberOwner(GeminiLiveService live)
        {
            live.UserSaid += text => Capsul.Assistant.LastUserUtterance = text;
            live.TurnFinished += (said, answer) =>
            {
                if (!VoiceService.OnlyWake(said)) LongMemory.Turn(said, answer);
            };
        }

        /// <summary>
        /// Мозг общей беседы решил, что просит хозяин. На слово не верим: открываем разговор с правами и даём ему
        /// запись последней фразы хозяина — только его голос. Просил на самом деле друг — выполнять будет нечего.
        /// </summary>
        private string StartErrand()
        {
            if (_errand != null) return "Просьбу уже выполняют. Ничего не говори.";
            byte[]? phrase = _ownerPhrase.Take(DateTime.Now);
            if (phrase == null)
            {
                Capsul.LogVoice("Discord: команду просил не хозяин — отказано");
                return "Это просил не хозяин. Вежливо скажи, что команды компьютеру и личное — только для хозяина.";
            }
            string prompt = AssistantService.LiveSystemPrompt() + DiscordVoiceRules.OwnerPrompt + DiscordVoiceRules.ErrandPrompt;
            var live = new GeminiLiveService(new LiveChannel(prompt, Tools: true));
            var errand = new Talk { Live = live, UserId = _ownerId, Role = DiscordSpeaker.Owner };
            live.EndRequested += () => errand.Ending = true;
            live.Failed += message =>
            {
                EndErrand(errand, "сбой");
                _owner.SetStatus("Gemini Live не ответил: " + message);
            };
            RememberOwner(live);
            lock (_talkLock)
            {
                if (_closed != 0 || _talk is not { Group: true }) return "Беседа закончилась.";
                _errand = errand;
            }
            live.Open();
            live.SendAudio(phrase, phrase.Length);
            live.SendAudio(new byte[DiscordVoiceDecoder.SampleRate * 2], DiscordVoiceDecoder.SampleRate * 2); // секунда тишины: фраза закончена
            Capsul.LogVoice("Discord: просьба хозяина из общей беседы");
            return "Просьбу выполняют и ответят сами. Ничего не говори.";
        }

        /// <summary>Поручение выполнено — снова общая беседа.</summary>
        private void EndErrand(Talk errand, string why)
        {
            lock (_talkLock)
            {
                if (!ReferenceEquals(_errand, errand)) return;
                if (_talk is { } t)
                {
                    t.Live.StopSpeaking(); // что беседа успела сказать за это время, уже не к месту
                    t.SpokeAt = DateTime.Now;
                }
                _errand = null;
            }
            errand.Live.Close();
            Capsul.LogVoice("Discord: просьба хозяина закрыта — " + why);
        }

        private void EndTalk(Talk talk, string why)
        {
            if (talk.Group && _errand is { } errand) EndErrand(errand, why);
            lock (_talkLock)
            {
                if (ReferenceEquals(_talk, talk)) _talk = null;
            }
            talk.Live.Close();
            Capsul.LogVoice("Discord: разговор закрыт — " + why);
        }

        // ---------- голос ----------

        /// <summary>Ответ Gemini → Opus → канал. Темп держит поток NetCord: по кадру каждые 20 мс.</summary>
        private async Task SpeakAsync()
        {
            try
            {
                var encoder = new DiscordVoiceEncoder();
                using Stream output = _voice!.CreateVoiceStream();
                byte[] pcm = new byte[DiscordVoiceEncoder.FrameBytes];
                bool sounding = false;
                int silent = 0;
                while (!_cts.IsCancellationRequested)
                {
                    int n = (_errand ?? _talk)?.Live.ReadSpeech(pcm) ?? 0;
                    if (n == 0 && !sounding)
                    {
                        await Task.Delay(20, _cts.Token);
                        continue;
                    }
                    try
                    {
                        if (!sounding)
                        {
                            await _voice.EnterSpeakingStateAsync(new SpeakingProperties(SpeakingFlags.Microphone), cancellationToken: _cts.Token);
                            sounding = true;
                        }
                        silent = n == 0 ? silent + 1 : 0;
                        Array.Clear(pcm, n, pcm.Length - n);
                        await output.WriteAsync(encoder.Encode(pcm), _cts.Token);
                        if (silent < 10) continue; // короткая пауза между пакетами из сети — не конец фразы
                        await output.FlushAsync(_cts.Token);
                        sounding = false;
                        silent = 0;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // канал переподключается — этот кусок пропадёт, следующий прозвучит
                        Log.Error(new InvalidOperationException("Discord: звук в канал", ex));
                        sounding = false;
                        await Task.Delay(1000, _cts.Token);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // вышли из канала
            }
        }

        // ---------- выход ----------

        /// <summary>Из обработчика событий ждать закрытия нельзя — оно ждёт сам обработчик.</summary>
        public void LeaveLater(string why)
        {
            Lost ??= why;
            if (_closed != 0 || !ReferenceEquals(_owner._connection, this)) return;
            _ = Task.Run(() => _owner.LeaveAsync(why));
        }

        public async Task CloseAsync()
        {
            lock (_talkLock)
            {
                if (_closed != 0) return;
                _closed = 1;
            }
            if (_talk is { } t) EndTalk(t, "выход из канала");
            _cts.Cancel();
            await QuietlyAsync(() => Task.WhenAll(_listening, _speaking));
            if (_client != null)
            {
                if (_voice != null) await QuietlyAsync(() => _voice.CloseAsync().AsTask());
                if (_guildId != 0) await QuietlyAsync(() => _client.UpdateVoiceStateAsync(new VoiceStateProperties(_guildId, null)).AsTask());
                await QuietlyAsync(() => _client.CloseAsync().AsTask());
            }
            _voice?.Dispose();
            _client?.Dispose();
            if (!_listening.IsCompleted) return; // распознаватель ещё занят — не выдёргиваем из-под него память
            foreach (Listener l in _listeners.Values) l.Dispose();
            _listeners.Clear();
            _model?.Dispose();
        }

        private static async Task QuietlyAsync(Func<Task> step)
        {
            try
            {
                await step().WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // закрываемся: соединения могло уже не быть
            }
        }
    }

    /// <summary>Предупреждения и ошибки NetCord — в журнал Дока: по ним видно, что пошло не так с шифрованием или сетью.</summary>
    private sealed class DiscordLog : IGatewayLogger, IVoiceLogger
    {
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        void IGatewayLogger.Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Write("сервер", logLevel, formatter(state, exception));

        void IVoiceLogger.Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Write("голос", logLevel, formatter(state, exception));

        private void Write(string part, LogLevel level, string text)
        {
            if (IsEnabled(level)) Services.Log.Write($"Discord, {part}: {text}");
        }
    }
}
