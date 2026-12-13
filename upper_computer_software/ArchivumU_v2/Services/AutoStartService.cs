using Microsoft.Win32;
// 引用 AppServices 是为了读取自启配置（见 EnsureCurrent）

namespace ArchivumU_v2.Services;

/// <summary>
/// 开机自启：写 HKCU\Software\Microsoft\Windows\CurrentVersion\Run。
/// 只对当前用户生效（不需要管理员权限），删除键值即关闭。
/// </summary>
public static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ArchivumU_v2";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) != null;
        }
        catch { return false; }
    }

    /// <summary>
    /// 启动时自愈：用户配置了自启，但注册表里的路径失效（程序被移动/重装过，
    /// 旧值指向不存在的 exe）—— 用当前 exe 路径重写，让自启真正生效。
    /// </summary>
    public static void EnsureCurrent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            var current = key.GetValue(ValueName) as string;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var wanted = $"\"{exe}\"";

            if (current == null)
            {
                // 没有键值但配置要求自启 —— 补写
                var store = AppServices.Current?.Store;
                if (store?.Settings.AutoStart == true)
                    key.SetValue(ValueName, wanted);
                return;
            }

            // 键值存在但指向的 exe 不在了，或路径不是当前程序 → 修正
            var existingPath = current.Trim().Trim('"');
            if (!File.Exists(existingPath) || !string.Equals(existingPath, exe, StringComparison.OrdinalIgnoreCase))
            {
                if (AppServices.Current?.Store?.Settings.AutoStart == true)
                    key.SetValue(ValueName, wanted);
                else
                    key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[AutoStart] EnsureCurrent: " + ex.Message);
        }
    }

    public static void Set(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key == null) return;

            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(ValueName, $"\"{exe}\"");
            }
            else
            {
                if (key.GetValue(ValueName) != null)
                    key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AutoStart] {ex.Message}");
        }
    }
}
