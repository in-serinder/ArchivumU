using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using ArchivumU_v2.Models;

namespace ArchivumU_v2.Services;

/// <summary>
/// 业务层 API：把「会话 + 协议」组合成界面直接可用的动作。
///
/// 两条实现路径：
///  * <b>V1</b>（AT 文本）：值走 UTF-8 文本，分隔符有坑，列表一次给全；
///  * <b>V2</b>（P2.0 二进制）：值走原始字节，列表只给结构，按需单条读取。
/// 上层（ViewModel / View）只调本类，不关心是哪条路径。
/// </summary>
public static class DeviceApi
{
    public const int TFast = 3000;
    public const int TNormal = 6000;
    public const int TSlow = 12000;

    // ---------------------------------------------------------------- 读信息

    public static async Task<DeviceInfo?> ReadInfoAsync(DeviceSession s, CancellationToken ct = default)
    {
        DeviceInfo? info;
        if (s.IsBinary)
        {
            info = await BinaryApi.ReadInfoAsync(s, ct).ConfigureAwait(false);
        }
        else
        {
            var raw = await s.SendAsync(s.Protocol.BuildInfo(), TFast, ct).ConfigureAwait(false);
            info = s.Protocol.ParseInfo(raw);
        }

        if (info != null)
        {
            s.Info = info;
            s.EncAlgo = LowCrypto.Parse(info.Encryption);
            if (!info.PasswordEnabled) s.IsAuthorized = true;
        }
        return info;
    }

    public static async Task<CapacityInfo?> ReadCapacityAsync(DeviceSession s, CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.ReadCapacityAsync(s, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildCapacity(), TFast, ct).ConfigureAwait(false);
        return s.Protocol.ParseCapacity(raw);
    }

    /// <summary>读全部分组（含结构，不含每条的值）。</summary>
    public static async Task<List<BlockInfo>> ReadBlocksAsync(DeviceSession s, CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.ReadBlocksAsync(s, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildAllBlocks(), TNormal, ct).ConfigureAwait(false);
        return s.Protocol.ParseBlocks(raw).ToList();
    }

    /// <summary>读一个分组下的凭据列表。</summary>
    public static async Task<List<KeyValueItem>> ReadKeysAsync(DeviceSession s, int blockId,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.ReadKeysAsync(s, blockId, ct).ConfigureAwait(false);

        // V1 没有「按块列键」命令：从全量块列表里挑
        var blocks = await ReadBlocksAsync(s, ct).ConfigureAwait(false);
        return blocks.FirstOrDefault(b => b.Id == blockId)?.Items ?? new List<KeyValueItem>();
    }

    /// <summary>打开分组：返回「上一次打开时间」（Unix 秒）。V1 不支持，返回 null。</summary>
    public static async Task<long?> OpenBlockAsync(DeviceSession s, int blockId,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.OpenBlockAsync(s, blockId, ct).ConfigureAwait(false);
        return null;
    }

    // ---------------------------------------------------------------- 读值

    /// <summary>
    /// 单条凭据值在当前设备/加密方式下的真实上限（UTF-8 字节数）。
    ///
    /// V1 文本协议时代上限只有 64 字节（行协议 + 分隔符转义），这个数字曾写死在
    /// 凭据编辑框里 —— 但 V2 二进制协议的 0x30/0x31 单帧上限是 253 字节负载，
    /// 去掉头部开销后能装 200+ 字节，64 的老限制会把 token 这类长值错误拦掉。
    /// </summary>
    public static int MaxValueBytes(DeviceSession? s, int keyByteLen)
    {
        // V1 文本协议：维持 64 字节（行长度 + 全角替换的旧约束）
        if (s == null || !s.IsBinary) return 64;

        const int frame = P2Frame.MaxPayload;          // 253
        const int vlenMax = 240;                        // 固件 VLEN_MAX
        const int writeHead = 2 + 4 + 1 + 2;            // block+ts+klen+vlen

        if (s.EncAlgo == LowCipher.Aes)
        {
            // 0x31：writeHead + key + nonce12 + tag16 + 密文(=明文长度)
            return Math.Min(frame - writeHead - 12 - 16 - keyByteLen, vlenMax);
        }
        if (s.EncAlgo != LowCipher.None)
        {
            // 信封（RC4/XOR/凯撒）：value = 0x9A + algo + plen + param(≤4) + 密文(=明文)
            const int envelope = 3 + 4;
            return Math.Min(frame - writeHead - keyByteLen - envelope, vlenMax);
        }
        // 明文 0x30
        return Math.Min(frame - writeHead - keyByteLen, vlenMax);
    }

    /// <summary>凭据名的字节上限：V2 固件 KLEN_MAX=32，V1 只有 16。</summary>
    public static int MaxKeyBytes(DeviceSession? s) =>
        (s == null || !s.IsBinary) ? 16 : 32;

    /// <summary>读取单条凭据的**原始字节**（不解密）。克隆时用它保证字节级一致。</summary>
    public static async Task<byte[]?> ReadRawAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
        {
            var rec = await BinaryApi.ReadRecordAsync(s, blockId, key, ct).ConfigureAwait(false);
            return rec?.Data;
        }

        var text = await ReadTextAsync(s, blockId, key, ct).ConfigureAwait(false);
        return text == null ? null : Encoding.UTF8.GetBytes(text);
    }

    /// <summary>读整条记录（含 nonce/tag），克隆加密记录时必须用它。</summary>
    public static async Task<ValueRecord?> ReadRecordAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.ReadRecordAsync(s, blockId, key, ct).ConfigureAwait(false);

        var text = await ReadTextAsync(s, blockId, key, ct).ConfigureAwait(false);
        return text == null ? null : new ValueRecord(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>读取单条凭据的文本值（V2 下自动解密）。</summary>
    public static async Task<string?> ReadTextAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
        {
            var rec = await BinaryApi.ReadRecordAsync(s, blockId, key, ct).ConfigureAwait(false);
            if (rec == null) return null;

            // AES-GCM：密文就是 value 本身，密钥/nonce/tag 一验签就知道对不对
            if (s.EncAlgo == LowCipher.Aes)
            {
                if (!rec.Encrypted) return Encoding.UTF8.GetString(rec.Data);
                var plainGcm = LowCrypto.OpenGcm(rec.Data, rec.Nonce, rec.Tag, s.Password, s.Salt);
                return plainGcm == null ? null : Encoding.UTF8.GetString(plainGcm);
            }

            if (!rec.Encrypted && !LowCrypto.IsSealed(rec.Data))
                return Encoding.UTF8.GetString(rec.Data);

            // 低级加密：信封自描述，密码 + 设备盐解
            var plain = LowCrypto.Open(rec.Data, s.Password, s.Salt);
            return plain == null ? null : Encoding.UTF8.GetString(plain);
        }

        var raw = await s.SendAsync(s.Protocol.BuildReadKey(blockId, key), TFast, ct).ConfigureAwait(false);
        if (Protocol.PickLine(raw, "ERR+") != null) return null;
        return s.Protocol.ParseValue(raw);
    }

    /// <summary>兼容旧名：等同于 <see cref="ReadTextAsync"/>。</summary>
    public static Task<string?> ReadValueAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default) => ReadTextAsync(s, blockId, key, ct);

    // ---------------------------------------------------------------- 写值

    /// <summary>写入一条凭据（文本）。V2 + 启用加密时自动封装成密文。</summary>
    public static async Task<OpResult> WriteAsync(DeviceSession s, int blockId, string key, string value,
        CancellationToken ct = default)
    {
        var plain = Encoding.UTF8.GetBytes(value ?? "");

        if (s.IsBinary)
        {
            if (s.EncAlgo == LowCipher.Aes)
            {
                if (string.IsNullOrEmpty(s.Password))
                    return OpResult.Fail(P2Status.NotAuthorized);
                var (nonce, tag, cipher) = LowCrypto.SealGcm(plain, s.Password, s.Salt);
                return await BinaryApi.WriteEncAsync(s, blockId, key, nonce, tag, cipher, ct)
                                        .ConfigureAwait(false);
            }

            byte[] payload;
            if (s.EncAlgo != LowCipher.None)
            {
                if (string.IsNullOrEmpty(s.Password))
                    return OpResult.Fail(P2Status.NotAuthorized);
                payload = LowCrypto.Seal(s.EncAlgo, plain, s.Password, s.Salt);
            }
            else
            {
                payload = plain;
            }
            return await BinaryApi.WriteAsync(s, blockId, key, payload, ct).ConfigureAwait(false);
        }

        var raw = await s.SendAsync(s.Protocol.BuildWrite(blockId, key, value ?? ""), TSlow, ct)
                           .ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    /// <summary>更新一条凭据（V2 里 WRITE 本身就是覆盖语义）。</summary>
    public static Task<OpResult> UpdateAsync(DeviceSession s, int blockId, string key, string value,
        CancellationToken ct = default) => WriteAsync(s, blockId, key, value, ct);

    /// <summary>按原始字节写入（不解密、不加密），克隆用。</summary>
    public static async Task<OpResult> WriteRawAsync(DeviceSession s, int blockId, string key,
        byte[] value, CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.WriteAsync(s, blockId, key, value, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildWriteRaw(blockId, key, value), TSlow, ct)
                           .ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    // ---------------------------------------------------------------- 分组操作

    public static async Task<(OpResult Result, int? BlockId)> CreateBlockAsync(DeviceSession s,
        string name, int size = 16, CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.CreateBlockAsync(s, name, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildCreateBlock(name, size), TSlow, ct).ConfigureAwait(false);
        var err = Protocol.PickLine(raw, "ERR+");
        if (err != null)
        {
            var code = int.TryParse(err.Split('+')[1], out var c) ? c : 5;
            return (OpResult.Fail(code, raw), null);
        }
        return (OpResult.Success(raw), s.Protocol.ParseCreatedBlockId(raw));
    }

    public static async Task<OpResult> RenameBlockAsync(DeviceSession s, int blockId, string newName,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.RenameBlockAsync(s, blockId, newName, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildRenameBlock(blockId, newName), TNormal, ct)
                           .ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    public static async Task<OpResult> DeleteBlockAsync(DeviceSession s, int blockId,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.DeleteBlockAsync(s, blockId, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildDeleteBlock(blockId), TNormal, ct).ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    public static async Task<OpResult> DeleteKeyAsync(DeviceSession s, int blockId, string key,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.DeleteKeyAsync(s, blockId, key, ct).ConfigureAwait(false);

        var raw = await s.SendAsync(s.Protocol.BuildDeleteKey(blockId, key), TNormal, ct)
                           .ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    // ---------------------------------------------------------------- 鉴权 / 维护

    public static async Task<OpResult> VerifyPasswordAsync(DeviceSession s, string password,
        CancellationToken ct = default)
    {
        if (s.IsBinary)
        {
            var (ok, status) = await BinaryApi.VerifyPasswordAsync(s, password, ct).ConfigureAwait(false);
            return ok ? OpResult.Success() : OpResult.Fail(status == P2Status.Fail ? P2Status.NotAuthorized : status);
        }

        var raw = await s.SendAsync(s.Protocol.BuildVerifyPassword(password), TNormal, ct)
                           .ConfigureAwait(false);
        var (authOk, code) = s.Protocol.ParseAuth(raw);
        s.IsAuthorized = authOk;
        if (authOk) s.Password = password;
        return authOk ? OpResult.Success(raw) : OpResult.Fail(code == 1 ? 3 : code, raw);
    }

    /// <summary>初始化设备（会清空两片存储）。</summary>
    public static async Task<OpResult> InitDeviceAsync(DeviceSession s, string name, string? password,
        LowCipher algorithm, byte chip0, byte chip1, CancellationToken ct = default)
    {
        if (s.IsBinary)
        {
            // 盐每次初始化都重新生成：同一密码在两台设备上派生出不同密钥。
            var salt = RandomNumberGenerator.GetBytes(16);
            return await BinaryApi.InitAsync(s, name, password, algorithm, chip0, chip1, salt, ct)
                                  .ConfigureAwait(false);
        }

        var raw = await s.SendAsync(
            s.Protocol.BuildInit(name, password, (int)algorithm, chip0), 30000, ct).ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    public static async Task<OpResult> FormatAsync(DeviceSession s, CancellationToken ct = default)
    {
        if (s.IsBinary)
            return await BinaryApi.FormatAsync(s, ct).ConfigureAwait(false);

        var raw = await s.SendAsync("AT+FORMAT+DEV", 20000, ct).ConfigureAwait(false);
        return s.Protocol.ParseResult(raw);
    }

    /// <summary>时间戳格式化（供界面/日志用）。</summary>
    public static string TimeText(long unixSeconds) => BinaryApi.TimeText(unixSeconds);
}
