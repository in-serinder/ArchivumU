using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace ArchivumU_v2.Services;

/// <summary>备份文件里的一条凭据（**明文**，加密由文件级加密负责）。</summary>
public sealed class BackupKey
{
    public string Key { get; set; } = "";
    /// <summary>UTF-8 明文的 Base64（备份文件是字节级保真，不是设备里的密文）。</summary>
    public string ValueB64 { get; set; } = "";
    /// <summary>源设备上的修改时间（Unix 秒，仅作参考展示）。</summary>
    public long MTime { get; set; }
    /// <summary>源设备上是否为加密记录（恢复到新设备时按目标设备自己的算法重新加密）。</summary>
    public bool Encrypted { get; set; }
}

/// <summary>备份文件里的一个分组（含块参数）。</summary>
public sealed class BackupBlock
{
    public string Name { get; set; } = "";
    public long CTime { get; set; }
    public long MTime { get; set; }
    public List<BackupKey> Keys { get; set; } = new();
}

/// <summary>.archups 的 JSON 结构（未加密态）。</summary>
public sealed class BackupFile
{
    public const string FileMagic = "ARCHUPS";

    public string Magic { get; set; } = FileMagic;
    public int Version { get; set; } = 1;
    public long CreatedAt { get; set; }
    public string DeviceName { get; set; } = "";
    public string Firmware { get; set; } = "";
    public int BlockCount { get; set; }
    public int KeyCount { get; set; }
    public List<BackupBlock> Blocks { get; set; } = new();
}

/// <summary>加密备份文件的信封（文件以 ARCHE1 开头）。</summary>
public sealed class BackupEnvelope
{
    public const string EnvMagic = "ARCHE1";
    public string Magic { get; set; } = EnvMagic;
    public int Version { get; set; } = 1;
    /// <summary>PBKDF2 盐（Base64）。</summary>
    public string SaltB64 { get; set; } = "";
    /// <summary>AES-GCM nonce（Base64，12B）。</summary>
    public string NonceB64 { get; set; } = "";
    /// <summary>AES-GCM tag（Base64，16B）。</summary>
    public string TagB64 { get; set; } = "";
    /// <summary>密文 = BackupFile JSON 的 UTF-8 字节（Base64）。</summary>
    public string PayloadB64 { get; set; } = "";
    /// <summary>创建时间 / 设备名 / 条数（明文展示用，不泄密内容）。</summary>
    public long CreatedAt { get; set; }
    public string DeviceName { get; set; } = "";
    public int BlockCount { get; set; }
    public int KeyCount { get; set; }
}

/// <summary>
/// 设备备份（.archups）的导出与恢复。
///
/// 设计要点：
///  * 备份内容是**解密后的明文**（按字节保真），恢复到目标设备时按目标设备自己的算法/盐重新加密——
///    和克隆同一逻辑，否则换设备后密文解不开；
///  * 文件级加密是**可选**的：AES-256-GCM + PBKDF2(SHA256, 12 万轮)，密码错了直接验签失败，
///    不会解出乱码；
///  * 文件头区分两种格式：`ARCHUPS`（明文 JSON）/ `ARCHE1`（加密信封），都能被识别。
/// </summary>
public static class BackupService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private const int Pbkdf2Rounds = 120_000;

    public sealed class ExportResult
    {
        public bool Ok { get; init; }
        public string Message { get; init; } = "";
        public int Blocks { get; init; }
        public int Keys { get; init; }
    }

    // ------------------------------------------------------------ 采集

    /// <summary>从设备抓取全部分组与凭据（解密成明文）。任一条解不开即失败并报出键名。</summary>
    public static async Task<BackupFile?> CollectAsync(DeviceSession s, CancellationToken ct = default)
    {
        if (!s.IsBinary) throw new InvalidOperationException("备份需要二进制协议固件（V2）");
        if (!s.IsAuthorized) throw new InvalidOperationException("设备未解锁");

        var blocks = await BinaryApi.ReadBlocksAsync(s, ct).ConfigureAwait(false);
        var file = new BackupFile
        {
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            DeviceName = s.Info?.Name ?? "",
            Firmware = s.Info?.Firmware ?? "",
        };

        foreach (var b in blocks)
        {
            var bb = new BackupBlock { Name = b.Name, CTime = b.CTime, MTime = b.MTime };
            var keys = await DeviceApi.ReadKeysAsync(s, b.Id, ct).ConfigureAwait(false);
            foreach (var kv in keys)
            {
                var text = await DeviceApi.ReadTextAsync(s, b.Id, kv.Key, ct).ConfigureAwait(false);
                if (text == null)
                    throw new InvalidOperationException($"凭据 «{b.Name}/{kv.Key}» 无法解密（密码不对或记录损坏），备份已中止");
                bb.Keys.Add(new BackupKey
                {
                    Key = kv.Key,
                    ValueB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
                    MTime = kv.MTime,
                    Encrypted = kv.Encrypted,
                });
            }
            file.Blocks.Add(bb);
        }

        file.BlockCount = file.Blocks.Count;
        file.KeyCount = file.Blocks.Sum(x => x.Keys.Count);
        return file;
    }

    // ------------------------------------------------------------ 写文件

    public static void WritePlain(string path, BackupFile file)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(file, JsonOpts), new UTF8Encoding(false));
    }

    public static void WriteEncrypted(string path, BackupFile file, string password)
    {
        var payload = JsonSerializer.Serialize(file, JsonOpts);
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = DeriveKey(password, salt);

        var plain = Encoding.UTF8.GetBytes(payload);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(key, 16))
            gcm.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(Path.GetFileName(path)));

        var env = new BackupEnvelope
        {
            SaltB64 = Convert.ToBase64String(salt),
            NonceB64 = Convert.ToBase64String(nonce),
            TagB64 = Convert.ToBase64String(tag),
            PayloadB64 = Convert.ToBase64String(cipher),
            CreatedAt = file.CreatedAt,
            DeviceName = file.DeviceName,
            BlockCount = file.BlockCount,
            KeyCount = file.KeyCount,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(env, JsonOpts), new UTF8Encoding(false));
    }

    // ------------------------------------------------------------ 读文件

    public static bool LooksEncrypted(string path)
    {
        var head = File.ReadAllText(path).AsSpan();
        return head.StartsWith(BackupEnvelope.EnvMagic);
    }

    public static BackupFile? ReadPlain(string path)
    {
        var text = File.ReadAllText(path);
        return JsonSerializer.Deserialize<BackupFile>(text, JsonOpts);
    }

    public static BackupFile? ReadEncrypted(string path, string password, out string error)
    {
        error = "";
        try
        {
            var env = JsonSerializer.Deserialize<BackupEnvelope>(File.ReadAllText(path), JsonOpts);
            if (env == null || env.SaltB64.Length == 0) { error = "备份文件格式不正确"; return null; }

            var key = DeriveKey(password, Convert.FromBase64String(env.SaltB64));
            var nonce = Convert.FromBase64String(env.NonceB64);
            var tag = Convert.FromBase64String(env.TagB64);
            var cipher = Convert.FromBase64String(env.PayloadB64);
            var plain = new byte[cipher.Length];

            try
            {
                using var gcm = new AesGcm(key, 16);
                gcm.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            }
            catch (CryptographicException)
            {
                error = "备份文件密码错误（或文件被改动）";
                return null;
            }

            return JsonSerializer.Deserialize<BackupFile>(Encoding.UTF8.GetString(plain), JsonOpts);
        }
        catch (Exception ex)
        {
            error = "读取备份失败：" + ex.Message;
            return null;
        }
    }

    private static byte[] DeriveKey(string password, byte[] salt)
    {
        using var kdf = new Rfc2898DeriveBytes(password, salt, Pbkdf2Rounds, HashAlgorithmName.SHA256);
        return kdf.GetBytes(32);
    }

    // ------------------------------------------------------------ 恢复

    public sealed class RestoreResult
    {
        public bool Ok { get; init; }
        public string Message { get; init; } = "";
        public int BlocksCreated { get; init; }
        public int BlocksReused { get; init; }
        public int KeysWritten { get; init; }
        public int Failed { get; init; }
    }

    /// <summary>
    /// 把备份恢复到设备：按名字找分组（没有就建），凭据按目标设备的算法/盐重新加密写入。
    /// 已存在的键会被**覆盖**（备份语义 = 让设备与备份一致）。
    /// </summary>
    public static async Task<RestoreResult> RestoreAsync(DeviceSession s, BackupFile file,
        CancellationToken ct = default)
    {
        if (!s.IsAuthorized) throw new InvalidOperationException("设备未解锁");

        int created = 0, reused = 0, written = 0, failed = 0;

        foreach (var b in file.Blocks)
        {
            var existing = (await BinaryApi.ReadBlocksAsync(s, ct).ConfigureAwait(false))
                .FirstOrDefault(x => string.Equals(x.Name, b.Name, StringComparison.Ordinal));
            int blockId;
            if (existing != null) { blockId = existing.Id; reused++; }
            else
            {
                var (cr, id) = await DeviceApi.CreateBlockAsync(s, b.Name, ct: ct).ConfigureAwait(false);
                if (!cr.Ok || id == null) { failed += b.Keys.Count; continue; }
                blockId = id.Value;
                created++;
            }

            foreach (var k in b.Keys)
            {
                ct.ThrowIfCancellationRequested();
                var text = Encoding.UTF8.GetString(Convert.FromBase64String(k.ValueB64));
                var wr = await DeviceApi.WriteAsync(s, blockId, k.Key, text, ct).ConfigureAwait(false);
                if (wr.Ok) written++; else failed++;
            }
        }

        var msg = $"新建分组 {created}，复用 {reused}，写入凭据 {written}";
        if (failed > 0) msg += $"，失败 {failed}";

        return new RestoreResult
        {
            Ok = failed == 0,
            Message = msg,
            BlocksCreated = created,
            BlocksReused = reused,
            KeysWritten = written,
            Failed = failed,
        };
    }
}
