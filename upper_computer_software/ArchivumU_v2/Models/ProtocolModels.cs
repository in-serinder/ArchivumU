using System.Collections.Generic;
using ArchivumU_v2.Services;

namespace ArchivumU_v2.Models;

/// <summary>
/// 设备信息（对应 <c>AT+INFO</c> / <c>INIT=0+</c>）。
/// </summary>
public sealed class DeviceInfo
{
    public string Name { get; init; } = "";
    public string Firmware { get; init; } = "";
    public bool PasswordEnabled { get; init; }
    public int AccessCount { get; init; }
    public int BlockCount { get; init; }
    public int KeyCount { get; init; }
    public string Encryption { get; init; } = "NON";
    public long TotalSize { get; init; }
    /// <summary>设备是否已经执行过 INIT。</summary>
    public bool Initialized { get; init; } = true;

    /// <summary>0x50（配置片）/ 0x51（数据片）容量代码：1..6 = 24C32..24C1024。</summary>
    public byte Chip0Code { get; init; }
    public byte Chip1Code { get; init; }

    public string EncryptionDisplay => Encryption switch
    {
        "AES" => "AES-256-GCM",
        "XOR" => "XOR",
        "CESAR" => "Caesar",
        "RC4" => "RC4",
        _ => "未加密"
    };
}

/// <summary>容量信息（<c>AT+GET+SIZE</c>）。</summary>
public sealed class CapacityInfo
{
    public long ChipSize { get; init; }
    public long Total { get; init; }
    public long Used { get; init; }
    public long Free { get; init; }

    public double UsedPercent => Total <= 0 ? 0 : (double)Used / Total * 100.0;

    public static CapacityInfo Empty => new();
}

/// <summary>
/// 一条记录的原始内容：密文/明文字节 + 记录头里的 nonce/tag。
/// AES-GCM 需要 nonce+tag 才能验签，所以读取接口不能只回字节。
/// </summary>
public sealed class ValueRecord
{
    public ValueRecord(byte[] data, bool encrypted = false, byte[]? nonce = null, byte[]? tag = null)
    {
        Data = data;
        Encrypted = encrypted;
        Nonce = nonce;
        Tag = tag;
    }

    public byte[] Data { get; }
    public bool Encrypted { get; }

    /// <summary>12 字节 GCM nonce；老固件/P2.2 以下为 null。</summary>
    public byte[]? Nonce { get; }

    /// <summary>16 字节 GCM tag；老固件/P2.2 以下为 null。</summary>
    public byte[]? Tag { get; }
}

/// <summary>单个键值对（在 V2 的业务语义里就是一条「凭据」）。</summary>
public sealed class KeyValueItem
{
    public string Key { get; init; } = "";
    public string Value { get; init; } = "";

    /// <summary>设备侧存的原始字节数（V2 列表只给长度，不给值）。</summary>
    public int Length { get; init; }

    /// <summary>最后修改时间（Unix 秒，0 表示未记录）。</summary>
    public long MTime { get; init; }

    /// <summary>这条记录是否带加密标志（设备侧仅做标记，不参与运算）。</summary>
    public bool Encrypted { get; init; }
}

/// <summary>一个数据块（在 V2 的业务语义里就是一个「分组」）。</summary>
public sealed class BlockInfo
{
    public int Id { get; init; }
    public string Name { get; init; } = "";

    /// <summary>块目录里记录的键数量（V2 列表只给结构，不回每条的值）。</summary>
    public int KeyCount { get; init; }

    /// <summary>创建时间 / 最后修改时间 / 上次打开时间（Unix 秒，0 = 未记录）。</summary>
    public long CTime { get; init; }
    public long MTime { get; init; }
    public long ATime { get; init; }

    public List<KeyValueItem> Items { get; } = new();
    public int Count => Items.Count > 0 ? Items.Count : KeyCount;
}

/// <summary>一次操作的结果。</summary>
public sealed class OpResult
{
    public bool Ok { get; init; }
    public int ErrorCode { get; init; }
    public string Raw { get; init; } = "";
    public string Message { get; init; } = "";

    public static OpResult Success(string raw = "") => new() { Ok = true, Raw = raw };
    public static OpResult Fail(int code, string raw = "") =>
        new() { Ok = false, ErrorCode = code, Raw = raw, Message = Protocol.Messages.ErrorText(code) };
}
