// ─────────────────────────────────────────────────────────────
// 文件：OpenPgpService.cs
// 说明：OpenPGP 封装。生成/解析密钥、计算指纹、签名与验签；控制器只通过本服务处理 armored 文本，避免直接依赖底层库细节。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Text;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace Shuheng.Infrastructure.Security;

public sealed record PgpKeyInfo(
    string Fingerprint,
    long KeyId,
    string Algorithm,
    int BitStrength,
    DateTime? ValidUntil,
    bool IsEncryptionKey);

public sealed record PgpVerifyResult(bool Ok, string Error, long? SignerKeyId = null);
public sealed record PgpSignResult(bool Ok, string Signature, string Error);

/// <summary>
/// OpenPGP 支持：解析公钥（armored 或二进制）、读取指纹、校验分离签名。
/// 用于会员密钥登记与「质询—签名」身份核验，替代旧 crypto.php 中自写的包解析与 gpg 命令行调用。
/// </summary>
public sealed class OpenPgpService
{
    public bool TryReadPublicKey(string? armored, out PgpKeyInfo? info, out string error)
    {
        info = null;
        error = "";

        if (string.IsNullOrWhiteSpace(armored))
        {
            error = "公钥内容为空。";
            return false;
        }

        try
        {
            using var stream = PgpUtilities.GetDecoderStream(ToStream(armored));
            var bundle = new PgpPublicKeyRingBundle(stream);
            foreach (var ring in bundle.GetKeyRings())
            {
                foreach (PgpPublicKey key in ring.GetPublicKeys())
                {
                    if (key.IsEncryptionKey) continue;
                    info = ToInfo(key);
                    return true;
                }
            }

            foreach (var ring in bundle.GetKeyRings())
            {
                foreach (PgpPublicKey key in ring.GetPublicKeys())
                {
                    info = ToInfo(key);
                    return true;
                }
            }

            error = "未在公钥中读到可用之主密钥。";
            return false;
        }
        catch (Exception ex) when (ex is IOException or PgpException or ArgumentException)
        {
            error = "无法解析公钥：" + ex.Message;
            return false;
        }
    }

    public PgpVerifyResult VerifyDetached(string publicKeyText, string signatureText, string payload)
    {
        if (string.IsNullOrWhiteSpace(publicKeyText))
            return new PgpVerifyResult(false, "未登记公钥。");
        if (string.IsNullOrWhiteSpace(signatureText))
            return new PgpVerifyResult(false, "签名为空。");

        try
        {
            using var publicStream = PgpUtilities.GetDecoderStream(ToStream(publicKeyText));
            var bundle = new PgpPublicKeyRingBundle(publicStream);

            using var signatureStream = PgpUtilities.GetDecoderStream(ToStream(signatureText));
            var factory = new PgpObjectFactory(signatureStream);
            var obj = factory.NextPgpObject();

            if (obj is PgpCompressedData compressed)
            {
                factory = new PgpObjectFactory(compressed.GetDataStream());
                obj = factory.NextPgpObject();
            }

            var list = obj as PgpSignatureList;
            if (list is null)
                return new PgpVerifyResult(false, "签名文件中未找到签名。");

            var data = Encoding.UTF8.GetBytes(payload);
            var lastError = "签名与公钥不匹配。";

            for (var i = 0; i < list.Count; i++)
            {
                var signature = list[i];
                var key = FindKey(bundle, signature.KeyId);
                if (key is null)
                {
                    lastError = $"未找到签名者公钥（KeyId {signature.KeyId:X16}）。";
                    continue;
                }

                try
                {
                    signature.InitVerify(key);
                    signature.Update(data);
                    if (signature.Verify())
                        return new PgpVerifyResult(true, "", signature.KeyId);
                }
                catch (PgpException ex)
                {
                    lastError = "签名校验失败：" + ex.Message;
                }
            }

            return new PgpVerifyResult(false, lastError);
        }
        catch (Exception ex) when (ex is IOException or PgpException or ArgumentException)
        {
            return new PgpVerifyResult(false, "签名解析失败：" + ex.Message);
        }
    }

    /// <summary>导入私钥时只做格式与加密状态检查，私钥本体另行加密保管。</summary>
    public bool TryReadSecretKey(string? armored, out string fingerprint, out bool isEncrypted, out string error)
    {
        fingerprint = "";
        isEncrypted = false;
        error = "";

        if (string.IsNullOrWhiteSpace(armored))
        {
            error = "私钥内容为空。";
            return false;
        }

        try
        {
            using var stream = PgpUtilities.GetDecoderStream(ToStream(armored));
            var bundle = new PgpSecretKeyRingBundle(stream);
            foreach (var ring in bundle.GetKeyRings())
            {
                foreach (PgpSecretKey key in ring.GetSecretKeys())
                {
                    if (!key.IsSigningKey) continue;
                    fingerprint = Hex(key.PublicKey.GetFingerprint());
                    isEncrypted = !key.IsPrivateKeyEmpty;
                    return true;
                }
            }

            error = "私钥文件中未找到签名密钥。";
            return false;
        }
        catch (Exception ex) when (ex is IOException or PgpException or ArgumentException)
        {
            error = "无法解析私钥：" + ex.Message;
            return false;
        }
    }

    /// <summary>以寄存私钥生成 ASCII armored 分离签名；口令错误或私钥不可用时返回错误。</summary>
    public PgpSignResult SignDetached(string secretKeyText, string? passphrase, string payload)
    {
        if (string.IsNullOrWhiteSpace(secretKeyText))
            return new PgpSignResult(false, "", "未寄存私钥。");

        try
        {
            using var stream = PgpUtilities.GetDecoderStream(ToStream(secretKeyText));
            var bundle = new PgpSecretKeyRingBundle(stream);
            var data = Encoding.UTF8.GetBytes(payload);
            string lastError = "私钥文件中未找到签名密钥。";

            foreach (var ring in bundle.GetKeyRings())
            {
                foreach (PgpSecretKey secret in ring.GetSecretKeys())
                {
                    if (!secret.IsSigningKey) continue;

                    PgpPrivateKey privateKey;
                    try
                    {
                        privateKey = secret.ExtractPrivateKey((passphrase ?? "").ToCharArray());
                    }
                    catch (PgpException ex)
                    {
                        lastError = "私钥口令不正确或私钥不可用：" + ex.Message;
                        continue;
                    }

                    var generator = new PgpSignatureGenerator(secret.PublicKey.Algorithm, HashAlgorithmTag.Sha256);
                    generator.InitSign(PgpSignature.BinaryDocument, privateKey);
                    generator.Update(data);
                    var signature = generator.Generate();

                    using var output = new MemoryStream();
                    using (var armored = new ArmoredOutputStream(output))
                        signature.Encode(armored);

                    return new PgpSignResult(true, Encoding.ASCII.GetString(output.ToArray()), "");
                }
            }

            return new PgpSignResult(false, "", lastError);
        }
        catch (Exception ex) when (ex is IOException or PgpException or ArgumentException)
        {
            return new PgpSignResult(false, "", "签名失败：" + ex.Message);
        }
    }

    private static PgpPublicKey? FindKey(PgpPublicKeyRingBundle bundle, long keyId)
    {
        foreach (var ring in bundle.GetKeyRings())
        {
            foreach (PgpPublicKey key in ring.GetPublicKeys())
            {
                if (key.KeyId == keyId) return key;
            }
        }
        return null;
    }

    private static PgpKeyInfo ToInfo(PgpPublicKey key)
    {
        DateTime? validUntil = null;
        var seconds = key.GetValidSeconds();
        if (seconds > 0)
            validUntil = key.CreationTime.ToUniversalTime().AddSeconds(seconds);

        return new PgpKeyInfo(
            Hex(key.GetFingerprint()),
            key.KeyId,
            key.Algorithm.ToString(),
            key.BitStrength,
            validUntil,
            key.IsEncryptionKey);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    private static Stream ToStream(string content)
    {
        // armored 内容按 ASCII 读入；二进制内容以 Latin1 无损映射为字节。
        var bytes = Encoding.UTF8.GetBytes(content);
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Contains("-----BEGIN", StringComparison.Ordinal))
            return new MemoryStream(bytes);

        try
        {
            return new MemoryStream(Convert.FromBase64String(text.Trim()));
        }
        catch (FormatException)
        {
            return new MemoryStream(bytes);
        }
    }
}


