using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArchivumU_v2.Services;

/// <summary>已识别的设备（按端口记住，便于下次开机直接显示）。</summary>
public sealed class DeviceRecord
{
    public string Port { get; set; } = "";
    public string Name { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string Encryption { get; set; } = "NON";
    public bool PasswordEnabled { get; set; }
    public string LastSeen { get; set; } = "";
    /// <summary>用户勾选「记住密码」时才写入（本机弱混淆，仅防肩窥）。</summary>
    public string? ObfuscatedPassword { get; set; }
}

public sealed class AppSettings
{
    /// <summary>关闭窗口时最小化到托盘（后台常驻）。</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>启动后直接进入托盘，不弹主窗口。</summary>
    public bool StartMinimized { get; set; }
    /// <summary>插入串口设备时自动探测并连接。</summary>
    public bool AutoConnect { get; set; } = true;
    /// <summary>识别到新设备时弹出 Windows 通知。</summary>
    public bool NotifyOnConnect { get; set; } = true;
    /// <summary>上次选中的端口。</summary>
    public string? LastPort { get; set; }

    // ---- 以下为 2026-12-12 新增（设置窗口分区管理） ----

    /// <summary>界面语言：zh-CN / en-US（空 = 跟随系统）。</summary>
    public string? Language { get; set; }

    /// <summary>开机自启的"意图"（实际生效以注册表 Run 键为准）。</summary>
    public bool AutoStart { get; set; }

    /// <summary>启用全局快捷键（快速粘贴弹窗）。</summary>
    public bool QuickPasteEnabled { get; set; } = true;

    /// <summary>快速粘贴的热键，格式 "Ctrl+Alt+P"。</summary>
    public string QuickPasteHotKey { get; set; } = "Ctrl+Alt+P";

    /// <summary>导出备份默认开启文件加密。</summary>
    public bool BackupEncryptByDefault { get; set; } = true;

    /// <summary>备份默认保存目录（空 = 文档目录）。</summary>
    public string? BackupDir { get; set; }

    /// <summary>用户已拒绝过 CH340 驱动安装提示（不再重复弹）。</summary>
    public bool Ch340Prompted { get; set; }
}

/// <summary>
/// 本地配置（%AppData%/ArchivumU_v2/config.json）。
/// V1 的坑：写完配置不刷新内存集合 → 界面空白。V2 里 <see cref="Save"/> 只是落盘，
/// 内存状态由 ViewModel 自己维护，不存在两份真相。
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Dir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ArchivumU_v2");

    private string ConfigPath => Path.Combine(Dir, "config.json");

    public AppSettings Settings { get; private set; } = new();
    public List<DeviceRecord> KnownDevices { get; private set; } = new();

    private sealed class Root
    {
        public AppSettings? Settings { get; set; }
        public List<DeviceRecord>? Devices { get; set; }
    }

    public void Load()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(ConfigPath)) return;

            var root = JsonSerializer.Deserialize<Root>(File.ReadAllText(ConfigPath), JsonOpts);
            if (root?.Settings != null) Settings = root.Settings;
            if (root?.Devices != null) KnownDevices = root.Devices;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ConfigStore] 读取失败，使用默认值: {ex.Message}");
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var root = new Root { Settings = Settings, Devices = KnownDevices };
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(root, JsonOpts));
            File.Move(tmp, ConfigPath, true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ConfigStore] 保存失败: {ex.Message}");
        }
    }

    public DeviceRecord? Find(string port) =>
        KnownDevices.FirstOrDefault(d => string.Equals(d.Port, port, StringComparison.OrdinalIgnoreCase));

    public void Upsert(DeviceRecord record)
    {
        var old = Find(record.Port);
        if (old != null) KnownDevices.Remove(old);
        KnownDevices.Add(record);
        Save();
    }

    public void Remove(string port)
    {
        var old = Find(port);
        if (old == null) return;
        KnownDevices.Remove(old);
        Save();
    }

    // ------------------------------------------------------------ 弱混淆口令
    // 说明：这里只是「防肩窥」级别的混淆，不是加密。密钥由机器名派生，
    // 换机器就解不开 —— 换机器重新输入一次即可。
    private static byte[] Key()
    {
        var seed = Encoding.UTF8.GetBytes("ArchivumU_v2|" + Environment.MachineName);
        using var sha = System.Security.Cryptography.SHA256.Create();
        return sha.ComputeHash(seed);
    }

    public static string Obfuscate(string plain)
    {
        var key = Key();
        var data = Encoding.UTF8.GetBytes(plain);
        for (int i = 0; i < data.Length; i++) data[i] ^= key[i % key.Length];
        return Convert.ToBase64String(data);
    }

    public static string? Deobfuscate(string? cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return null;
        try
        {
            var key = Key();
            var data = Convert.FromBase64String(cipher);
            for (int i = 0; i < data.Length; i++) data[i] ^= key[i % key.Length];
            return Encoding.UTF8.GetString(data);
        }
        catch
        {
            return null;
        }
    }
}
