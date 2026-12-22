using System;
using System.IO;
using Microsoft.Win32;

namespace TidePet.Native;

/// <summary>开机自启（方案 §F2）：HKCU\Software\Microsoft\Windows\CurrentVersion\Run，
/// 值名固定为 TidePet，仅当原值属于本程序时才更新（不抢占别人的同名项）。</summary>
internal static class AutoStartManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private const string ValueName = "TidePet";

    internal static void Apply(bool enabled, string executablePath)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            string? existing = key.GetValue(ValueName) as string;
            if (!string.IsNullOrEmpty(existing) && !BelongsToProgram(existing, executablePath))
            {
                return;
            }

            key.SetValue(ValueName, $"\"{executablePath}\"", RegistryValueKind.String);
        }
        catch (Exception)
        {
            // 注册表不可用时静默失败，不影响主流程。
        }
    }

    private static bool BelongsToProgram(string existingValue, string executablePath)
    {
        string trimmed = existingValue.Trim().Trim('"').Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (string.Equals(trimmed, executablePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? directory = Path.GetDirectoryName(executablePath);
        return directory is not null && trimmed.StartsWith(directory, StringComparison.OrdinalIgnoreCase);
    }
}
