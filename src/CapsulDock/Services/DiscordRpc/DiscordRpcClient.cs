using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace CapsulDock.Services.DiscordRpc;

/// <summary>
/// Соединение с программой Discord на этом компьютере (именованный канал \\.\pipe\discord-ipc-N): команда — ответ и события.
/// </summary>
internal sealed class DiscordRpcClient : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _waiting = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Событие Discord: имя и данные. Приходит не в потоке интерфейса.</summary>
    public event Action<string, JsonElement>? Event;

    /// <summary>Соединение закончилось: Discord закрыли или мы ушли.</summary>
    public Task Closed => _closed.Task;

    private DiscordRpcClient(NamedPipeClientStream pipe) => _pipe = pipe;

    /// <summary>Подключиться к запущенному Discord. null — он не запущен.</summary>
    public static async Task<DiscordRpcClient?> ConnectAsync(string clientId, CancellationToken cancel)
    {
        foreach (string name in DiscordFrame.Pipes(Names()))
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(1000, cancel);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                continue;
            }
            var client = new DiscordRpcClient(pipe);
            try
            {
                _ = client.ReadLoopAsync();
                await client.SendAsync(DiscordFrame.Handshake, new JsonObject { ["v"] = 1, ["client_id"] = clientId }.ToJsonString(), cancel);
                await client._ready.Task.WaitAsync(TimeSpan.FromSeconds(10), cancel);
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        return null;
    }

    private static IEnumerable<string> Names()
    {
        try
        {
            return Directory.GetFiles(@"\\.\pipe\");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // у какой-то программы канал с недопустимым именем — тогда просто пробуем все номера
            return Enumerable.Range(0, 10).Select(i => "discord-ipc-" + i);
        }
    }

    /// <summary>Команда Discord; отказ — <see cref="DiscordRpcException"/>.</summary>
    public async Task<JsonElement> CallAsync(string cmd, JsonObject? args, CancellationToken cancel, string? evt = null, TimeSpan? timeout = null)
    {
        string nonce = Guid.NewGuid().ToString();
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[nonce] = answer;
        try
        {
            if (_closed.Task.IsCompleted) throw new IOException("Discord закрыл соединение.");
            await SendAsync(DiscordFrame.Frame, DiscordFrame.Command(nonce, cmd, args, evt), cancel);
            return await answer.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10), cancel);
        }
        finally
        {
            _waiting.TryRemove(nonce, out _);
        }
    }

    private async Task SendAsync(int op, string json, CancellationToken cancel)
    {
        byte[] frame = DiscordFrame.Encode(op, json);
        await _write.WaitAsync(cancel);
        try
        {
            // начатое сообщение не обрываем: половина кадра сломала бы всё соединение
            await _pipe.WriteAsync(frame, _stop.Token);
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? why = null;
        var header = new byte[DiscordFrame.HeaderSize];
        try
        {
            while (true)
            {
                await _pipe.ReadExactlyAsync(header, _stop.Token);
                if (DiscordFrame.Header(header) is not { } h) throw new IOException("Discord прислал непонятный ответ.");
                var body = new byte[h.Length];
                await _pipe.ReadExactlyAsync(body, _stop.Token);
                string json = Encoding.UTF8.GetString(body);
                if (h.Op == DiscordFrame.Ping) await SendAsync(DiscordFrame.Pong, json, _stop.Token);
                else if (h.Op == DiscordFrame.Close)
                {
                    why = Refusal(JsonDocument.Parse(json).RootElement, closing: true);
                    break;
                }
                else if (h.Op == DiscordFrame.Frame) Handle(JsonDocument.Parse(json).RootElement);
            }
        }
        catch (Exception ex)
        {
            why = ex;
        }
        finally
        {
            why ??= new IOException("Discord закрыл соединение.");
            _closed.TrySetResult();
            _ready.TrySetException(why);
            foreach (TaskCompletionSource<JsonElement> w in _waiting.Values) w.TrySetException(why);
            _ = _ready.Task.Exception; // ошибка прочитана, даже если её никто не ждал
        }
    }

    private void Handle(JsonElement m)
    {
        string evt = m.TryGetProperty("evt", out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
        JsonElement data = m.TryGetProperty("data", out JsonElement d) ? d : default;
        if (m.TryGetProperty("nonce", out JsonElement n) && n.ValueKind == JsonValueKind.String && _waiting.TryGetValue(n.GetString()!, out var waiting))
        {
            if (evt == "ERROR") waiting.TrySetException(Refusal(data));
            else waiting.TrySetResult(data);
            return;
        }
        if (evt == "READY") _ready.TrySetResult();
        else if (evt.Length > 0 && evt != "ERROR") Event?.Invoke(evt, data);
    }

    private static DiscordRpcException Refusal(JsonElement data, bool closing = false) => new(
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("code", out JsonElement c) && c.TryGetInt32(out int code) ? code : 0,
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("message", out JsonElement t) ? t.ToString() : "", closing);

    public void Dispose()
    {
        _stop.Cancel();
        _pipe.Dispose();
        _closed.TrySetResult();
    }
}
