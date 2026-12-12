using System;
using System.Collections.Generic;
using System.Text;
using ArchivumU_v2.Models;

namespace ArchivumU_v2.Services;

/// <summary>
/// 串口链路的抽象。V2 目前用 <see cref="DeviceSession"/>（AT 文本协议）；
/// 将来固件改成二进制帧协议时，只需换一个实现，上层业务不用动。
/// </summary>
public interface IDeviceLink
{
    string PortName { get; }
    Task<string> SendAsync(string command, int timeoutMs = 4000, CancellationToken ct = default);
}

/// <summary>
/// 设备协议抽象 —— 这是给「下位机大重构」预留的接缝。
///
/// 现状：<see cref="ProtocolV1"/>（AT 文本指令，见 CMD.md）。
/// 将来：固件改成 V2 协议（二进制帧 / 分块读 / 真 DEFRAG）时，新增一个
/// <see cref="IDeviceProtocol"/> 实现并在 <see cref="ProtocolRegistry"/> 里注册即可，
/// UI 与 ViewModel 一行都不用改。
/// </summary>
public interface IDeviceProtocol
{
    string Id { get; }
    string DisplayName { get; }

    // ---- 指令构造 ----
    string BuildVersion();
    string BuildInfo();
    string BuildCapacity();
    string BuildUsage();
    string BuildAllBlocks();
    string BuildReadKey(int blockId, string key);
    string BuildWrite(int blockId, string key, string value);
    /// <summary>按原始字节写入（十六进制编码），用于克隆时保证字节级一致。</summary>
    string BuildWriteRaw(int blockId, string key, byte[] value);
    string BuildUpdateKey(int blockId, string key, string value);
    string BuildCreateBlock(string name, int size);
    string BuildRenameBlock(int blockId, string newName);
    string BuildDeleteBlock(int blockId);
    string BuildDeleteKey(int blockId, string key);
    string BuildVerifyPassword(string password);
    string BuildInit(string name, string? password, int algorithm, int sizeCode);

    // ---- 回包解析 ----
    bool LooksLikeDevice(string raw);
    DeviceInfo? ParseInfo(string raw);
    CapacityInfo? ParseCapacity(string raw);
    IReadOnlyList<BlockInfo> ParseBlocks(string raw);
    string? ParseValue(string raw);
    OpResult ParseResult(string raw);
    (bool Ok, int Code) ParseAuth(string raw);
    int? ParseCreatedBlockId(string raw);
}

/// <summary>协议通用工具：回包清洗、行提取、错误码文案。</summary>
public static class Protocol
{
    public static class Messages
    {
        public static string ErrorText(int code) => code switch
        {
            0 => "成功",
            1 => "设备返回失败",
            2 => "设备未设置密码",
            3 => "未通过身份验证（请先解锁设备）",
            4 => "参数错误",
            5 => "未知错误",
            6 => "数据区已满",
            7 => "数据区未初始化",
            8 => "分配位图已满（分组数量达到上限）",
            9 => "分组不存在",
            10 => "该凭据不存在",
            11 => "分组名已存在",
            12 => "凭据已存在",
            13 => "容量代码非法",
            14 => "只读锁定",
            15 => "校验失败",
            16 => "不支持的加密算法",
            17 => "超时",
            _ => "错误码 " + code
        };
    }

    /// <summary>协议终止行前缀 —— 收到其中任一前缀即视为一条完整应答。</summary>
    private static readonly string[] Terminals =
    {
        "DATA+", "ERR+", "INFO+", "RESULT+", "AUTH+", "USAGE+", "VERSION+", "ENCINFO+", "INIT=0"
    };

    public static bool IsTerminalLine(string line)
    {
        foreach (var p in Terminals)
            if (line.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// 把原始字节流里混进来的噪声行（上电自检 BOOT、调试回显 RXn:）滤掉，
    /// 只留协议行。V1 的坑就是解析器假设「回包第一行就是协议行」。
    /// </summary>
    public static string Extract(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var kept = new List<string>();
        foreach (var piece in raw.Replace("\r", "\n").Split('\n'))
        {
            var line = piece.Trim('\0', ' ', '\t');
            if (line.Length == 0) continue;
            if (IsTerminalLine(line)) kept.Add(line);
        }
        return kept.Count > 0 ? string.Join("\n", kept) : raw.Trim();
    }

    /// <summary>按前缀挑第一条协议行。</summary>
    public static string? PickLine(string? raw, params string[] prefixes)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        foreach (var piece in raw.Replace("\r", "\n").Split('\n'))
        {
            var line = piece.Trim('\0', ' ', '\t');
            if (line.Length == 0) continue;
            foreach (var p in prefixes)
                if (line.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return line;
        }
        return null;
    }

    /// <summary>把一个可能含 '+' 的值处理成安全形式（'+' 是协议分隔符）。</summary>
    public static string SanitizeValue(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\r':
                case '\n':
                    break;
                case '+':
                    sb.Append('＋');   // 全角，避免撞分隔符
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }
}

/// <summary>
/// V1 文本协议实现（CMD.md）。所有方法都是纯函数，便于单元测试。
/// </summary>
public sealed class ProtocolV1 : IDeviceProtocol
{
    public string Id => "v1";
    public string DisplayName => "AT 文本协议 V1";

    public string BuildVersion() => "AT+VERSION";
    public string BuildInfo() => "AT+INFO";
    public string BuildCapacity() => "AT+GET+SIZE";
    public string BuildUsage() => "AT+USAGE";
    public string BuildAllBlocks() => "AT+GET+ALL+BLOCK";

    public string BuildReadKey(int blockId, string key) => $"AT+READ+KEY+{blockId}+{key}";
    public string BuildWrite(int blockId, string key, string value) =>
        $"AT+WRITE+{blockId}+{key}+{Protocol.SanitizeValue(value)}";

    public string BuildWriteRaw(int blockId, string key, byte[] value) =>
        $"AT+WRITE+RAW+{blockId}+{key}+{Convert.ToHexString(value)}";
    public string BuildUpdateKey(int blockId, string key, string value) =>
        $"AT+UPDATE+KEY+{blockId}+{key}+{Protocol.SanitizeValue(value)}";
    public string BuildCreateBlock(string name, int size) =>
        $"AT+CREATE+BLOCK+{Protocol.SanitizeValue(name)}+{(size <= 0 ? "USIZE" : size.ToString())}";
    public string BuildRenameBlock(int blockId, string newName) =>
        $"AT+UPDATE+BLOCK+{blockId}+{Protocol.SanitizeValue(newName)}";
    public string BuildDeleteBlock(int blockId) => $"AT+DELETE+BLOCK+{blockId}";
    public string BuildDeleteKey(int blockId, string key) => $"AT+DELETE+KEY+1+{blockId}+{key}";
    public string BuildVerifyPassword(string password) => $"AT+AUTH+PASSWORD+VERIFY+{password}";
    public string BuildInit(string name, string? password, int algorithm, int sizeCode) =>
        $"AT+INIT+{Protocol.SanitizeValue(name)}+{(string.IsNullOrEmpty(password) ? "UPASS" : password)}+{algorithm}+{sizeCode}";

    public bool LooksLikeDevice(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return false;
        var line = Protocol.PickLine(raw, "VERSION+", "INFO+", "INIT=0");
        return line != null;
    }

    public DeviceInfo? ParseInfo(string raw)
    {
        var line = Protocol.PickLine(raw, "INFO+", "INIT=0");
        if (line == null) return null;

        if (line.StartsWith("INIT=0", StringComparison.OrdinalIgnoreCase))
        {
            var t = line.Split('+');
            return new DeviceInfo
            {
                Initialized = false,
                Firmware = t.Length > 1 ? t[1] : "",
                Name = ""
            };
        }

        // INFO+名字+版本+密码状态+接入计数+块数+键值数+加密+总容量
        var parts = line.Split('+');
        if (parts.Length < 8) return null;

        return new DeviceInfo
        {
            Name = parts[1],
            Firmware = parts[2],
            PasswordEnabled = parts[3].Equals("ENABLED", StringComparison.OrdinalIgnoreCase),
            AccessCount = TryInt(parts[4]),
            BlockCount = TryInt(parts[5]),
            KeyCount = TryInt(parts[6]),
            Encryption = parts[7],
            TotalSize = parts.Length > 8 ? TryLong(parts[8]) : 0,
            Initialized = true
        };
    }

    public CapacityInfo? ParseCapacity(string raw)
    {
        var line = Protocol.PickLine(raw, "DATA+");
        if (line == null) return null;
        var t = line.Split('+');
        // DATA+<单片容量>+<总>+<已用>+<空闲>
        if (t.Length < 5) return null;
        return new CapacityInfo
        {
            ChipSize = TryLong(t[1]),
            Total = TryLong(t[2]),
            Used = TryLong(t[3]),
            Free = TryLong(t[4])
        };
    }

    public IReadOnlyList<BlockInfo> ParseBlocks(string raw)
    {
        var line = Protocol.PickLine(raw, "DATA+");
        if (line == null) return Array.Empty<BlockInfo>();
        var body = line.Length > 5 ? line.Substring(5) : "";
        return ParseBlockBody(body);
    }

    public string? ParseValue(string raw)
    {
        var line = Protocol.PickLine(raw, "DATA+");
        if (line == null) return null;
        return line.Length > 5 ? line.Substring(5) : "";
    }

    public OpResult ParseResult(string raw)
    {
        var err = Protocol.PickLine(raw, "ERR+");
        if (err != null)
        {
            var code = TryInt(err.Split('+')[1]);
            return OpResult.Fail(code, raw);
        }
        var res = Protocol.PickLine(raw, "RESULT+");
        if (res != null)
        {
            var parts = res.Split('+');
            var code = parts.Length > 1 ? TryInt(parts[1]) : 1;
            return code == 0 ? OpResult.Success(raw) : OpResult.Fail(code, raw);
        }
        return OpResult.Fail(5, raw);
    }

    public (bool Ok, int Code) ParseAuth(string raw)
    {
        var line = Protocol.PickLine(raw, "AUTH+");
        if (line == null) return (false, -1);
        var code = TryInt(line.Split('+')[1]);
        // AUTH+0 已验证；AUTH+2 表示设备未设密码，也视为可用
        return (code == 0 || code == 2, code);
    }

    public int? ParseCreatedBlockId(string raw)
    {
        var line = Protocol.PickLine(raw, "DATA+");
        if (line == null) return null;
        var v = line.Length > 5 ? line.Substring(5) : "";
        return int.TryParse(v.Trim(), out var id) ? id : null;
    }

    // ---------------------------------------------------------------- 块解析
    /// <summary>
    /// 解析 DATA+[名;ID](k=v,k=v)|[名;ID](...) 。
    /// 说明：协议没有转义，值里出现 ')' 会提前截断（已知限制，文档里已注明）；
    /// 值的权威来源是 AT+READ+KEY，列表里的 value 只用于占位显示。
    /// </summary>
    internal static IReadOnlyList<BlockInfo> ParseBlockBody(string body)
    {
        var list = new List<BlockInfo>();
        int i = 0;
        while (i < body.Length)
        {
            if (body[i] != '[')
            {
                i++;
                continue;
            }

            int semi = body.IndexOf(';', i);
            int close = semi < 0 ? -1 : body.IndexOf(']', semi);
            if (semi < 0 || close < 0) break;

            var name = body.Substring(i + 1, semi - i - 1);
            var idText = body.Substring(semi + 1, close - semi - 1);
            int id = int.TryParse(idText, out var pid) ? pid : 0;

            var block = new BlockInfo { Id = id, Name = name };

            int open = close + 1 < body.Length && body[close + 1] == '(' ? close + 1 : -1;
            if (open >= 0)
            {
                int end = body.IndexOf(')', open);
                if (end < 0) end = body.Length;
                var kv = body.Substring(open + 1, end - open - 1);
                foreach (var pair in SplitPairs(kv))
                {
                    int eq = pair.IndexOf('=');
                    if (eq <= 0) continue;
                    block.Items.Add(new KeyValueItem
                    {
                        Key = pair.Substring(0, eq),
                        Value = pair.Substring(eq + 1)
                    });
                }
                i = Math.Min(end + 1, body.Length);
            }
            else
            {
                i = close + 1;
            }

            list.Add(block);
            if (i < body.Length && body[i] == '|') i++;
        }
        return list;
    }

    private static IEnumerable<string> SplitPairs(string content)
    {
        if (string.IsNullOrEmpty(content)) yield break;
        foreach (var p in content.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = p.Trim();
            if (t.Length > 0) yield return t;
        }
    }

    internal static int TryInt(string? s) => int.TryParse(s?.Trim(), out var v) ? v : 0;
    internal static long TryLong(string? s) => long.TryParse(s?.Trim(), out var v) ? v : 0;
}

/// <summary>
/// V2 协议标记。
///
/// 真正的收发逻辑在 <see cref="BinaryApi"/> 与 <see cref="P2Frame"/>：
/// 本类只作为「这条会话走二进制帧」的类型标记（<see cref="DeviceSession.IsBinary"/>），
/// 以及给界面显示协议名。文本接口的 Build* / Parse* 在这里一律抛异常，
/// 防止有人误用文本路径。
/// </summary>
public sealed class ProtocolV2 : IDeviceProtocol
{
    public string Id => "v2";
    public string DisplayName => "二进制帧协议 P2.0";

    private static NotSupportedException Unsupported() =>
        new("P2.0 使用二进制帧，请走 BinaryApi（文本接口对 V2 不可用）。");

    public string BuildVersion() => throw Unsupported();
    public string BuildInfo() => throw Unsupported();
    public string BuildCapacity() => throw Unsupported();
    public string BuildUsage() => throw Unsupported();
    public string BuildAllBlocks() => throw Unsupported();
    public string BuildReadKey(int blockId, string key) => throw Unsupported();
    public string BuildWrite(int blockId, string key, string value) => throw Unsupported();
    public string BuildWriteRaw(int blockId, string key, byte[] value) => throw Unsupported();
    public string BuildUpdateKey(int blockId, string key, string value) => throw Unsupported();
    public string BuildCreateBlock(string name, int size) => throw Unsupported();
    public string BuildRenameBlock(int blockId, string newName) => throw Unsupported();
    public string BuildDeleteBlock(int blockId) => throw Unsupported();
    public string BuildDeleteKey(int blockId, string key) => throw Unsupported();
    public string BuildVerifyPassword(string password) => throw Unsupported();
    public string BuildInit(string name, string? password, int algorithm, int sizeCode) => throw Unsupported();

    public bool LooksLikeDevice(string raw) => false;
    public DeviceInfo? ParseInfo(string raw) => throw Unsupported();
    public CapacityInfo? ParseCapacity(string raw) => throw Unsupported();
    public IReadOnlyList<BlockInfo> ParseBlocks(string raw) => throw Unsupported();
    public string? ParseValue(string raw) => throw Unsupported();
    public OpResult ParseResult(string raw) => throw Unsupported();
    public (bool Ok, int Code) ParseAuth(string raw) => throw Unsupported();
    public int? ParseCreatedBlockId(string raw) => throw Unsupported();
}

/// <summary>按协议版本号挑选实现（<c>AT+VERSION</c> 的第二个字段，如 <c>P1.0</c>）。</summary>
public static class ProtocolRegistry
{
    private static readonly IDeviceProtocol V1 = new ProtocolV1();
    private static readonly IDeviceProtocol V2 = new ProtocolV2();

    public static IDeviceProtocol Current { get; private set; } = V1;

    public static IDeviceProtocol Resolve(string? protocolVersion)
    {
        if (!string.IsNullOrEmpty(protocolVersion) &&
            protocolVersion.StartsWith("P2", StringComparison.OrdinalIgnoreCase))
        {
            Current = V2;
            return Current;
        }
        Current = V1;
        return Current;
    }

    public static IDeviceProtocol ForId(string id) =>
        string.Equals(id, "v2", StringComparison.OrdinalIgnoreCase) ? V2 : V1;
}
