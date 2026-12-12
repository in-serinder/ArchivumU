using System;

namespace ArchivumU_v2.Services;

/// <summary>固件 V2（P2.0）协议状态码，与 <c>firmware_keil_v2/P2.h</c> 一一对应。</summary>
public static class P2Status
{
    public const byte Ok = 0;
    public const byte Fail = 1;
    public const byte NoPassword = 2;
    public const byte NotAuthorized = 3;
    public const byte Param = 4;
    public const byte Unknown = 5;
    public const byte DataFull = 6;
    public const byte DataNotInit = 7;
    public const byte BitmapFull = 8;
    public const byte BlockNotFound = 9;
    public const byte KeyNotFound = 10;
    public const byte BlockExist = 11;
    public const byte KeyExist = 12;
    public const byte SizeInvalid = 13;
    public const byte WriteProtect = 14;
    public const byte CrcFail = 15;
    public const byte EncUnsupported = 16;
    public const byte Timeout = 17;
    public const byte FrameCrc = 0x80;
    public const byte FrameLen = 0x81;
    public const byte UnknownCmd = 0x82;
    public const byte Busy = 0x83;
    public const byte NotSupported = 0x84;
    public const byte LayoutInvalid = 0x85;

    public static string Text(byte status) => status switch
    {
        Ok => "成功",
        Fail => "设备返回失败",
        NoPassword => "设备未设置密码",
        NotAuthorized => "未通过身份验证（请先解锁设备）",
        Param => "参数错误",
        Unknown => "未知错误",
        DataFull => "数据区已满",
        DataNotInit => "设备尚未初始化",
        BitmapFull => "分组数量达到上限",
        BlockNotFound => "分组不存在",
        KeyNotFound => "该凭据不存在",
        BlockExist => "分组名已存在",
        KeyExist => "凭据已存在",
        SizeInvalid => "芯片容量代码非法",
        WriteProtect => "只读锁定",
        CrcFail => "校验失败",
        EncUnsupported => "不支持的加密算法",
        Timeout => "设备响应超时",
        FrameCrc => "帧校验失败（CRC 不匹配）",
        FrameLen => "帧长度非法",
        UnknownCmd => "未知命令",
        Busy => "设备忙",
        NotSupported => "该功能在 V2.0 中尚未实现",
        LayoutInvalid => "存储布局无效",
        _ => "错误码 " + status
    };
}

/// <summary>
/// P2.0 二进制帧编解码。
///
/// 帧格式（与 <c>P2.c</c> 完全一致）：
/// <code>
/// 请求  A5 5A | LEN | SEQ | CMD    | payload | CRC_L CRC_H
/// 应答  A5 5A | LEN | SEQ | STATUS | payload | CRC_L CRC_H
/// LEN   = 2 + payload 长度（含 SEQ 与 CMD/STATUS）
/// CRC16 = MODBUS 多项式 0xA001，初值 0xFFFF，覆盖 "A5..payload 末尾"
/// </code>
/// </summary>
public static class P2Frame
{
    public const byte H1 = 0xA5;
    public const byte H2 = 0x5A;
    public const int MaxPayload = 253;

    // ---- 系统类 ----
    public const byte CmdPing = 0x01;
    public const byte CmdVersion = 0x02;
    public const byte CmdInfo = 0x03;
    public const byte CmdCapacity = 0x04;
    public const byte CmdConfigGet = 0x05;
    public const byte CmdConfigEnc = 0x06;

    // ---- 鉴权 ----
    public const byte CmdAuthVerify = 0x10;
    public const byte CmdAuthSet = 0x11;
    public const byte CmdAuthEnable = 0x12;
    public const byte CmdAuthDisable = 0x13;
    public const byte CmdAuthLogout = 0x14;

    // ---- 分组 ----
    public const byte CmdBlockCreate = 0x20;
    public const byte CmdBlockRename = 0x21;
    public const byte CmdBlockDelete = 0x22;
    public const byte CmdBlockList = 0x23;
    public const byte CmdBlockOpen = 0x24;
    public const byte CmdBlockGet = 0x25;

    // ---- 凭据 ----
    public const byte CmdKvWrite = 0x30;
    public const byte CmdKvWriteEnc = 0x31;
    public const byte CmdKvRead = 0x32;
    public const byte CmdKvDelete = 0x33;
    public const byte CmdKvMeta = 0x34;
    public const byte CmdKvList = 0x41;

    // ---- 维护 ----
    public const byte CmdInit = 0x50;
    public const byte CmdFormat = 0x51;
    public const byte CmdDefrag = 0x52;

    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }

    public static byte[] Build(byte seq, byte cmd, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayload)
            throw new ArgumentOutOfRangeException(nameof(payload), "payload 超过 253 字节，请分块");

        var frame = new byte[5 + payload.Length + 2];
        frame[0] = H1;
        frame[1] = H2;
        frame[2] = (byte)(2 + payload.Length);
        frame[3] = seq;
        frame[4] = cmd;
        payload.CopyTo(frame.AsSpan(5));

        var crc = Crc(frame.AsSpan(0, 5 + payload.Length));
        frame[^2] = (byte)(crc & 0xFF);
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }
}

/// <summary>一帧应答。</summary>
public sealed class FrameReply
{
    public byte Seq { get; init; }
    public byte Status { get; init; }
    public byte[] Payload { get; init; } = Array.Empty<byte>();

    public bool Ok => Status == P2Status.Ok;
}
