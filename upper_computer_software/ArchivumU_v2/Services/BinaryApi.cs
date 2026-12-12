using System;
using System.Collections.Generic;
using System.Text;
using ArchivumU_v2.Models;

namespace ArchivumU_v2.Services;

/// <summary>
/// 固件 V2（P2.0 二进制帧）的业务层。
///
/// 与 <see cref="ProtocolV1"/> 的区别：
///  * 值以**原始字节**传输，不再有 <c>+ , )</c> 这类分隔符冲突，也不需要 hex；
///  * 列表只回结构与长度，值按需单条读取（省带宽，也让加密值不会在列表里露出片段）；
///  * 每条命令都有 CRC，坏帧直接丢弃，不会出现 V1 那种「回包被下一条命令读走」。
/// </summary>
public static class BinaryApi
{
    // ---------------------------------------------------------------- 读信息

    public static async Task<DeviceInfo?> ReadInfoAsync(DeviceSession s, CancellationToken ct = default)
    {
        var r = await s.SendFrameAsync(P2Frame.CmdInfo, null, 3000, ct).ConfigureAwait(false);

        if (r.Status == P2Status.DataNotInit)
        {
            // 未初始化：payload = 0,0,0,0,fw0,fw1,fw2
            var fw = r.Payload.Length >= 7
                ? $"V{r.Payload[4]}.{r.Payload[5]}.{r.Payload[6]}"
                : "";
            return new DeviceInfo { Initialized = false, Firmware = fw, Name = "" };
        }

        if (!r.Ok) return null;
        return ParseInfo(r.Payload, ProtoMinorOf(s));
    }

    /// <summary>
    /// 协议次版本号：P1.x → 0、P2.0 → 0、P2.1 → 1、P2.2 → 2。
    /// 固件字段宽度是随版本变的（容量字段 2B→4B、KV_READ 是否带 nonce/tag），
    /// 所以解析前必须先看这个号，不能相信"它一定是新格式"。
    /// </summary>
    public static int ProtoMinorOf(DeviceSession s)
    {
        var v = s.ProtocolVersion;               // 例如 "P2.1"
        if (string.IsNullOrEmpty(v)) return 0;
        var dot = v.IndexOf('.');
        return dot >= 0 && int.TryParse(v[(dot + 1)..], out var minor) ? minor : 0;
    }

    private static DeviceInfo? ParseInfo(byte[] p, int minor)
    {
        // flags enc pwd nlen name[..] fw0 fw1 fw2 access u16 chip0 chip1
        //   total  (P2.0: u16   / P2.1+: u32，24C1024=131072)
        //   blocks u8  keys u16
        if (p.Length < 4) return null;

        var pwd = p[2] != 0;
        var nlen = p[3];
        var tail = minor >= 1 ? 8 : 6;          // chip0 chip1 total blocks keys
        if (p.Length < 4 + nlen + 3 + 2 + tail) return null;

        var name = nlen == 0 ? "" : Encoding.UTF8.GetString(p, 4, nlen);
        var o = 4 + nlen;

        var fw = $"V{p[o]}.{p[o + 1]}.{p[o + 2]}";
        o += 3;

        var access = U16(p, o); o += 2;
        var chip0 = p[o++];
        var chip1 = p[o++];
        var total = minor >= 1 ? (long)U32(p, o) : U16(p, o);
        o += minor >= 1 ? 4 : 2;
        var blocks = p[o++];
        var keys = U16(p, o);

        return new DeviceInfo
        {
            Name = name,
            Firmware = fw,
            PasswordEnabled = pwd,
            AccessCount = access,
            BlockCount = blocks,
            KeyCount = keys,
            Encryption = LowCrypto.Name(LowCrypto.FromCode(p[1])),
            TotalSize = (int)Math.Min(total, int.MaxValue),
            Initialized = true,
            Chip0Code = chip0,
            Chip1Code = chip1,
        };
    }


    public static async Task<CapacityInfo?> ReadCapacityAsync(DeviceSession s, CancellationToken ct = default)
    {
        var r = await s.SendFrameAsync(P2Frame.CmdCapacity, null, 3000, ct).ConfigureAwait(false);
        if (!r.Ok) return null;

        var p = r.Payload;
        var minor = ProtoMinorOf(s);

        // P2.2/P2.1：[0]chip0 [1]chip1 total u32 used u32 free u32 [14]usage hwm u32 next u32 = 23B
        // P2.0    ：容量字段是 2 字节，长度也不一样，按老宽度解
        if (minor >= 1 && p.Length >= 23)
        {
            var total = U32(p, 2);
            return new CapacityInfo
            {
                ChipSize = total,        // 数据片（0x51）容量
                Total = total,
                Used = U32(p, 6),
                Free = U32(p, 10),
            };
        }

        if (p.Length >= 10)
        {
            // 老固件（P2.0）15 字节帧：total u16 | 两个复用字段 | used u16 | free u16 | ...
            // 用真机实测帧校对过：used 在 [6..7]、free 在 [8..9]
            // （格式化后应为 used=0 / free=total-16）。对不上就不显示，宁可空着也不给错数。
            var total16 = U16(p, 0);
            var used16 = U16(p, 6);
            var free16 = U16(p, 8);
            if (used16 <= total16 && free16 <= total16)
            {
                return new CapacityInfo
                {
                    ChipSize = total16,
                    Total = total16,
                    Used = used16,
                    Free = free16,
                };
            }
            return null;
        }

        return null;
    }

    /// <summary>0x52 空间整理：回 12B [可回收碎片 u32][used u32][free u32]。</summary>
    public static async Task<(uint Reclaimable, uint Used, uint Free)?> DefragAsync(
        DeviceSession s, CancellationToken ct = default)
    {
        var r = await s.SendFrameAsync(P2Frame.CmdDefrag, null, 8000, ct).ConfigureAwait(false);
        if (!r.Ok || r.Payload.Length < 12) return null;
        var p = r.Payload;
        return ((uint)U32(p, 0), (uint)U32(p, 4), (uint)U32(p, 8));
    }


    /// <summary>读配置区（加密算法、KDF、盐、key blob）。</summary>
    public static async Task<(byte Enc, byte Kdf, byte[] Salt, byte[] Blob)?> ReadConfigAsync(
        DeviceSession s, CancellationToken ct = default)
    {
        var r = await s.SendFrameAsync(P2Frame.CmdConfigGet, null, 3000, ct).ConfigureAwait(false);
        if (!r.Ok || r.Payload.Length < 19) return null;

        var p = r.Payload;
        var salt = new byte[16];
        Array.Copy(p, 2, salt, 0, 16);

        var blen = p[18];
        var blob = new byte[blen];
        if (blen > 0 && p.Length >= 19 + blen) Array.Copy(p, 19, blob, 0, blen);

        return (p[0], p[1], salt, blob);
    }

    // ---------------------------------------------------------------- 分组

    public static async Task<List<BlockInfo>> ReadBlocksAsync(DeviceSession s, CancellationToken ct = default)
    {
        var list = new List<BlockInfo>();

        var start = 0;
        for (var guard = 0; guard < 64; guard++)
        {
            var req = new byte[] { (byte)start, 8 };
            var r = await s.SendFrameAsync(P2Frame.CmdBlockList, req, 6000, ct).ConfigureAwait(false);
            if (!r.Ok || r.Payload.Length == 0) break;

            var p = r.Payload;
            var count = p[0];
            var o = 1;

            for (var i = 0; i < count; i++)
            {
                if (o + 13 > p.Length) break;

                var id = U16(p, o); o += 2;
                var kv = U16(p, o); o += 2;
                var mtime = U32(p, o); o += 4;
                var atime = U32(p, o); o += 4;
                var nlen = p[o++];

                if (o + nlen > p.Length) break;
                var name = nlen == 0 ? "" : Encoding.UTF8.GetString(p, o, nlen);
                o += nlen;

                list.Add(new BlockInfo
                {
                    Id = id,
                    Name = name,
                    KeyCount = kv,
                    MTime = mtime,
                    ATime = atime,
                });
            }

            start += count;
            if (count == 0) break;
        }

        return list;
    }

    /// <summary>打开分组：设备回「上一次打开时间」，随后把 atime 写成本次时间。</summary>
    public static async Task<long?> OpenBlockAsync(DeviceSession s, int blockId, CancellationToken ct = default)
    {
        var req = new byte[6];
        PutU16(req, 0, (ushort)blockId);
        PutU32(req, 2, UnixNow());

        var r = await s.SendFrameAsync(P2Frame.CmdBlockOpen, req, 4000, ct).ConfigureAwait(false);
        if (!r.Ok || r.Payload.Length < 4) return null;
        return U32(r.Payload, 0);
    }

    public static async Task<(OpResult Result, int? Id)> CreateBlockAsync(DeviceSession s, string name,
        CancellationToken ct = default)
    {
        var nb = Encoding.UTF8.GetBytes(name);
        if (nb.Length == 0 || nb.Length > 20) return (OpResult.Fail(P2Status.Param), null);

        var req = new byte[1 + nb.Length + 4];
        req[0] = (byte)nb.Length;
        Buffer.BlockCopy(nb, 0, req, 1, nb.Length);
        PutU32(req, 1 + nb.Length, UnixNow());

        var r = await s.SendFrameAsync(P2Frame.CmdBlockCreate, req, 6000, ct).ConfigureAwait(false);
        if (!r.Ok) return (Fail(r), null);
        if (r.Payload.Length < 2) return (OpResult.Fail(P2Status.Param), null);
        return (OpResult.Success(), U16(r.Payload, 0));
    }

    public static async Task<OpResult> RenameBlockAsync(DeviceSession s, int blockId, string newName,
        CancellationToken ct = default)
    {
        var nb = Encoding.UTF8.GetBytes(newName);
        if (nb.Length == 0 || nb.Length > 20) return OpResult.Fail(P2Status.Param);

        var req = new byte[3 + nb.Length];
        PutU16(req, 0, (ushort)blockId);
        req[2] = (byte)nb.Length;
        Buffer.BlockCopy(nb, 0, req, 3, nb.Length);

        var r = await s.SendFrameAsync(P2Frame.CmdBlockRename, req, 4000, ct).ConfigureAwait(false);
        return r.Ok ? OpResult.Success() : Fail(r);
    }

    public static async Task<OpResult> DeleteBlockAsync(DeviceSession s, int blockId,
        CancellationToken ct = default)
    {
        var req = new byte[2];
        PutU16(req, 0, (ushort)blockId);

        var r = await s.SendFrameAsync(P2Frame.CmdBlockDelete, req, 6000, ct).ConfigureAwait(false);
        return r.Ok ? OpResult.Success() : Fail(r);
    }

    // ---------------------------------------------------------------- 凭据

    /// <summary>读一个分组的键列表（只含结构：键名、长度、修改时间、是否加密）。</summary>
    public static async Task<List<KeyValueItem>> ReadKeysAsync(DeviceSession s, int blockId,
        CancellationToken ct = default)
    {
        var list = new List<KeyValueItem>();
        var start = 0;

        for (var guard = 0; guard < 256; guard++)
        {
            var req = new byte[] { (byte)(blockId & 0xFF), (byte)(blockId >> 8), (byte)start, 12 };
            var r = await s.SendFrameAsync(P2Frame.CmdKvList, req, 6000, ct).ConfigureAwait(false);
            if (!r.Ok || r.Payload.Length == 0) break;

            var p = r.Payload;
            var count = p[0];
            var o = 1;

            for (var i = 0; i < count; i++)
            {
                if (o + 9 > p.Length) break;

                var klen = p[o++];
                if (o + klen + 8 > p.Length) break;
                var key = klen == 0 ? "" : Encoding.UTF8.GetString(p, o, klen);
                o += klen;

                var flags = p[o++];
                var enc = p[o++];
                var mtime = U32(p, o); o += 4;
                var vlen = U16(p, o); o += 2;

                list.Add(new KeyValueItem
                {
                    Key = key,
                    Length = vlen,
                    MTime = mtime,
                    Encrypted = (flags & 0x02) != 0 || enc != 0,
                });
            }

            start += count;
            if (count == 0) break;
        }

        return list;
    }

    /// <summary>读取一条凭据的原始字节（自动分块，单帧上限 200B）。</summary>
    public static async Task<byte[]?> ReadValueBytesAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        var rec = await ReadRecordAsync(s, blockId, key, ct).ConfigureAwait(false);
        return rec?.Data;
    }

    /// <summary>
    /// 读一条记录：返回密文/明文字节，P2.2 起还带回记录头里的 nonce/tag。
    /// AES-GCM 必须要 nonce+tag 才能验签，而 0x32 只回密文，
    /// 所以固件在首包末尾附了 28 字节（见 cmd_kv_read）。
    /// </summary>
    public static async Task<ValueRecord?> ReadRecordAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        var kb = Encoding.UTF8.GetBytes(key);
        if (kb.Length == 0 || kb.Length > 32) return null;

        var all = new List<byte>(256);
        var off = 0;
        var flags = (byte)0;
        byte[]? nonce = null, tag = null;

        for (var guard = 0; guard < 8; guard++)
        {
            var req = new byte[3 + kb.Length + 3];
            PutU16(req, 0, (ushort)blockId);
            req[2] = (byte)kb.Length;
            Buffer.BlockCopy(kb, 0, req, 3, kb.Length);
            PutU16(req, 3 + kb.Length, (ushort)off);
            req[5 + kb.Length] = 200;

            var r = await s.SendFrameAsync(P2Frame.CmdKvRead, req, 6000, ct).ConfigureAwait(false);
            if (!r.Ok) return null;

            // flags enc mtime4 total u16 clen u8 data [首包: nonce12 tag16]
            var p = r.Payload;
            if (p.Length < 9) return null;

            flags = p[0];
            var total = U16(p, 6);
            var clen = p[8];
            if (clen > 0 && p.Length >= 9 + clen)
                for (var i = 0; i < clen; i++) all.Add(p[9 + i]);

            if (off == 0 && p.Length >= 9 + clen + 28)
            {
                nonce = new byte[12];
                tag = new byte[16];
                Array.Copy(p, 9 + clen, nonce, 0, 12);
                Array.Copy(p, 9 + clen + 12, tag, 0, 16);
            }

            off += clen;
            if (clen == 0 || off >= total) break;
        }

        return new ValueRecord(all.ToArray(), (flags & 0x02) != 0, nonce, tag);
    }

    /// <summary>写入加密记录（0x31）：nonce/tag 落在记录头里，固件只存不算。</summary>
    public static async Task<OpResult> WriteEncAsync(DeviceSession s, int blockId, string key,
        byte[] nonce, byte[] tag, byte[] cipher, CancellationToken ct = default)
    {
        var kb = Encoding.UTF8.GetBytes(key);
        if (kb.Length == 0 || kb.Length > 32) return OpResult.Fail(P2Status.Param);
        if (nonce.Length != 12 || tag.Length != 16) return OpResult.Fail(P2Status.Param);

        var total = 2 + 4 + 1 + kb.Length + 2 + 12 + 16 + cipher.Length;
        if (total > P2Frame.MaxPayload) return OpResult.Fail(P2Status.Param);

        var req = new byte[total];
        PutU16(req, 0, (ushort)blockId);
        PutU32(req, 2, UnixNow());
        req[6] = (byte)kb.Length;
        Buffer.BlockCopy(kb, 0, req, 7, kb.Length);

        var vo = 7 + kb.Length;
        PutU16(req, vo, (ushort)cipher.Length);
        Buffer.BlockCopy(nonce, 0, req, vo + 2, 12);
        Buffer.BlockCopy(tag, 0, req, vo + 14, 16);
        Buffer.BlockCopy(cipher, 0, req, vo + 30, cipher.Length);

        var r = await s.SendFrameAsync(P2Frame.CmdKvWriteEnc, req, 12000, ct).ConfigureAwait(false);
        return r.Ok ? OpResult.Success() : Fail(r);
    }

    /// <summary>写入一条凭据的原始字节（明文或密文由调用方决定）。</summary>
    public static async Task<OpResult> WriteAsync(DeviceSession s, int blockId, string key,
        byte[] value, CancellationToken ct = default)
    {
        var kb = Encoding.UTF8.GetBytes(key);
        if (kb.Length == 0 || kb.Length > 32) return OpResult.Fail(P2Status.Param);

        var total = 2 + 4 + 1 + kb.Length + 2 + value.Length;
        if (total > P2Frame.MaxPayload)
            return OpResult.Fail(P2Status.Param);

        var req = new byte[total];
        PutU16(req, 0, (ushort)blockId);
        PutU32(req, 2, UnixNow());
        req[6] = (byte)kb.Length;
        Buffer.BlockCopy(kb, 0, req, 7, kb.Length);

        var vo = 7 + kb.Length;
        PutU16(req, vo, (ushort)value.Length);
        Buffer.BlockCopy(value, 0, req, vo + 2, value.Length);

        var r = await s.SendFrameAsync(P2Frame.CmdKvWrite, req, 12000, ct).ConfigureAwait(false);
        return r.Ok ? OpResult.Success() : Fail(r);
    }

    public static async Task<OpResult> DeleteKeyAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        var kb = Encoding.UTF8.GetBytes(key);
        if (kb.Length == 0 || kb.Length > 32) return OpResult.Fail(P2Status.Param);

        var req = new byte[3 + kb.Length];
        PutU16(req, 0, (ushort)blockId);
        req[2] = (byte)kb.Length;
        Buffer.BlockCopy(kb, 0, req, 3, kb.Length);

        var r = await s.SendFrameAsync(P2Frame.CmdKvDelete, req, 6000, ct).ConfigureAwait(false);
        return r.Ok ? OpResult.Success() : Fail(r);
    }

    // ---------------------------------------------------------------- 鉴权 / 维护

    public static async Task<(bool Ok, byte Status)> VerifyPasswordAsync(DeviceSession s, string password,
        CancellationToken ct = default)
    {
        var pb = Encoding.UTF8.GetBytes(password);
        if (pb.Length > 32) return (false, P2Status.Param);

        var req = new byte[1 + pb.Length];
        req[0] = (byte)pb.Length;
        Buffer.BlockCopy(pb, 0, req, 1, pb.Length);

        var r = await s.SendFrameAsync(P2Frame.CmdAuthVerify, req, 6000, ct).ConfigureAwait(false);

        // ST_OK = 验证通过；ST_NO_PASS = 设备本来就没设密码（也算可用）
        var ok = r.Status == P2Status.Ok || r.Status == P2Status.NoPassword;
        if (ok)
        {
            s.Password = password;
            s.IsAuthorized = true;
        }
        else
        {
            s.IsAuthorized = false;
        }
        return (ok, r.Status);
    }

    public static async Task<OpResult> InitAsync(DeviceSession s, string name, string? password,
        LowCipher enc, byte chip0, byte chip1, byte[] salt, CancellationToken ct = default)
    {
        var nb = Encoding.UTF8.GetBytes(name);
        var pb = string.IsNullOrEmpty(password) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(password);
        if (nb.Length == 0 || nb.Length > 17 || pb.Length > 32) return OpResult.Fail(P2Status.Param);
        if (salt.Length != 16) return OpResult.Fail(P2Status.Param);

        var req = new byte[4 + 16 + 1 + pb.Length + 1 + nb.Length];
        req[0] = chip0;
        req[1] = chip1;
        req[2] = (byte)enc;
        req[3] = 0;                    // kdf：V2.0 只用 FeatTag 摘要 + 上位机 PBKDF2，这里留 0
        Buffer.BlockCopy(salt, 0, req, 4, 16);

        var o = 20;
        req[o++] = (byte)pb.Length;
        Buffer.BlockCopy(pb, 0, req, o, pb.Length);
        o += pb.Length;

        req[o++] = (byte)nb.Length;
        Buffer.BlockCopy(nb, 0, req, o, nb.Length);

        var r = await s.SendFrameAsync(P2Frame.CmdInit, req, 30000, ct).ConfigureAwait(false);
        if (!r.Ok) return Fail(r);

        // INIT 成功：设备会保留密码（如果有），并自动进入已授权状态
        s.Salt = salt;
        s.EncAlgo = enc;
        if (!string.IsNullOrEmpty(password))
        {
            s.Password = password;
            s.IsAuthorized = true;
        }
        return OpResult.Success();
    }

    public static async Task<OpResult> FormatAsync(DeviceSession s, CancellationToken ct = default)
    {
        var r = await s.SendFrameAsync(P2Frame.CmdFormat, null, 30000, ct).ConfigureAwait(false);
        return r.Ok ? OpResult.Success() : Fail(r);
    }

    // ---------------------------------------------------------------- 小工具

    private static OpResult Fail(FrameReply r) => OpResult.Fail(r.Status, "");

    private static ushort U16(byte[] b, int off) =>
        (ushort)(b[off] | (b[off + 1] << 8));

    private static long U32(byte[] b, int off) =>
        (long)(uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));

    private static void PutU16(byte[] b, int off, ushort v)
    {
        b[off] = (byte)(v & 0xFF);
        b[off + 1] = (byte)(v >> 8);
    }

    private static void PutU32(byte[] b, int off, long v)
    {
        var u = (uint)v;
        b[off] = (byte)u;
        b[off + 1] = (byte)(u >> 8);
        b[off + 2] = (byte)(u >> 16);
        b[off + 3] = (byte)(u >> 24);
    }

    private static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>把 Unix 秒转成本地时间文本（0 显示 "—"）。</summary>
    public static string TimeText(long unixSeconds)
    {
        if (unixSeconds <= 0) return "—";
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }
        catch
        {
            return "—";
        }
    }
}
