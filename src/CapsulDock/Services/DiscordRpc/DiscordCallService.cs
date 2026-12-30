using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Secrets = WikarIsland.Services.Secrets;

namespace CapsulDock.Services.DiscordRpc;

/// <summary>Своё приложение Discord для виджета «Звонок Discord». Секрет и токены зашифрованы под пользователя Windows.</summary>
public sealed class DiscordCallConfig
{
    public string ClientId { get; set; } = "";
    public string SecretProtected { get; set; } = "";
    public string AccessProtected { get; set; } = "";
    public string RefreshProtected { get; set; } = "";
    public DateTime ExpiresUtc { get; set; }
}

public enum CallStage
{
    /// <summary>Нет Client ID или секрета.</summary>
    NotConfigured,
    NoDiscord,
    Connecting,
    /// <summary>Discord запущен, но доступа ещё не дали.</summary>
    NeedsLogin,
    /// <summary>Ждём, пока человек нажмёт «Авторизовать» в окне Discord.</summary>
    WaitingForConsent,
    Ready,
    Error,
}

/// <summary>
/// Звонок Discord через саму программу Discord на этом компьютере. Соединение держится, только пока виджет видно
/// (и ещё полминуты после). Всё работает в потоке интерфейса.
/// </summary>
internal sealed class DiscordCallService
{
    public static DiscordCallService Instance { get; } = new();

    /// <summary>Этот адрес человек один раз вписывает в приложении Discord (OAuth2 → Redirects).</summary>
    public const string Redirect = "http://localhost";
    private const string TokenUrl = "https://discord.com/api/oauth2/token";
    private static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
    private static readonly string[] ChannelEvents = { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly HashSet<object> _holders = new();
    private readonly DispatcherTimer _linger = new() { Interval = TimeSpan.FromSeconds(30) };
    private CancellationTokenSource? _run;
    private DiscordRpcClient? _client;
    private TaskCompletionSource? _login;
    private string _subscribed = "";
    private bool _reloading, _reloadAgain;

    private static DiscordCallConfig Cfg => App.Config.DiscordCall;

    public CallStage Stage { get; private set; } = CallStage.NotConfigured;
    /// <summary>Что пошло не так — для виджета.</summary>
    public string Problem { get; private set; } = "";
    public CallState Call { get; private set; } = new();
    public event Action? Changed;

    public static bool Configured => Cfg.ClientId.Length > 0 && Cfg.SecretProtected.Length > 0;
    public static bool SignedIn => Cfg.RefreshProtected.Length > 0;

    private DiscordCallService()
    {
        _linger.Tick += (_, _) =>
        {
            _linger.Stop();
            if (_holders.Count == 0) Stop();
        };
    }

    // ---------- жизнь соединения ----------

    public void Hold(object owner)
    {
        _holders.Add(owner);
        _linger.Stop();
        if (_run == null) Start();
    }

    public void Release(object owner)
    {
        _holders.Remove(owner);
        if (_holders.Count == 0 && _run != null) _linger.Start();
    }

    /// <summary>Client ID или секрет поменяли. Пустой секрет — оставить прежний.</summary>
    public void SaveApp(string clientId, string secret)
    {
        clientId = clientId.Trim();
        bool changed = clientId != Cfg.ClientId || secret.Trim().Length > 0;
        if (!changed) return;
        Cfg.ClientId = clientId;
        if (secret.Trim().Length > 0) Cfg.SecretProtected = Secrets.Protect(secret);
        Forget();
        Restart();
    }

    public void SignOut()
    {
        Forget();
        Restart();
    }

    private static void Forget()
    {
        Cfg.AccessProtected = Cfg.RefreshProtected = "";
        App.Config.Save();
    }

    /// <summary>Человек нажал «Войти»: Discord покажет своё окно с просьбой о доступе.</summary>
    public void SignIn()
    {
        if (Stage == CallStage.Error) Restart();
        _login?.TrySetResult();
    }

    public void Retry() => Restart();

    private void Restart()
    {
        Stop();
        if (_holders.Count > 0) Start();
        else Set(Configured ? CallStage.Connecting : CallStage.NotConfigured);
    }

    private void Start()
    {
        _run = new CancellationTokenSource();
        _ = RunAsync(_run);
    }

    private void Stop()
    {
        _run?.Cancel();
        _run = null;
        _client?.Dispose();
        _client = null;
        _login = null;
        _subscribed = "";
        Call = new CallState();
    }

    private void Set(CallStage stage, string problem = "")
    {
        if (Stage == stage && Problem == problem) return;
        Stage = stage;
        Problem = problem;
        Changed?.Invoke();
    }

    private async Task RunAsync(CancellationTokenSource run)
    {
        CancellationToken cancel = run.Token;
        try
        {
            while (true)
            {
                if (!Configured)
                {
                    Set(CallStage.NotConfigured);
                    return; // сохранят настройки — запустимся заново
                }
                TimeSpan pause = TimeSpan.FromSeconds(5);
                try
                {
                    Set(CallStage.Connecting);
                    using DiscordRpcClient? client = await DiscordRpcClient.ConnectAsync(Cfg.ClientId, cancel);
                    if (client == null)
                    {
                        Set(CallStage.NoDiscord);
                        pause = TimeSpan.FromSeconds(10);
                    }
                    else
                    {
                        _client = client;
                        client.Event += (evt, data) => Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            if (_client == client && !cancel.IsCancellationRequested) OnEvent(evt, data);
                        });
                        await SignInAsync(client, cancel);
                        await LoadAsync(client, cancel);
                        Set(CallStage.Ready);
                        Changed?.Invoke();
                        await client.Closed.WaitAsync(cancel);
                    }
                }
                catch (DiscordRpcException ex) when (ex.BadClient)
                {
                    Set(CallStage.Error, ex.Message);
                    return;
                }
                catch (Exception ex) when (ex is DiscordRpcException or IOException or TimeoutException or HttpRequestException or InvalidOperationException
                                           || ex is OperationCanceledException && !cancel.IsCancellationRequested)
                {
                    Log.Error(new InvalidOperationException("Звонок Discord: " + ex.Message, ex));
                    Set(CallStage.Error, ex is DiscordRpcException or InvalidOperationException ? ex.Message
                        : ex is HttpRequestException ? "Нет связи с discord.com." : "Discord не ответил. Попробую ещё раз.");
                    pause = TimeSpan.FromSeconds(20);
                }
                if (!cancel.IsCancellationRequested)
                {
                    _client = null;
                    _subscribed = "";
                    Call = new CallState();
                    Changed?.Invoke();
                }
                await Task.Delay(pause, cancel);
            }
        }
        catch (OperationCanceledException)
        {
            // виджет скрыли или настройки поменяли
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (_run == run) Set(CallStage.Error, ex.Message);
        }
    }

    // ---------- вход ----------

    private async Task SignInAsync(DiscordRpcClient client, CancellationToken cancel)
    {
        if (SignedIn)
        {
            if (Cfg.ExpiresUtc < DateTime.UtcNow.AddMinutes(10)) await RefreshAsync(cancel);
            if (SignedIn && await AuthenticateAsync(client, cancel)) return;
            // токен отозвали раньше срока — обновить и попробовать ещё раз
            if (SignedIn) await RefreshAsync(cancel);
            if (SignedIn && await AuthenticateAsync(client, cancel)) return;
            Forget();
        }

        while (true)
        {
            // окно Discord появляется только по нажатию, а не само
            var asked = _login = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Set(CallStage.NeedsLogin, Problem);
            await Task.WhenAny(asked.Task, client.Closed).WaitAsync(cancel);
            if (client.Closed.IsCompleted) throw new IOException("Discord закрыли.");
            Set(CallStage.WaitingForConsent);
            try
            {
                JsonElement granted = await client.CallAsync("AUTHORIZE", new JsonObject
                {
                    ["client_id"] = Cfg.ClientId,
                    ["scopes"] = new JsonArray(Scopes.Select(s => (JsonNode)s).ToArray()),
                }, cancel, timeout: TimeSpan.FromMinutes(5));
                string code = granted.GetProperty("code").GetString() ?? "";
                await ExchangeAsync(code, cancel);
                if (await AuthenticateAsync(client, cancel)) return;
                Problem = "Discord не принял вход. Попробуйте ещё раз.";
            }
            catch (Exception ex) when (ex is DiscordRpcException { BadClient: false } or TimeoutException or InvalidOperationException)
            {
                Problem = ex is TimeoutException ? "Окно Discord закрылось без ответа." : ex.Message;
            }
        }
    }

    private static async Task<bool> AuthenticateAsync(DiscordRpcClient client, CancellationToken cancel)
    {
        string token = Secrets.Unprotect(Cfg.AccessProtected);
        if (token.Length == 0) return false;
        try
        {
            await client.CallAsync("AUTHENTICATE", new JsonObject { ["access_token"] = token }, cancel);
            return true;
        }
        catch (DiscordRpcException ex) when (ex.Code is 4006 or 4009)
        {
            return false;
        }
    }

    private static async Task ExchangeAsync(string code, CancellationToken cancel)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect };
        (bool ok, string error) = await TokenAsync(form, cancel);
        if (ok) return;
        // вход через саму программу у части приложений выдаёт код без адреса возврата
        form.Remove("redirect_uri");
        (ok, _) = await TokenAsync(form, cancel);
        if (!ok) throw new InvalidOperationException(error);
    }

    private static async Task RefreshAsync(CancellationToken cancel)
    {
        string refresh = Secrets.Unprotect(Cfg.RefreshProtected);
        if (refresh.Length == 0)
        {
            Forget(); // настройки с другого компьютера: здесь не расшифровать
            return;
        }
        (bool ok, _) = await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh }, cancel);
        if (!ok) Forget();
    }

    /// <summary>Получить токены. Отказ Discord — false и причина; нет сети — исключение, токены остаются.</summary>
    private static async Task<(bool Ok, string Error)> TokenAsync(Dictionary<string, string> form, CancellationToken cancel)
    {
        string secret = Secrets.Unprotect(Cfg.SecretProtected);
        if (secret.Length == 0) return (false, "Секрет приложения не расшифровался на этом компьютере. Впишите его в настройках заново.");
        form["client_id"] = Cfg.ClientId;
        form["client_secret"] = secret;
        using HttpResponseMessage r = await Http.PostAsync(TokenUrl, new FormUrlEncodedContent(form), cancel);
        string body = await r.Content.ReadAsStringAsync(cancel);
        if ((int)r.StatusCode >= 500 || r.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            throw new HttpRequestException($"Discord: {(int)r.StatusCode}");
        using JsonDocument doc = Parse(body);
        JsonElement o = doc.RootElement;
        if (!r.IsSuccessStatusCode)
        {
            string error = o.TryGetProperty("error", out JsonElement e) ? e.ToString() : $"{(int)r.StatusCode}";
            return (false, error switch
            {
                "invalid_client" => "Discord не принял секрет приложения. Проверьте его в настройках.",
                "invalid_grant" or "invalid_request" => $"Discord не завершил вход. Проверьте, что в приложении (OAuth2 → Redirects) указан адрес {Redirect}.",
                _ => "Discord не завершил вход: " + error,
            });
        }
        Cfg.AccessProtected = Secrets.Protect(o.GetProperty("access_token").GetString());
        if (o.TryGetProperty("refresh_token", out JsonElement rt)) Cfg.RefreshProtected = Secrets.Protect(rt.GetString());
        Cfg.ExpiresUtc = DateTime.UtcNow.AddSeconds(o.TryGetProperty("expires_in", out JsonElement x) && x.TryGetInt32(out int s) ? s : 600);
        App.Config.Save();
        return (true, "");
    }

    private static JsonDocument Parse(string body)
    {
        try
        {
            JsonDocument d = JsonDocument.Parse(body);
            if (d.RootElement.ValueKind == JsonValueKind.Object) return d;
            d.Dispose();
        }
        catch (JsonException)
        {
            // вместо ответа пришла страница
        }
        return JsonDocument.Parse("{}");
    }

    // ---------- канал и голос ----------

    private async Task LoadAsync(DiscordRpcClient client, CancellationToken cancel)
    {
        await client.CallAsync("SUBSCRIBE", null, cancel, "VOICE_CHANNEL_SELECT");
        await client.CallAsync("SUBSCRIBE", null, cancel, "VOICE_SETTINGS_UPDATE");
        Call.SetVoice(await client.CallAsync("GET_VOICE_SETTINGS", null, cancel));
        await ReloadChannelAsync(client, cancel);
    }

    private async Task ReloadChannelAsync(DiscordRpcClient client, CancellationToken cancel)
    {
        // канал сменили, пока спрашивали про прошлый — спросить ещё раз, а не вперемешку
        if (_reloading)
        {
            _reloadAgain = true;
            return;
        }
        _reloading = true;
        try
        {
            do
            {
                _reloadAgain = false;
                Call.SetChannel(await client.CallAsync("GET_SELECTED_VOICE_CHANNEL", null, cancel));
                if (Call.ChannelId == _subscribed) continue;
                if (_subscribed.Length > 0) await FollowAsync(client, "UNSUBSCRIBE", _subscribed, cancel);
                _subscribed = Call.ChannelId;
                if (_subscribed.Length == 0) continue;
                await FollowAsync(client, "SUBSCRIBE", _subscribed, cancel);
                // кто-то мог войти, пока подписывались
                Call.SetChannel(await client.CallAsync("GET_SELECTED_VOICE_CHANNEL", null, cancel));
                if (Call.ChannelId != _subscribed) _reloadAgain = true;
            } while (_reloadAgain);
        }
        finally
        {
            _reloading = false;
        }
        Changed?.Invoke();
    }

    private static async Task FollowAsync(DiscordRpcClient client, string cmd, string channel, CancellationToken cancel)
    {
        foreach (string evt in ChannelEvents)
        {
            try
            {
                await client.CallAsync(cmd, new JsonObject { ["channel_id"] = channel }, cancel, evt);
            }
            catch (DiscordRpcException) when (cmd == "UNSUBSCRIBE")
            {
                // канал удалили — подписки уже нет
            }
        }
    }

    private async void OnEvent(string evt, JsonElement data)
    {
        if (evt == "VOICE_CHANNEL_SELECT")
        {
            if (_client is not { } client || _run is not { } run) return;
            try
            {
                await ReloadChannelAsync(client, run.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(ex);
            }
            catch (OperationCanceledException)
            {
                // ушли
            }
            return;
        }
        if (Call.Apply(evt, data)) Changed?.Invoke();
    }

    // ---------- управление ----------

    public Task<string?> SetMuteAsync(bool mute) => DoAsync("SET_VOICE_SETTINGS", new JsonObject { ["mute"] = mute }, Call.SetVoice);
    public Task<string?> SetDeafAsync(bool deaf) => DoAsync("SET_VOICE_SETTINGS", new JsonObject { ["deaf"] = deaf }, Call.SetVoice);

    public Task<string?> SetInputAsync(double volume) =>
        DoAsync("SET_VOICE_SETTINGS", new JsonObject { ["input"] = new JsonObject { ["volume"] = Math.Round(Math.Clamp(volume, 0, 100)) } }, Call.SetVoice);

    public Task<string?> SetOutputAsync(double volume) =>
        DoAsync("SET_VOICE_SETTINGS", new JsonObject { ["output"] = new JsonObject { ["volume"] = Math.Round(Math.Clamp(volume, 0, 200)) } }, Call.SetVoice);

    /// <summary>Громкость одного собеседника — только для меня, как в самом Discord.</summary>
    public Task<string?> SetMemberAsync(string id, double volume) =>
        DoAsync("SET_USER_VOICE_SETTINGS", new JsonObject { ["user_id"] = id, ["volume"] = (int)Math.Round(Math.Clamp(volume, 0, 200)) }, null);

    public Task<string?> LeaveAsync() => DoAsync("SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = null }, null);

    /// <summary>null — получилось, иначе причина для человека.</summary>
    private async Task<string?> DoAsync(string cmd, JsonObject args, Action<JsonElement>? done)
    {
        if (_client is not { } client || _run is not { } run) return "Discord не подключён.";
        try
        {
            JsonElement answer = await client.CallAsync(cmd, args, run.Token);
            if (_client != client) return null;
            done?.Invoke(answer);
            Changed?.Invoke();
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is DiscordRpcException or IOException or TimeoutException)
        {
            Log.Error(ex);
            return ex is DiscordRpcException ? ex.Message : "Discord не ответил.";
        }
    }
}
