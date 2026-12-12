using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace ArchivumU_v2.Services;

/// <summary>
/// 设备级加密算法标签（与固件 <c>enc</c> 字段一致）。
///
/// 设计前提：**下位机不做任何加密运算**，只把密文当作普通值存起来。
/// 因此这里的三套算法都是"自描述信封"：密文自己带着算法号与参数，
/// 上位机读回来时不需要设备提供 IV/TAG，也不需要 <c>KV_WRITE_ENC</c> 命令。
/// </summary>
public enum LowCipher : byte
{
    None = 0,
    Caesar = 1,
    Xor = 2,
    Rc4 = 3,
    Aes = 4,      // AES-256-GCM：nonce/tag 存在记录头里（P2.2 起固件会回传）
}

/// <summary>
/// 低级加密（凯撒 / XOR / RC4）。
///
/// 先说明清楚它的强度：**这不是"安全加密"**。
///  * 密钥来源于设备密码，口令熵低时离线爆破很容易；
///  * 没有完整性校验（改一个字节不会报警，只会解出乱码）；
///  * 目的只是"防随手窥探 / 防串口助手直接读明文"。
///
/// 信封格式（存进设备的 value 就是这段字节）：
/// <code>
///   0        1      2          3..3+plen      3+plen..
///   0x9A    algo   param_len   param[]        cipher[]
/// </code>
/// 字符串值先按 UTF-8 转字节再加密；读回时若首字节不是 0x9A 就当作明文（兼容未加密的老数据）。
/// </summary>
public static class LowCrypto
{
    private const byte Magic = 0x9A;
    private const int MaxParam = 4;

    public static bool IsSealed(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == Magic &&
        data[1] is >= (byte)LowCipher.Caesar and <= (byte)LowCipher.Rc4 &&
        data[2] is >= 1 and <= MaxParam &&
        data.Length >= 3 + data[2] + 1;

    /// <summary>加密一段明文字节，返回可存入设备的信封。</summary>
    /// <exception cref="ArgumentException">算法不受支持或密钥为空。</exception>
    public static byte[] Seal(LowCipher algo, ReadOnlySpan<byte> plain, string? password, byte[]? salt)
    {
        if (algo == LowCipher.None) return plain.ToArray();
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("未提供设备密码，无法加密", nameof(password));

        byte[] param;
        byte[] cipher;

        switch (algo)
        {
            case LowCipher.Caesar:
                // param = [shift, check]：
                //   shift 是字节位移量；
                //   check 是密码校验字节（SHA-256 派生），用来拒绝错误密码。
                // 凯撒本身没有认证能力，没有 check 的话「任何密码都能解出乱码」，
                // 界面上就无法区分「密码错了」和「数据损坏」。
                param = new[] { DeriveShift(password, salt), DeriveCheck(password, salt) };
                cipher = Caesar(plain, param[0], encrypt: true);
                break;

            case LowCipher.Xor:
                param = RandomNonce();
                cipher = Xor(plain, Keystream(password, salt, param, "xor"));
                break;

            case LowCipher.Rc4:
                param = RandomNonce();
                cipher = Rc4(plain, Rc4Key(password, salt, param));
                break;

            default:
                throw new ArgumentException("该算法尚未实现（AES 需要 IV/TAG，由后续版本提供）", nameof(algo));
        }

        var outp = new byte[3 + param.Length + cipher.Length];
        outp[0] = Magic;
        outp[1] = (byte)algo;
        outp[2] = (byte)param.Length;
        param.CopyTo(outp, 3);
        cipher.CopyTo(outp, 3 + param.Length);
        return outp;
    }

    /// <summary>解信封；不是信封、或密码不对时返回 null。</summary>
    public static byte[]? Open(ReadOnlySpan<byte> stored, string? password, byte[]? salt)
    {
        if (!IsSealed(stored)) return null;
        if (string.IsNullOrEmpty(password)) return null;

        var algo = (LowCipher)stored[1];
        var plen = stored[2];
        var param = stored.Slice(3, plen).ToArray();
        var cipher = stored[(3 + plen)..].ToArray();

        if (algo == LowCipher.Caesar)
        {
            // 先验密码：check 不匹配就不解，避免把乱码当成明文返回
            if (param.Length < 2 || param[1] != DeriveCheck(password, salt)) return null;
            return Caesar(cipher, param[0], encrypt: false);
        }

        return algo switch
        {
            LowCipher.Xor => Xor(cipher, Keystream(password, salt, param, "xor")),
            LowCipher.Rc4 => Rc4(cipher, Rc4Key(password, salt, param)),
            _ => null,
        };
    }

    /// <summary>把加密信封解成字符串；不是信封则按 UTF-8 原样返回（未解密失败也返回 null）。</summary>
    public static string? OpenText(ReadOnlySpan<byte> stored, string? password, byte[]? salt)
    {
        if (!IsSealed(stored)) return Encoding.UTF8.GetString(stored);
        var plain = Open(stored, password, salt);
        return plain == null ? null : Encoding.UTF8.GetString(plain);
    }

    // ---------------------------------------------------------------- AES-GCM

    /// <summary>
    /// AES-256-GCM 加密。**与上面三套不同，这里不产生信封**：
    /// nonce/tag 走记录头的专用字段（0x31 KV_WRITE_ENC），密文就是 value 本身。
    /// 好处是 tag 由固件原样保存、读回时能真正验签；
    /// 代价是要求固件 ≥ P2.2（0x32 会在首包末尾带回 nonce/tag）。
    /// </summary>
    public static (byte[] Nonce, byte[] Tag, byte[] Cipher) SealGcm(
        ReadOnlySpan<byte> plain, string? password, byte[]? salt)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("未提供设备密码，无法加密", nameof(password));

        var key = GcmKey(password, salt);
        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);

        var cipher = new byte[plain.Length];
        var tag = new byte[16];

        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, plain, cipher, tag, salt);   // 盐做 AAD：换片/换盐就解不开
        return (nonce, tag, cipher);
    }

    /// <summary>解密并验签。密码错、盐不对、数据被改，都返回 null（不会返回乱码）。</summary>
    public static byte[]? OpenGcm(ReadOnlySpan<byte> cipher, byte[]? nonce, byte[]? tag,
        string? password, byte[]? salt)
    {
        if (string.IsNullOrEmpty(password)) return null;
        if (nonce == null || nonce.Length != 12 || tag == null || tag.Length != 16) return null;

        try
        {
            var key = GcmKey(password, salt);
            var plain = new byte[cipher.Length];
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, cipher, tag, plain, salt);
            return plain;
        }
        catch (CryptographicException)
        {
            return null;      // 验签失败 = 密码错或数据被改过
        }
    }

    private static byte[] GcmKey(string password, byte[]? salt) =>
        Sha256(Encoding.UTF8.GetBytes("aes-gcm|" + password + "|"), salt ?? Array.Empty<byte>());

    // ---------------------------------------------------------------- 算法

    private static byte[] Caesar(ReadOnlySpan<byte> input, byte shift, bool encrypt)
    {
        var outp = new byte[input.Length];
        var delta = encrypt ? shift : (byte)(256 - shift);
        for (var i = 0; i < input.Length; i++)
            outp[i] = (byte)(input[i] + delta);
        return outp;
    }

    /// <summary>SHA256 计数器模式生成与明文等长的密钥流，再做 XOR。</summary>
    private static byte[] Xor(ReadOnlySpan<byte> input, byte[] seed)
    {
        var outp = new byte[input.Length];
        var block = new byte[32 + 4];
        Buffer.BlockCopy(seed, 0, block, 0, 32);

        var pos = 0;
        var counter = 0;
        while (pos < input.Length)
        {
            block[32] = (byte)counter;
            block[33] = (byte)(counter >> 8);
            block[34] = (byte)(counter >> 16);
            block[35] = (byte)(counter >> 24);

            var ks = SHA256.HashData(block);
            var take = Math.Min(ks.Length, input.Length - pos);
            for (var i = 0; i < take; i++)
                outp[pos + i] = (byte)(input[pos + i] ^ ks[i]);

            pos += take;
            counter++;
        }
        return outp;
    }

    /// <summary>标准 RC4（KSA + PRGA）。密钥取 16 字节。</summary>
    private static byte[] Rc4(ReadOnlySpan<byte> input, byte[] key)
    {
        var s = new byte[256];
        for (var i = 0; i < 256; i++) s[i] = (byte)i;

        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        var outp = new byte[input.Length];
        var a = 0;
        j = 0;
        for (var n = 0; n < input.Length; n++)
        {
            a = (a + 1) & 0xFF;
            j = (j + s[a]) & 0xFF;
            (s[a], s[j]) = (s[j], s[a]);
            outp[n] = (byte)(input[n] ^ s[(s[a] + s[j]) & 0xFF]);
        }
        return outp;
    }

    // ---------------------------------------------------------------- 密钥派生

    private static byte[] RandomNonce()
    {
        var nonce = new byte[4];
        RandomNumberGenerator.Fill(nonce);
        return nonce;
    }

    private static byte[] Sha256(params byte[][] parts)
    {
        var total = 0;
        foreach (var p in parts) total += p.Length;

        var buf = new byte[total];
        var off = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, buf, off, p.Length);
            off += p.Length;
        }
        return SHA256.HashData(buf);
    }

    /// <summary>XOR 的密钥流种子。</summary>
    private static byte[] Keystream(string password, byte[]? salt, byte[] nonce, string tag) =>
        Sha256(Encoding.UTF8.GetBytes(tag + "|" + password + "|"),
               salt ?? Array.Empty<byte>(),
               nonce);

    /// <summary>RC4 的 16 字节会话密钥（含 nonce，所以相同明文每次密文不同）。</summary>
    private static byte[] Rc4Key(string password, byte[]? salt, byte[] nonce)
    {
        var full = Sha256(Encoding.UTF8.GetBytes("rc4|" + password + "|"),
                          salt ?? Array.Empty<byte>(),
                          nonce);
        var key = new byte[16];
        Buffer.BlockCopy(full, 0, key, 0, 16);
        return key;
    }

    private static byte DeriveCheck(string password, byte[]? salt)
    {
        var h = Sha256(Encoding.UTF8.GetBytes("caesar-check|" + password + "|"),
                       salt ?? Array.Empty<byte>());
        return h[0];
    }

    private static byte DeriveShift(string password, byte[]? salt)
    {
        var h = Sha256(Encoding.UTF8.GetBytes("caesar|" + password + "|"),
                       salt ?? Array.Empty<byte>());
        // 1..255，保证位移不为 0（否则等于没加密）
        return (byte)(1 + (h[0] % 255));
    }

    /// <summary>把算法号转成固件 <c>enc</c> 字段用的显示名。</summary>
    public static string Name(LowCipher algo) => algo switch
    {
        LowCipher.Caesar => "CESAR",
        LowCipher.Xor => "XOR",
        LowCipher.Rc4 => "RC4",
        LowCipher.Aes => "AES",
        _ => "NON",
    };

    /// <summary>从固件回读的字符串解析算法号。</summary>
    public static LowCipher Parse(string? name) => name?.ToUpperInvariant() switch
    {
        "CESAR" or "CAESAR" => LowCipher.Caesar,
        "XOR" => LowCipher.Xor,
        "RC4" => LowCipher.Rc4,
        "AES" => LowCipher.Aes,
        _ => LowCipher.None,
    };

    public static LowCipher FromCode(byte code) => code switch
    {
        1 => LowCipher.Caesar,
        2 => LowCipher.Xor,
        3 => LowCipher.Rc4,
        4 => LowCipher.Aes,
        _ => LowCipher.None,
    };

    /// <summary>解密结果诊断：用于界面提示"密文存在但密码不对"。</summary>
    public static bool TryOpen(ReadOnlySpan<byte> stored, string? password, byte[]? salt,
        out string text)
    {
        text = "";
        if (!IsSealed(stored))
        {
            text = Encoding.UTF8.GetString(stored);
            return true;
        }
        var plain = Open(stored, password, salt);
        if (plain == null) return false;
        text = Encoding.UTF8.GetString(plain);
        return true;
    }

    /// <summary>列出界面可选的算法。AES-GCM 需要固件 ≥ P2.2（记录头回传 nonce/tag）。</summary>
    public static IReadOnlyList<(LowCipher Algo, string Title, string Hint)> Selectable { get; } = new[]
    {
        (LowCipher.None, "不加密", "明文存储，串口助手可直接读取"),
        (LowCipher.Caesar, "凯撒位移", "字节级位移；强度最低，仅防随手窥探"),
        (LowCipher.Xor, "XOR 流", "SHA-256 密钥流异或；强度低"),
        (LowCipher.Rc4, "RC4", "标准 RC4；三者中相对最好，但仍非强加密"),
        (LowCipher.Aes, "AES-256-GCM", "标准 AEAD：机密 + 完整性校验，密码错/数据被改会报错（需固件 2.2+）"),
    };
}
