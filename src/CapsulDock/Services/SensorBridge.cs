using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WikarIsland.Services;

namespace CapsulDock.Services;

/// <summary>
/// Связь с помощником датчиков CapsulSensors.exe: он работает с правами администратора (задача планировщика),
/// Док — нет. Док только читает показания из именованного канала; помощник ничего от Дока не принимает.
/// Включается один раз из настроек Дока (один запрос UAC — создать задачу планировщика).
/// </summary>
public static class SensorBridge
{
    public const string TaskName = @"Capsul Dock\CapsulSensors";
    public const string PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases";

    private static readonly object Gate = new();
    private static (ChipStats? cpu, ChipStats? gpu)? _last;
    private static DateTime _lastAt = DateTime.MinValue;
    private static DateTime _retryAt = DateTime.MinValue;

    /// <summary>Помощник ответил в последние 10 секунд.</summary>
    public static bool Running => DateTime.Now - _lastAt < TimeSpan.FromSeconds(10);

    /// <summary>Помощник работает, а температуры CPU нет — не установлен драйвер PawnIO.</summary>
    public static bool NoDriver { get; private set; }

    public static string ExePath => Path.Combine(AppContext.BaseDirectory, "CapsulSensors.exe");

    private static string PipeName
    {
        get
        {
            try { return "CapsulDock.Sensors." + WindowsIdentity.GetCurrent().User?.Value; }
            catch { return "CapsulDock.Sensors"; }
        }
    }

    /// <summary>Для SystemMonitorService.External: показания помощника или null (нет помощника — Док обходится своими).</summary>
    public static (ChipStats? cpu, ChipStats? gpu)? Read()
    {
        lock (Gate)
        {
            if (DateTime.Now - _lastAt < TimeSpan.FromSeconds(1)) return _last;
            if (DateTime.Now < _retryAt) return Running ? _last : null;
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.In);
                client.Connect(200);
                using var reader = new StreamReader(client, Encoding.UTF8);
                Task<string?> line = reader.ReadLineAsync();
                if (!line.Wait(500) || line.Result is not { Length: > 0 } json) throw new TimeoutException();
                JsonNode? root = JsonNode.Parse(json);
                _last = (Chip(root?["cpu"]), Chip(root?["gpu"]));
                NoDriver = root?["driver"]?.GetValue<bool>() == false;
                _lastAt = DateTime.Now;
                return _last;
            }
            catch
            {
                _retryAt = DateTime.Now.AddSeconds(15); // помощника нет — не стучимся каждую секунду
                return null;
            }
        }
    }

    private static ChipStats? Chip(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        static double? D(JsonNode? v) => v is JsonValue x && x.TryGetValue(out double d) ? d : null;
        return new ChipStats
        {
            Name = o["name"]?.ToString() ?? "",
            Temperature = D(o["temp"]),
            ClockMHz = D(o["clock"]),
            Power = D(o["power"]),
            Load = D(o["load"]),
        };
    }

    // ---------- задача планировщика ----------

    /// <summary>Задача «CapsulSensors» уже создана (проверка без прав администратора).</summary>
    public static bool Installed()
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p == null) return false;
            p.WaitForExit(5000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// При запуске Дока: задача есть — запускаем помощник (без UAC: задача сама с наивысшими правами).
    /// Помощник выходит, когда Док закрыт, — иначе обновление Дока не смогло бы заменить файлы.
    /// </summary>
    public static void StartIfInstalled()
    {
        try
        {
            if (!Installed()) return;
            using Process? p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{TaskName}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            p?.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    /// <summary>
    /// Создать задачу «при входе в систему, с наивысшими правами» и сразу запустить помощник.
    /// Один запрос UAC. false — отказались в окне UAC или нет файла помощника.
    /// </summary>
    public static bool Install(out string error)
    {
        error = "";
        if (!File.Exists(ExePath))
        {
            error = "Нет файла CapsulSensors.exe рядом с Доком — переустановите Док из релиза.";
            return false;
        }
        string user;
        try { user = WindowsIdentity.GetCurrent().Name; }
        catch { user = Environment.UserDomainName + "\\" + Environment.UserName; }

        string xmlPath = Path.Combine(Path.GetTempPath(), "CapsulSensors-task.xml");
        File.WriteAllText(xmlPath, TaskXml(user), Encoding.Unicode); // schtasks ждёт UTF-16
        // одна команда с повышением: создать задачу и запустить
        string cmd = $"/c schtasks /Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F && schtasks /Run /TN \"{TaskName}\"";
        return RunElevated(cmd, out error);
    }

    /// <summary>Остановить помощник и удалить задачу. Один запрос UAC.</summary>
    public static bool Uninstall(out string error)
    {
        string cmd = $"/c schtasks /End /TN \"{TaskName}\" & schtasks /Delete /TN \"{TaskName}\" /F";
        bool ok = RunElevated(cmd, out error);
        if (ok)
        {
            lock (Gate)
            {
                _last = null;
                _lastAt = DateTime.MinValue;
            }
        }
        return ok;
    }

    private static bool RunElevated(string args, out string error)
    {
        error = "";
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", args)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p == null) return false;
            p.WaitForExit(30000);
            if (p.HasExited && p.ExitCode != 0) error = $"schtasks завершился с кодом {p.ExitCode}";
            return p.HasExited && p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            error = "Отменено в окне UAC.";
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            error = ex.Message;
            return false;
        }
    }

    private static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? s;

    private static string TaskXml(string user) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Capsul Dock: датчики температуры CPU/GPU (только чтение, для виджета «Система»).</Description>
          </RegistrationInfo>
          <Triggers>
            <LogonTrigger>
              <Enabled>true</Enabled>
              <UserId>{Esc(user)}</UserId>
            </LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{Esc(user)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>true</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <IdleSettings>
              <StopOnIdleEnd>false</StopOnIdleEnd>
              <RestartOnIdle>false</RestartOnIdle>
            </IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>7</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{Esc(ExePath)}</Command>
              <WorkingDirectory>{Esc(AppContext.BaseDirectory.TrimEnd('\\'))}</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;
}
