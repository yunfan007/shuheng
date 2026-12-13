// ─────────────────────────────────────────────────────────────
// 文件：PasswordHasher.cs
// 说明：口令哈希。使用 Argon2id，带随机盐和参数版本；验证时解析存储格式，兼容后续参数升级。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Shuheng.Infrastructure.Security;

/// <summary>
/// 口令散列：Argon2id，参数随散列一并存于 PHC 字符串，便于日后调参而不影响旧口令。
/// 每个会员独立随机盐（16 字节）。
/// </summary>
public sealed class PasswordHasher
{
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int MemoryKb = 65536;
    private const int Iterations = 3;
    private const int Parallelism = 2;

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Derive(password, salt, MemoryKb, Iterations, Parallelism);
        return $"$argon2id$v=19$m={MemoryKb},t={Iterations},p={Parallelism}$" +
               $"{Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return false;

        // 兼容旧系统 password_hash() 产生的 bcrypt（$2y$），便于一次性迁移登录。
        if (stored.StartsWith("$2y$", StringComparison.Ordinal) ||
            stored.StartsWith("$2a$", StringComparison.Ordinal) ||
            stored.StartsWith("$2b$", StringComparison.Ordinal))
        {
            // 旧库口令为 PHP password_hash() 产生的 bcrypt；校验通过后由调用方改写为 Argon2id。
            try
            {
                return BCrypt.Net.BCrypt.Verify(password, stored);
            }
            catch (BCrypt.Net.SaltParseException)
            {
                return false;
            }
        }

        var parts = stored.Split('$', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5 || parts[0] != "argon2id") return false;

        var parameters = parts[2].Split(',');
        var memory = MemoryKb;
        var iterations = Iterations;
        var parallelism = Parallelism;
        foreach (var parameter in parameters)
        {
            var kv = parameter.Split('=');
            if (kv.Length != 2) continue;
            if (kv[0] == "m") memory = int.Parse(kv[1]);
            if (kv[0] == "t") iterations = int.Parse(kv[1]);
            if (kv[0] == "p") parallelism = int.Parse(kv[1]);
        }

        var salt = Convert.FromBase64String(parts[3]);
        var expected = Convert.FromBase64String(parts[4]);
        var actual = Derive(password, salt, memory, iterations, parallelism);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public bool NeedsRehash(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ||
        !stored.StartsWith($"$argon2id$v=19$m={MemoryKb},t={Iterations},p={Parallelism}$", StringComparison.Ordinal);

    private static byte[] Derive(string password, byte[] salt, int memoryKb, int iterations, int parallelism)
    {
        using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKb,
            Iterations = iterations,
            DegreeOfParallelism = parallelism
        };
        return argon2.GetBytes(HashSize);
    }
}

/// <summary>TOTP（RFC 6238）：SHA1、30 秒、6 位。秘钥以 Base32 保存。</summary>
public static class Totp
{
    private const int Step = 30;
    private const int Digits = 6;

    public static string CreateSecret(int bytes = 20) => Base32.Encode(RandomNumberGenerator.GetBytes(bytes));

    public static string Compute(string base32Secret, DateTime utcNow)
    {
        var key = Base32.Decode(base32Secret);
        var counter = (long)(utcNow - DateTime.UnixEpoch).TotalSeconds / Step;
        Span<byte> text = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(text, counter);
        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(text.ToArray());
        var offset = hash[^1] & 0x0F;
        var code = ((hash[offset] & 0x7F) << 24)
                   | (hash[offset + 1] << 16)
                   | (hash[offset + 2] << 8)
                   | hash[offset + 3];
        return (code % (int)Math.Pow(10, Digits)).ToString(new string('0', Digits));
    }

    /// <summary>允许前后各一个时间窗，容忍时钟漂移。</summary>
    public static bool Verify(string base32Secret, string code, DateTime utcNow, int window = 1)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var normalized = code.Trim().Replace(" ", "");
        for (var offset = -window; offset <= window; offset++)
        {
            if (Compute(base32Secret, utcNow.AddSeconds(offset * Step)) == normalized) return true;
        }
        return false;
    }

    public static string BuildOtpauthUrl(string issuer, string account, string base32Secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}" +
        $"?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={Step}";
}

internal static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bitsLeft = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bitsLeft - 5)) & 31]);
                bitsLeft -= 5;
            }
        }
        if (bitsLeft > 0) sb.Append(Alphabet[(buffer << (5 - bitsLeft)) & 31]);
        return sb.ToString();
    }

    public static byte[] Decode(string input)
    {
        var value = input.Trim().TrimEnd('=').ToUpperInvariant();
        var bytes = new List<byte>(value.Length * 5 / 8);
        int buffer = 0, bitsLeft = 0;
        foreach (var c in value)
        {
            var index = Alphabet.IndexOf(c);
            if (index < 0) continue;
            buffer = (buffer << 5) | index;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bytes.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }
        return bytes.ToArray();
    }
}


