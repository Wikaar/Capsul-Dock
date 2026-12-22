using System;
using Microsoft.Win32;

namespace CapsulDock.Services;

/// <summary>Тёмная или светлая тема Windows и программ (как в «Персонализация → Цвета»).</summary>
internal static class WindowsTheme
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool Dark
    {
        get
        {
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Key);
                return k?.GetValue("AppsUseLightTheme") is 0;
            }
            catch
            {
                return false;
            }
        }
        set
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("AppsUseLightTheme", value ? 0 : 1, RegistryValueKind.DWord);
                    k.SetValue("SystemUsesLightTheme", value ? 0 : 1, RegistryValueKind.DWord);
                }
                // открытые программы узнают о смене темы из этого сообщения
                IntPtr text = System.Runtime.InteropServices.Marshal.StringToHGlobalUni("ImmersiveColorSet");
                System.Threading.Tasks.Task.Run(() =>
                {
                    Native.SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, text, Native.SMTO_ABORTIFHUNG, 200, out _);
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(text);
                });
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }
    }
}
