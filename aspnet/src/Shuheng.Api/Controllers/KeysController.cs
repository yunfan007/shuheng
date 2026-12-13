// ─────────────────────────────────────────────────────────────
// 文件：KeysController.cs
// 说明：会员与机关 OpenPGP 密钥。公钥可公开查询，私钥加密寄存；挑战签名用于验证私钥持有。公钥与配套私钥指纹必须一致，删除公钥前必须先删除私钥。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;
using Shuheng.Infrastructure.Security;

namespace Shuheng.Api.Controllers;

public sealed record PublicKeyRequest(string ArmoredKey);
public sealed record PrivateKeyRequest(string ArmoredKey, string? Passphrase);
public sealed record ChallengeVerifyRequest(int ChallengeId, string Signature);
public sealed record SignRequest(string Payload, string? Passphrase);

[Route("api/keys")]
/// <summary>
/// 会员与机关 OpenPGP 密钥。公钥可公开查询，私钥加密寄存；挑战签名用于验证私钥持有。公钥与配套私钥指纹必须一致，删除公钥前必须先删除私钥。
/// </summary>
public sealed class KeysController(
    ShuhengDbContext db,
    MemberContext context,
    OpenPgpService pgp,
    SecretProtector protector,
    AuditService audit) : ApiControllerBase
{
    private const int MaxArmoredKeyLength = 200_000;
    /// <summary>
    /// OpenPGP 密钥：查询本人记录，不暴露他人数据。
    /// </summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var keys = await db.GpgKeys.AsNoTracking()
            .Where(k => k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id)
            .Select(k => new
            {
                k.Id, k.KeyType, k.Fingerprint, k.KeyId, k.Algorithm, k.CreatedAt,
                hasPrivate = k.KeyType == KeyType.Private
            })
            .ToListAsync(ct);

        return Ok(keys);
    }

    /// <summary>
    /// OpenPGP 密钥：上传会员公钥，校验格式与指纹。
    /// </summary>
    [HttpPost("public")]
    public async Task<IActionResult> UploadPublic(PublicKeyRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(request.ArmoredKey))
            throw new DomainRuleException("公钥内容不可为空。");
        if (request.ArmoredKey.Length > MaxArmoredKeyLength)
            throw new DomainRuleException("公钥内容过大。");
        if (!pgp.TryReadPublicKey(request.ArmoredKey, out var info, out var error))
            throw new DomainRuleException(error);

        var existing = await db.GpgKeys.FirstOrDefaultAsync(k =>
            k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id && k.KeyType == KeyType.Public, ct);
        var storedPrivate = await db.GpgKeys.AsNoTracking().FirstOrDefaultAsync(k =>
            k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id && k.KeyType == KeyType.Private, ct);
        if (storedPrivate is not null &&
            !string.Equals(storedPrivate.Fingerprint, info!.Fingerprint, StringComparison.OrdinalIgnoreCase))
            throw new DomainRuleException("已寄存其他公钥之私钥，请先删除旧私钥，再更换公钥。");

        if (existing is null)
        {
            existing = new GpgKey
            {
                OwnerType = KeyOwnerType.Member,
                OwnerId = member.Id,
                KeyType = KeyType.Public,
                CreatedAt = DateTime.UtcNow
            };
            db.GpgKeys.Add(existing);
        }

        existing.KeyData = request.ArmoredKey!;
        existing.Fingerprint = info!.Fingerprint;
        existing.KeyId = info.KeyId.ToString("X16");
        existing.Algorithm = info.Algorithm;
        existing.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "登记公钥", "auth", info.Fingerprint, ClientIp, ClientAgent, ct);

        return Ok(new { info.Fingerprint, info.KeyId, info.Algorithm, info.BitStrength });
    }

    /// <summary>
    /// OpenPGP 密钥：寄存加密私钥，校验与公钥指纹一致。
    /// </summary>
    [HttpPost("private")]
    public async Task<IActionResult> UploadPrivate(PrivateKeyRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(request.ArmoredKey))
            throw new DomainRuleException("私钥内容不可为空。");
        if (request.ArmoredKey.Length > MaxArmoredKeyLength)
            throw new DomainRuleException("私钥内容过大。");
        if (!pgp.TryReadSecretKey(request.ArmoredKey, out var fingerprint, out var isEncrypted, out var error))
            throw new DomainRuleException(error);

        var publicKey = await db.GpgKeys.AsNoTracking().FirstOrDefaultAsync(k =>
            k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id && k.KeyType == KeyType.Public, ct);
        if (publicKey is null)
            throw new DomainRuleException("请先登记与私钥配套之公钥，再寄存私钥。");
        if (!string.Equals(publicKey.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            throw new DomainRuleException("私钥与已登记公钥不配套（指纹不一致），请核对后重试。");

        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            key = request.ArmoredKey,
            passphrase = request.Passphrase ?? ""
        });

        var existing = await db.GpgKeys.FirstOrDefaultAsync(k =>
            k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id && k.KeyType == KeyType.Private, ct);

        if (existing is null)
        {
            existing = new GpgKey
            {
                OwnerType = KeyOwnerType.Member,
                OwnerId = member.Id,
                KeyType = KeyType.Private,
                CreatedAt = DateTime.UtcNow
            };
            db.GpgKeys.Add(existing);
        }

        existing.EncryptedKeyData = protector.Protect(payload);
        existing.KeyData = "";
        existing.Fingerprint = fingerprint;
        existing.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "寄存私钥", "auth",
            $"{fingerprint}（口令保护：{(isEncrypted ? "是" : "否")}）", ClientIp, ClientAgent, ct);

        return Ok(new { fingerprint, isEncrypted });
    }

    /// <summary>以本人寄存之私钥对任意文本生成分离签名；不保存待签内容。</summary>
    [HttpPost("sign")]
    public async Task<IActionResult> Sign(SignRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Payload))
            throw new DomainRuleException("待签内容不可为空。");
        if (request.Payload.Length > 20_000)
            throw new DomainRuleException("待签内容不应超过二万字符。");

        var stored = await db.GpgKeys.AsNoTracking().FirstOrDefaultAsync(k =>
            k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id && k.KeyType == KeyType.Private, ct)
            ?? throw new DomainRuleException("尚未寄存私钥。");

        string secretKey;
        string storedPassphrase;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(protector.Unprotect(stored.EncryptedKeyData));
            secretKey = document.RootElement.GetProperty("key").GetString() ?? "";
            storedPassphrase = document.RootElement.TryGetProperty("passphrase", out var p)
                ? p.GetString() ?? "" : "";
        }
        catch (Exception)
        {
            throw new DomainRuleException("私钥寄存数据无法解密，请重新寄存。");
        }

        var passphrase = string.IsNullOrEmpty(request.Passphrase) ? storedPassphrase : request.Passphrase;
        var result = pgp.SignDetached(secretKey, passphrase, request.Payload);
        if (!result.Ok) throw new DomainRuleException(result.Error);

        await audit.WriteAsync(member.Id, "使用寄存私钥签名", "auth",
            $"载荷 {request.Payload.Length} 字符", ClientIp, ClientAgent, ct);
        return Ok(new { signature = result.Signature });
    }

    /// <summary>
    /// OpenPGP 密钥：删除或停用记录，保留仍需追溯的历史引用。
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var key = await db.GpgKeys.FirstOrDefaultAsync(k => k.Id == id &&
                                                            k.OwnerType == KeyOwnerType.Member &&
                                                            k.OwnerId == member.Id, ct)
                  ?? throw new KeyNotFoundException("密钥不存在。");

        if (key.KeyType == KeyType.Public &&
            await db.GpgKeys.AnyAsync(k => k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id &&
                                           k.KeyType == KeyType.Private, ct))
            throw new DomainRuleException("尚存配套私钥，请先删除私钥后再删除公钥。");

        db.GpgKeys.Remove(key);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "删除密钥", "auth", key.Fingerprint, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>发起质询：返回随机数，会员以私钥签名后回传，平台以公钥验签。</summary>
    [HttpPost("challenge")]
    public async Task<IActionResult> Challenge(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var hasKey = await db.GpgKeys.AnyAsync(k => k.OwnerType == KeyOwnerType.Member &&
                                                    k.OwnerId == member.Id && k.KeyType == KeyType.Public, ct);
        if (!hasKey) throw new DomainRuleException("尚未登记公钥，无法发起质询。");

        var value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var challenge = new Challenge
        {
            MemberId = member.Id,
            Purpose = ChallengePurpose.KeyVerification,
            Value = value,
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };

        db.Challenges.Add(challenge);
        await db.SaveChangesAsync(ct);

        return Ok(new
        {
            challenge.Id,
            challenge.Value,
            challenge.ExpiresAt,
            instruction = "请以私钥签名上述数值（detached signature，ASCII armored），将签名回传。"
        });
    }

    /// <summary>
    /// OpenPGP 密钥：验证挑战签名，校验公钥与随机数。
    /// </summary>
    [HttpPost("challenge/verify")]
    public async Task<IActionResult> VerifyChallenge(ChallengeVerifyRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var challenge = await db.Challenges.FirstOrDefaultAsync(c => c.Id == request.ChallengeId &&
                                                                    c.MemberId == member.Id, ct)
                        ?? throw new KeyNotFoundException("质询不存在。");

        if (challenge.ConsumedAt is not null) throw new DomainRuleException("该质询已使用。");
        if (challenge.ExpiresAt < DateTime.UtcNow) throw new DomainRuleException("质询已过期，请重新发起。");
        if ((request.Signature ?? "").Length > MaxArmoredKeyLength)
            throw new DomainRuleException("签名内容过大。");

        var publicKey = await db.GpgKeys.FirstOrDefaultAsync(k =>
            k.OwnerType == KeyOwnerType.Member && k.OwnerId == member.Id && k.KeyType == KeyType.Public, ct)
            ?? throw new DomainRuleException("尚未登记公钥。");

        var result = pgp.VerifyDetached(publicKey.KeyData, request.Signature ?? "", challenge.Value);
        if (!result.Ok)
        {
            await audit.WriteAsync(member.Id, "质询验签失败", "auth", result.Error, ClientIp, ClientAgent, ct);
            throw new DomainRuleException("签名校验未通过：" + result.Error);
        }

        challenge.ConsumedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "质询验签通过", "auth", $"KeyId {result.SignerKeyId:X16}",
            ClientIp, ClientAgent, ct);

        return Ok(new { ok = true, signerKeyId = result.SignerKeyId });
    }

    /// <summary>
    /// OpenPGP 密钥：上传机关公钥，校验机关管辖与指纹唯一。
    /// </summary>
    [HttpPost("org/{orgUnitId:int}")]
    public async Task<IActionResult> UploadOrgPublic(int orgUnitId, PublicKeyRequest request, CancellationToken ct)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        if (!await context.IsFounderAsync(member.Id, ct) &&
            !await context.CanManageAsync(member.Id, orgUnitId, ct))
            throw new UnauthorizedAccessException("仅本机关管理员可登记机关公钥。");
        if (!await db.OrgUnits.AnyAsync(u => u.Id == orgUnitId && u.IsActive, ct))
            throw new DomainRuleException("机关不存在或已停用。");
        if (string.IsNullOrWhiteSpace(request.ArmoredKey) || request.ArmoredKey.Length > MaxArmoredKeyLength)
            throw new DomainRuleException("公钥内容为空或过大。");
        if (!pgp.TryReadPublicKey(request.ArmoredKey, out var info, out var error))
            throw new DomainRuleException(error);

        if (await db.GpgKeys.AnyAsync(k => k.OwnerType == KeyOwnerType.OrgUnit && k.OwnerId == orgUnitId &&
                                           k.KeyType == KeyType.Public && k.Fingerprint == info!.Fingerprint, ct))
            throw new DomainRuleException("该机关已登记同一公钥。");

        var key = new GpgKey
        {
            OwnerType = KeyOwnerType.OrgUnit,
            OwnerId = orgUnitId,
            KeyType = KeyType.Public,
            KeyData = request.ArmoredKey,
            Fingerprint = info!.Fingerprint,
            KeyId = info.KeyId.ToString("X16"),
            Algorithm = info.Algorithm,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.GpgKeys.Add(key);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "登记机关公钥", "auth",
            $"机关 #{orgUnitId} / {info.Fingerprint}", ClientIp, ClientAgent, ct);
        return Ok(new { key.Id, info.Fingerprint });
    }

    /// <summary>
    /// OpenPGP 密钥：读取机关公钥，按公开范围返回。
    /// </summary>
    [HttpGet("org/{orgUnitId:int}")]
    public async Task<IActionResult> OrgKeys(int orgUnitId, CancellationToken ct)
    {
        await context.RequireMemberAsync(ct);
        var keys = await db.GpgKeys.AsNoTracking()
            .Where(k => k.OwnerType == KeyOwnerType.OrgUnit && k.OwnerId == orgUnitId &&
                        k.KeyType == KeyType.Public)
            .Select(k => new { k.Id, k.Fingerprint, k.KeyId, k.Algorithm })
            .ToListAsync(ct);

        return Ok(keys);
    }
}


