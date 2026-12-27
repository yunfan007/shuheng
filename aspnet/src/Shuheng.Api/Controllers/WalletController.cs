using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record WalletIssueRequest(decimal Amount, int Count, int ValidDays, string? RequestId);
public sealed record WalletRedeemRequest(string? Code);

/// <summary>内部钱包；仅接受卡密入账和会员本人确认的事项扣款，没有代充、转账或外部支付接口。</summary>
[Route("api/wallet")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WalletController(ShuhengDbContext db, MemberContext context, AuditService audit) : ApiControllerBase
{
    private static readonly string[] IssuerRoles = ["FOUNDER", "VICE_FOUNDER", "FINANCE", "SYSTEM_ADMIN"];

    private Task<bool> CanIssueAsync(int memberId, CancellationToken ct) =>
        context.ActiveAppointments(memberId).AnyAsync(a => IssuerRoles.Contains(a.Role!.Code), ct);

    private async Task<Member> ActiveAsync(CancellationToken ct, bool issuer = false)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new UnauthorizedAccessException("仅在册会员可操作钱包。");
        if (issuer && !await CanIssueAsync(member.Id, ct)) throw new UnauthorizedAccessException("无充值卡管理权限。");
        return member;
    }

    [HttpGet]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var member = await ActiveAsync(ct);
        var balanceCents = await db.WalletAccounts.Where(a => a.MemberId == member.Id)
            .Select(a => a.BalanceCents).SingleOrDefaultAsync(ct);
        return Ok(new { balanceCents, canIssue = await CanIssueAsync(member.Id, ct) });
    }

    [HttpGet("entries")]
    public async Task<IActionResult> Entries([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await ActiveAsync(ct);
        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        // 负编号区分冲正与原交易；分页前合并，避免退费分录漏到下一页或覆盖原扣款。
        var entries = db.WalletEntries.AsNoTracking().Where(e => e.MemberId == member.Id).Select(e => new
        {
            e.Id, e.AmountCents, e.BalanceCents, e.CardId, e.MatterId, e.ReceiptNo, e.CreatedAt
        });
        var refunds = db.FeeCases.AsNoTracking().Where(f => f.ApplicantId == member.Id && f.BalanceCents != null &&
            f.Status == "Approved" && f.Kind == "Refund").Select(f => new
        {
            Id = -f.Id, f.AmountCents, BalanceCents = f.BalanceCents!.Value, CardId = (int?)null,
            MatterId = (int?)f.MatterId, ReceiptNo = f.Voucher, CreatedAt = f.DecidedAt!.Value
        });
        var query = entries.Concat(refunds);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Skip(skip).Take(take).ToListAsync(ct);
        return Ok(new PagedResult<object>(rows, total, current, size));
    }

    /// <summary>
    /// 发卡台账：支持按批次号前缀与状态筛选，并同时返回全量状态汇总便于发卡人对账。
    /// 返回字段严格白名单，不包含卡密摘要或任何可还原明文的信息。
    /// </summary>
    [HttpGet("cards")]
    public async Task<IActionResult> Cards([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? batch = null, [FromQuery] string? status = null, CancellationToken ct = default)
    {
        await ActiveAsync(ct, issuer: true);
        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var batchPrefix = batch?.Trim().ToLowerInvariant() ?? "";
        if (batchPrefix.Length > 0 &&
            (batchPrefix.Length is < 4 or > 32 || !batchPrefix.All(char.IsAsciiHexDigit)))
            throw new DomainRuleException("批次号须为 4 至 32 位十六进制字符。");
        var cardStatus = status?.Trim() ?? "";
        if (cardStatus.Length > 0 && cardStatus is not ("Available" or "Redeemed" or "Voided" or "Expired"))
            throw new DomainRuleException("卡密状态筛选无效。");

        var now = DateTime.UtcNow;
        var query = db.WalletCards.AsNoTracking();
        if (batchPrefix.Length > 0) query = query.Where(c => c.BatchId.StartsWith(batchPrefix));
        query = cardStatus switch
        {
            "Redeemed" => query.Where(c => c.RedeemedAt != null),
            "Voided" => query.Where(c => c.RedeemedAt == null && c.VoidedAt != null),
            "Expired" => query.Where(c => c.RedeemedAt == null && c.VoidedAt == null && c.ExpiresAt <= now),
            "Available" => query.Where(c => c.RedeemedAt == null && c.VoidedAt == null && c.ExpiresAt > now),
            _ => query
        };
        var total = await query.CountAsync(ct);
        var pages = size > 0 ? (total + size - 1) / size : 0;
        // 全量状态统计不随当前筛选变化，方便核对某批次是否已经全部兑换或作废。
        var cards = db.WalletCards.AsNoTracking();
        var counts = new
        {
            available = await cards.CountAsync(c => c.RedeemedAt == null && c.VoidedAt == null && c.ExpiresAt > now, ct),
            redeemed = await cards.CountAsync(c => c.RedeemedAt != null, ct),
            voided = await cards.CountAsync(c => c.RedeemedAt == null && c.VoidedAt != null, ct),
            expired = await cards.CountAsync(c => c.RedeemedAt == null && c.VoidedAt == null && c.ExpiresAt <= now, ct)
        };
        var rows = await query.OrderByDescending(c => c.Id).Skip(skip).Take(take)
            .Select(c => new
            {
                c.Id, c.BatchId, c.AmountCents, c.IssuedById, c.CreatedAt, c.ExpiresAt,
                c.RedeemedById, c.RedeemedAt, c.VoidedById, c.VoidedAt,
                status = c.RedeemedAt != null ? "Redeemed" : c.VoidedAt != null ? "Voided" : c.ExpiresAt <= now ? "Expired" : "Available"
            }).ToListAsync(ct);
        return Ok(new { items = rows, total, page = current, pageSize = size, pages, counts });
    }

    [HttpPost("cards")]
    public async Task<IActionResult> Issue(WalletIssueRequest request, CancellationToken ct)
    {
        var member = await ActiveAsync(ct, issuer: true);
        var amountCents = WalletPosting.ToCents(request.Amount);
        if (request.Count is < 1 or > 100) throw new DomainRuleException("每批可发 1 至 100 张卡。");
        if (request.ValidDays is < 1 or > 3650) throw new DomainRuleException("有效期应为 1 至 3650 天。");
        var batchId = request.RequestId?.ToLowerInvariant() ?? Guid.NewGuid().ToString("N");
        if (batchId.Length != 32 || !batchId.All(char.IsAsciiHexDigit)) throw new DomainRuleException("批次号格式不正确。");

        var now = DateTime.UtcNow;
        var expiresAt = now.AddDays(request.ValidDays);
        var issued = new List<(WalletCard Card, string Code)>();
        for (var i = 0; i < request.Count; i++)
        {
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var card = new WalletCard { CardHash = Digest(code), BatchId = batchId, Ordinal = i + 1,
                AmountCents = amountCents, IssuedById = member.Id, CreatedAt = now, ExpiresAt = expiresAt };
            db.WalletCards.Add(card);
            issued.Add((card, string.Join("-", code.Chunk(4).Select(chunk => new string(chunk)))));
        }
        // AuditService 与控制器共用 DbContext；同一次 SaveChanges 原子保存整批卡与审计。
        try
        {
            await audit.WriteAsync(member.Id, "wallet.issue", "wallet",
                $"批次 {batchId}，{issued.Count} 张，每张 {amountCents} 分，有效期 {request.ValidDays} 天", ClientIp, ClientAgent, ct);
        }
        catch (DbUpdateException e) when (WalletPosting.IsDuplicate(e))
        {
            throw new DomainRuleException("该批次已发行，卡密不可重取。请核对台账。");
        }
        return Ok(new { batchId, amountCents, expiresAt, cards = issued.Select(x => new { x.Card.Id, x.Code }) });
    }

    [HttpPost("cards/{id:int}/void")]
    public async Task<IActionResult> Void(int id, CancellationToken ct)
    {
        var member = await ActiveAsync(ct, issuer: true);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = DateTime.UtcNow;
        var changed = await db.WalletCards.Where(c => c.Id == id && c.VoidedAt == null && c.RedeemedAt == null && c.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.VoidedAt, now).SetProperty(c => c.VoidedById, member.Id), ct);
        if (changed != 1) throw new DomainRuleException("仅可作废尚未兑换、未过期的卡。");
        await audit.WriteAsync(member.Id, "wallet.void", "wallet", $"作废卡号 {id}", ClientIp, ClientAgent, ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true });
    }

    [HttpPost("redeem")]
    [EnableRateLimiting("wallet-redeem")]
    public async Task<IActionResult> Redeem(WalletRedeemRequest request, CancellationToken ct)
    {
        var member = await ActiveAsync(ct);
        const string unavailable = "卡密无效、已使用、已作废或已过期。";
        if (request.Code is null || request.Code.Length > 80) throw new DomainRuleException(unavailable);
        var code = request.Code.Trim().Replace("-", "").ToUpperInvariant();
        if (code.Length != 32 || !code.All(char.IsAsciiHexDigit)) throw new DomainRuleException(unavailable);
        var hash = Digest(code);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = DateTime.UtcNow;
        // 同作废争用一行，先抢占再入账；失败、溢出或流水冲突时连同卡状态一并回滚。
        var changed = await db.WalletCards.Where(c => c.CardHash == hash && c.RedeemedAt == null && c.VoidedAt == null && c.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.RedeemedById, member.Id).SetProperty(c => c.RedeemedAt, now), ct);
        if (changed != 1) throw new DomainRuleException(unavailable);
        var card = await db.WalletCards.Where(c => c.CardHash == hash).Select(c => new { c.Id, c.AmountCents }).SingleAsync(ct);
        var balanceCents = await WalletPosting.PostAsync(db, new WalletEntry { MemberId = member.Id, AmountCents = card.AmountCents,
            CardId = card.Id, CreatedAt = now }, ct);
        await audit.WriteAsync(member.Id, "wallet.redeem", "wallet", $"卡号 {card.Id}，入账 {card.AmountCents} 分", ClientIp, ClientAgent, ct);
        await tx.CommitAsync(ct);
        return Ok(new { card.AmountCents, balanceCents });
    }

    private static string Digest(string code) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));
}

/// <summary>调用者负责在同一事务内占用卡或事项、保存流水和审计并提交。</summary>
internal static class WalletPosting
{
    private const long MaxBalanceCents = 1_000_000_000_000;

    public static long ToCents(decimal amount)
    {
        if (amount is <= 0 or > 1_000_000m || amount != decimal.Round(amount, 2))
            throw new DomainRuleException("金额须为 0.01 至 1,000,000 元，最多两位小数。");
        return decimal.ToInt64(amount * 100m);
    }

    public static bool IsDuplicate(DbUpdateException e) => e.InnerException is
        Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 or 1555 } or MySqlConnector.MySqlException { Number: 1062 };

    public static async Task<long> PostAsync(ShuhengDbContext db, WalletEntry entry, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("钱包记账必须使用事务。");
        var id = entry.MemberId;
        var delta = entry.AmountCents;
        if (delta > 0)
        {
            // 首次充值也允许并发：先按会员主键幂等开户，再原子累加；不在应用层读旧余额做加减。
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO WalletAccounts (MemberId,BalanceCents) VALUES ({id},0) ON CONFLICT(MemberId) DO NOTHING", ct);
            else
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO WalletAccounts (MemberId,BalanceCents) VALUES ({id},0) ON DUPLICATE KEY UPDATE MemberId=MemberId", ct);
        }
        var changed = await db.WalletAccounts.Where(a => a.MemberId == id && a.BalanceCents >= -delta && a.BalanceCents <= MaxBalanceCents - delta)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.BalanceCents, a => a.BalanceCents + delta), ct);
        if (changed != 1) throw new DomainRuleException(delta < 0 ? "余额不足，请先兑换充值卡。" : "充值后余额将超过上限。");
        entry.BalanceCents = await db.WalletAccounts.Where(a => a.MemberId == id).Select(a => a.BalanceCents).SingleAsync(ct);
        db.WalletEntries.Add(entry);
        return entry.BalanceCents;
    }
}
