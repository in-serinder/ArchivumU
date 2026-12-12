using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ArchivumU_v2.Services;

/// <summary>
/// 本机访问凭证（「简易用户密钥凭证」）。
///
/// 作用：这不是设备密码，而是**打开这个上位机本身**的口令 ——
/// 相当于一个轻量的本机授权，避免别人随手点开你的凭据库。
///
/// 存储：
///   credentials.json  { salt, hash(PBKDF2-SHA256, 120000 轮), created }
///   remember.json     { token, expires }  —— 本机免密登录（默认 30 天）
///
/// 注意：口令本身不保存，只保存派生结果；忘记口令只能删除
/// %AppData%/ArchivumU_v2/credentials.json 重设。
/// </summary>
public sealed class AccessGuard
{
    private const int Iterations = 120_000;
    private static readonly string Dir = ConfigStore.Dir;
    private static readonly string CredPath = Path.Combine(Dir, "credentials.json");
    private static readonly string RememberPath = Path.Combine(Dir, "remember.json");

    private sealed class CredFile
    {
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
        public string Created { get; set; } = "";
    }

    private sealed class RememberFile
    {
        public string Token { get; set; } = "";
        public string Expires { get; set; } = "";
    }

    public bool IsConfigured => File.Exists(CredPath);

    public static int RememberDays { get; set; } = 30;

    public bool Setup(string password, out string error)
    {
        error = "";
        if (password.Length < 6)
        {
            error = "访问口令至少 6 位";
            return false;
        }

        try
        {
            Directory.CreateDirectory(Dir);
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = Derive(password, salt);
            var file = new CredFile
            {
                Salt = Convert.ToBase64String(salt),
                Hash = Convert.ToBase64String(hash),
                Created = DateTime.Now.ToString("s")
            };
            File.WriteAllText(CredPath, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception ex)
        {
            error = "保存失败：" + ex.Message;
            return false;
        }
    }

    public bool Verify(string password, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(CredPath))
            {
                error = "本机尚未设置访问口令";
                return false;
            }
            var file = JsonSerializer.Deserialize<CredFile>(File.ReadAllText(CredPath));
            if (file == null) { error = "凭据文件损坏"; return false; }

            var salt = Convert.FromBase64String(file.Salt);
            var expect = Convert.FromBase64String(file.Hash);
            var actual = Derive(password, salt);
            return CryptographicOperations.FixedTimeEquals(expect, actual);
        }
        catch (Exception ex)
        {
            error = "校验失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>写入「本机免密」令牌（依据已设置的凭据哈希派生，不涉及口令本身）。</summary>
    public void Remember()
    {
        try
        {
            if (!File.Exists(CredPath)) return;
            var creds = JsonSerializer.Deserialize<CredFile>(File.ReadAllText(CredPath));
            if (creds == null || string.IsNullOrEmpty(creds.Hash)) return;

            var file = new RememberFile
            {
                Token = TokenFromHash(creds.Hash),
                Expires = DateTime.Now.AddDays(RememberDays).ToString("s")
            };
            Directory.CreateDirectory(Dir);
            File.WriteAllText(RememberPath, JsonSerializer.Serialize(file));
        }
        catch { /* 免密失败不影响主流程 */ }
    }

    /// <summary>尝试自动解锁（本机免密令牌有效时无需输入口令）。</summary>
    public bool TryAutoUnlock()
    {
        try
        {
            if (!IsConfigured || !File.Exists(RememberPath)) return false;
            var file = JsonSerializer.Deserialize<RememberFile>(File.ReadAllText(RememberPath));
            if (file == null || string.IsNullOrEmpty(file.Token)) return false;
            if (!DateTime.TryParse(file.Expires, out var exp) || exp < DateTime.Now) return false;

            // 令牌里已含口令派生结果，无法反推口令，因此用「令牌自校验」方式：
            // 重新计算 Token(hash) 与文件比对。
            var creds = JsonSerializer.Deserialize<CredFile>(File.ReadAllText(CredPath));
            if (creds == null) return false;
            var expected = TokenFromHash(creds.Hash);
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(file.Token));
        }
        catch
        {
            return false;
        }
    }

    public void ClearRemember()
    {
        try { if (File.Exists(RememberPath)) File.Delete(RememberPath); } catch { }
    }

    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations,
            HashAlgorithmName.SHA256, 32);

    private static string TokenFromHash(string hash)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(Environment.MachineName));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(hash)));
    }
}
