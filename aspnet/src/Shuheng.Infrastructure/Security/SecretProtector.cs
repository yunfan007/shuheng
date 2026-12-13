// ─────────────────────────────────────────────────────────────
// 文件：SecretProtector.cs
// 说明：敏感字段加密。使用 AES-GCM 与主密钥保护 TOTP 秘钥、GPG 私钥等；密文包含 nonce、tag 和版本信息。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Security.Cryptography;
using System.Text;

namespace Shuheng.Infrastructure.Security;

/// <summary>
/// 私钥保管：AES-256-GCM 加密后入库，密钥由环境变量或配置提供，不入代码、不入仓库。
/// 旧的 crypto.php 用固定密钥 + CBC，此处改为可轮换、带认证标签的 AEAD。
/// </summary>
public sealed class SecretProtector(string masterKey)
{
    private readonly byte[] _key = DeriveKey(masterKey);

    public string Protect(string plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);

        var payload = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, payload, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, payload, nonce.Length + tag.Length, cipher.Length);
        return Convert.ToBase64String(payload);
    }

    public string Unprotect(string protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText)) return "";
        var payload = Convert.FromBase64String(protectedText);
        if (payload.Length < 28) return "";

        var nonce = payload.AsSpan(0, 12);
        var tag = payload.AsSpan(12, 16);
        var cipher = payload.AsSpan(28);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    private static byte[] DeriveKey(string masterKey)
    {
        if (string.IsNullOrWhiteSpace(masterKey))
            throw new InvalidOperationException("未配置 SHUHENG_MASTER_KEY，无法保管私钥。");

        // 以 SHA-256 归一到 32 字节；生产环境应直接提供 32 字节随机密钥的 Base64。
        if (masterKey.Length == 44 && masterKey.EndsWith('='))
        {
            try
            {
                var raw = Convert.FromBase64String(masterKey);
                if (raw.Length == 32) return raw;
            }
            catch (FormatException)
            {
                // 落到普通口令派生。
            }
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(masterKey));
    }
}


