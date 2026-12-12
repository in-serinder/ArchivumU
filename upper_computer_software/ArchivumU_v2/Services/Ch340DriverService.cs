using System;
using System.IO;
using Microsoft.Win32;

namespace ArchivumU_v2.Services;

/// <summary>
/// CH340/CH341 USB 转串口驱动检测与安装。
///
/// 设备板载 USB 串口就是 CH340。驱动缺失时 Windows 会认出 VID_1A86 设备但没有串口，
/// 用户往往误以为是软件问题 —— 这里做三件事：
///  1. IsInstalled：检查驱动文件/服务是否落盘；
///  2. HasDeviceWithoutDriver：枚举注册表里 VID_1A86 设备实例，Service 为空 = 插着设备但没驱动；
///  3. LaunchInstaller：弹出随程序分发的 ch341ser.exe（需 UAC 提权）。
/// </summary>
public static class Ch340DriverService
{
    private static readonly string[] ServiceNames = { "CH341S64", "CH341S32", "CH341SER" };
    private static readonly string[] DriverFiles = { "ch341s64.sys", "ch341s32.sys" };

    /// <summary>驱动是否已安装（文件或服务任一存在即算）。</summary>
    public static bool IsInstalled()
    {
        foreach (var f in DriverFiles)
        {
            if (File.Exists(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "drivers", f))) return true;
        }

        foreach (var svc in ServiceNames)
        {
            if (Registry.LocalMachine.OpenSubKey(
                    $@"SYSTEM\CurrentControlSet\Services\{svc}") != null) return true;
        }
        return false;
    }

    /// <summary>是否插着 VID_1A86（沁恒）设备且没有绑定驱动。</summary>
    public static bool HasDeviceWithoutDriver()
    {
        try
        {
            var usbRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usbRoot == null) return false;
            foreach (var vid in usbRoot.GetSubKeyNames())
            {
                if (!vid.StartsWith("VID_1A86", StringComparison.OrdinalIgnoreCase)) continue;
                using var devRoot = usbRoot.OpenSubKey(vid);
                if (devRoot == null) continue;
                foreach (var instance in devRoot.GetSubKeyNames())
                {
                    using var inst = devRoot.OpenSubKey(instance);
                    var service = inst?.GetValue("Service") as string;
                    if (string.IsNullOrWhiteSpace(service)) return true;   // 没绑驱动的设备
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[Ch340] 枚举失败: " + ex.Message);
        }
        return false;
    }

    /// <summary>
    /// 随程序分发的 ch341ser.exe 路径：安装版在 exe 旁的 Drivers 目录，
    /// 开发调试时由 csproj 复制到输出目录同一路径。
    /// </summary>
    public static string? BundledInstallerPath()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "Drivers", "ch341ser.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>弹出官方驱动安装器（需要用户在 UAC 里确认提权）。返回是否成功启动。</summary>
    public static bool LaunchInstaller()
    {
        var path = BundledInstallerPath();
        if (path == null) return false;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = true,
                Verb = "runas",           // 驱动安装需要管理员权限
                WorkingDirectory = Path.GetDirectoryName(path)!,
            });
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;                 // 用户在 UAC 里点了取消
        }
    }
}
