using System.Diagnostics;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class ProcessLaunchTextTests
{
    [Fact]
    public void HiddenConsole_IsMarkedWithoutWindow()
    {
        var psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"Capsul Dock\\CapsulSensors\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
        };
        string line = ProcessLaunchText.Describe(psi, @"C:\src\CapsulDock\Services\SensorBridge.cs", "Installed", 133);
        Assert.StartsWith("PROC SensorBridge.Installed:133 → schtasks.exe /Query", line);
        Assert.EndsWith("[без окна консоли]", line);
    }

    [Fact]
    public void ConsoleWithoutFlag_IsFlagged()
    {
        var psi = new ProcessStartInfo("tool.exe", "-x") { UseShellExecute = false };
        Assert.Equal("окно консоли возможно", ProcessLaunchText.Window(psi));
    }

    [Fact]
    public void ShellRunas_ShowsVerb()
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        Assert.Equal("оболочка, окно скрыто, runas", ProcessLaunchText.Window(psi));
    }

    [Fact]
    public void ArgumentList_IsJoinedAndQuoted()
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("Get-Date; Write-Output\nhi");
        string line = ProcessLaunchText.Describe(psi, "/x/CustomCommands.cs", "RunPowerShellAsync", 1);
        Assert.Contains("powershell.exe -Command \"Get-Date; Write-Output hi\"", line);
        Assert.DoesNotContain("\n", line);
    }

    [Fact]
    public void LongArguments_AreCut()
    {
        var psi = new ProcessStartInfo("a.exe", "-EncodedCommand " + new string('A', 5000));
        string line = ProcessLaunchText.Describe(psi, "a.cs", "M", 1);
        Assert.True(line.Length < ProcessLaunchText.MaxArgs + 200);
        Assert.Contains("(5016 симв.)", line);
    }

    [Fact]
    public void PathWithSpaces_IsQuoted()
    {
        var psi = new ProcessStartInfo(@"C:\Program Files\App\app.exe") { UseShellExecute = true };
        Assert.Contains("→ \"C:\\Program Files\\App\\app.exe\" [оболочка, окно видно]", ProcessLaunchText.Describe(psi, "a.cs", "M", 1));
    }
}
