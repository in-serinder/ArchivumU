namespace ArchivumU.Models;

public class AT_CMDRXPeaserHelperModel
{
    public static DevBaseInfo ParseInfoResponse(string response)
    {
        if (string.IsNullOrEmpty(response))
            return null;

        // ★ 设备回包里可能夹着非协议行：
        //     - 上电自检的 "BOOT 1.0.10 P2=0 ACK=1 ..."（复位瞬间打一行）
        //     - 固件调试用的 RX 回显探针 "RX7:AT+INFO"
        //   原实现直接 response.Split('+')，一旦前面有噪声，parts[0] 就是
        //   "RX7:AT" 之类，永远匹配不到 "INFO"，于是界面报
        //   "Init Failed: Device COMx Already Init And Join DeviceList"，
        //   而设备本身完全正常。这里先按行挑出真正的协议行再解析。
        string payload = null;
        foreach (var rawLine in response.Replace("\r", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("INFO+") || line.StartsWith("INIT=0+"))
            {
                payload = line;
                break;
            }
        }
        if (payload == null)
            return null;

        var parts = payload.Split('+');

        // 情况1：设备已初始化
        // INFO+设备名+固件版本+密码状态+接入计数+块数量+键值对数量+加密方式+总容量
        // 共 9 段，因此要求 Length >= 9（原来写 >=7 却访问 parts[8]，会越界进 catch）
        if (parts.Length >= 9 && parts[0] == "INFO")
        {
            try
            {
                return new DevBaseInfo
                {
                    DeviceName = parts[1],
                    FirmwareVersion = parts[2],
                    PasswordStatus = parts[3] == "ENABLED",
                    AccessCount = int.TryParse(parts[4], out int access) ? access : 0,
                    BlockCount = int.TryParse(parts[5], out int blocks) ? blocks : 0,
                    KeyValueCount = int.TryParse(parts[6], out int kv) ? kv : 0,
                    EncryptionType = parts[7],
                    TotalSize = long.TryParse(parts[8], out long size) ? size : 0
                };
            }
            catch
            {
                return null;
            }
        }
    
        // 情况2：设备未初始化 - INIT=0+固件版本
        if (parts.Length >= 2 && parts[0] == "INIT=0")
        {
            return new DevBaseInfo
            {
                DeviceName = null,
                FirmwareVersion = parts[1],
                PasswordStatus = false,
                AccessCount = 0,
                BlockCount = 0,
                KeyValueCount = 0
            };
        }
    
        return null;
    }
}

/// <summary>
/// 设备基本信息信息 类
/// </summary>
public class DevBaseInfo
{
    public string DeviceName { get; set; }
    public string FirmwareVersion { get; set; }
    public bool PasswordStatus { get; set; }
    public int AccessCount { get; set; }
    public int BlockCount { get; set; }
    public int KeyValueCount { get; set; }
    public long TotalSize { get; set; }
    public string EncryptionType { get; set; }
}
