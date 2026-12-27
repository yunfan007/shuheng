using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;

namespace Shuheng.Api.Controllers;

public sealed record FeeApplication(string Kind, long AmountCents, string Reason);
public sealed record FeeDecision(bool? Approve, string Decision, string? Voucher);

public sealed partial class MattersController
{
    // 第 371、375、778—786 条。公示存版本，不能拿后来修改的说明补作旧票据。
    private const string Terms = "对象：在册会员。经济困难可于缴费前申请减免；未履行、未按约履行或因俱乐部取消，按未履行部分于五个工作日内原路退费。可在事项详情申请收费复核（三日内答复），不服可依申诉与再审程序申诉。";

    private async Task PublishAsync(MatterType type, string? kind, int actor, bool wasPaidType, CancellationToken ct)
    {
        if (type.FeeAmount == 0 && !wasPaidType) return;
        if (!await context.IsBureauAsync(actor, ct)) throw new UnauthorizedAccessException("收费标准须由中央工作局制定、调整并公示。");
        var last = await db.FeeNotices.Where(n => n.TypeId == type.Id).OrderByDescending(n => n.Id).FirstOrDefaultAsync(ct);
        kind = type.FeeAmount == 0 ? "Free" : kind ?? last?.Kind;
        if (kind is not ("Membership" or "Service" or "Publication" or "Copy") && type.FeeAmount > 0)
            throw new DomainRuleException("请选择合法的会员收费种类，不得向会员收取认证考试费。");
        if (kind == "Service" && type.FeeAmount > 5 && type.ApprovalMode == MatterApprovalMode.Auto)
            throw new DomainRuleException("超过五元的服务费须由经办人核验服务金额，不得受理即办。");
        var amount = decimal.ToInt64(type.FeeAmount * 100);
        var basis = type.FeeNote ?? "";
        if (last != null && last.Kind == kind && last.AmountCents == amount && last.Project == type.Name && last.Basis == basis) return;
        var now = DateTime.UtcNow;
        var service = kind == "Service" || last?.Kind == "Service";
        var first = last == null && !wasPaidType;
        if (service && !first && amount > 0)
        {
            var start = new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            if (await db.FeeNotices.CountAsync(n => n.TypeId == type.Id && n.PublishedAt >= start &&
                n.EffectiveAt > n.PublishedAt, ct) >= 2) throw new DomainRuleException("服务费标准每年最多调整两次。");
        }
        db.FeeNotices.Add(new FeeNotice { TypeId = type.Id, PublisherId = actor, Project = type.Name,
            Basis = basis, AmountCents = amount, Kind = kind!, Terms = Terms, PublishedAt = now,
            EffectiveAt = first || amount == 0 ? now : now.AddDays(service ? 15 : 7) });
    }

    private async Task CheckNoticeAsync(MatterType type, MatterCharge charge, string formData, int? noticeId, CancellationToken ct)
    {
        var notice = await db.FeeNotices.AsNoTracking().Where(n => n.TypeId == type.Id).OrderByDescending(n => n.Id).FirstOrDefaultAsync(ct);
        if (notice == null || notice.Id != noticeId || notice.Project != type.Name || notice.Basis != type.FeeNote ||
            notice.AmountCents != charge.AmountCents || notice.EffectiveAt > DateTime.UtcNow)
            throw new DomainRuleException("收费标准未公示、尚未生效或已变更，请刷新后核对。");
        if (notice.Kind == "Service")
        {
            using var doc = JsonDocument.Parse(formData);
            if (!doc.RootElement.TryGetProperty("serviceAmount", out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetDecimal(out var service) || service < 0 || service != decimal.Round(service, 2))
                throw new DomainRuleException("须填写服务事项金额，最多两位小数。");
            var cap = service switch { < 100 => 500, < 500 => 1000, < 2000 => 2000, _ => 5000 };
            if (charge.AmountCents > cap) throw new DomainRuleException($"本档服务费不得超过 {cap / 100} 元。");
        }
        charge.Basis += $"（公示 #{notice.Id}）{notice.Terms}";
    }

    // 缴费按会员串行，而不是仅锁住单个事项。否则两笔分别不超限的付款能一起突破年度限额。
    private async Task CheckYearAsync(int applicant, long amount, DateTime now, CancellationToken ct)
    {
        var start = new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddYears(1);
        var paid = from c in db.MatterCharges join m in db.Matters on c.MatterId equals m.Id
                   where m.ApplicantId == applicant && c.PaidAt >= start && c.PaidAt < end select c;
        var total = await paid.SumAsync(c => c.AmountCents, ct);
        var refunded = await db.FeeCases.Where(f => f.ApplicantId == applicant && f.Kind == "Refund" && f.Status == "Approved" &&
            paid.Any(c => c.MatterId == f.MatterId)).SumAsync(f => f.AmountCents, ct);
        if (amount > 5000 || total - refunded + amount > 10000)
            throw new DomainRuleException("会员单项费用不得超过 50 元，每年累计不得超过 100 元，请联系工作局核减。");
    }

    private Task<bool> HasPendingAsync(int id, CancellationToken ct) =>
        db.FeeCases.AnyAsync(f => f.MatterId == id && f.Status == "Pending", ct);

    // 事务内先获得事项写锁，再读取待办和余额；同一张票可分次退，但总额不能超过原收款。
    private async Task<Matter> LockMatterAsync(int id, CancellationToken ct)
    {
        await db.Matters.Where(m => m.Id == id).ExecuteUpdateAsync(u => u.SetProperty(m => m.CurrentStep, m => m.CurrentStep), ct);
        return await db.Matters.SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw new KeyNotFoundException("事项不存在。");
    }

    [HttpPost("{id:int}/fee-cases")]
    public async Task<IActionResult> OpenFeeCase(int id, FeeApplication request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active) return Forbidden("仅在册会员可申请。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var m = await LockMatterAsync(id, ct);
        if (actor.Id != m.ApplicantId) return Forbidden("仅申请人可提交收费申请。");
        if (await HasPendingAsync(id, ct)) return BadRequest("已有待处理的收费申请。");
        var c = await db.MatterCharges.SingleOrDefaultAsync(x => x.MatterId == id, ct);
        if (c == null || m.Status is not (MatterStatus.Approved or MatterStatus.Completed or MatterStatus.Archived))
            return BadRequest("本事项暂无可复核的收费记录。");
        var kind = request.Kind;
        var amount = request.AmountCents;
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) return BadRequest("请填写申请理由（1—500 字）。");
        if (kind is not ("Review" or "Relief" or "Refund") || (kind == "Review" ? amount != 0 : amount <= 0) ||
            (kind == "Relief" && (m.Status != MatterStatus.Approved || m.FeeStatus != MatterFeeStatus.Unpaid)) ||
            (kind == "Refund" && (m.FeeStatus != MatterFeeStatus.Paid || c.ReceiptNo == null))) return BadRequest("申请类别、金额或缴费状态不符。");
        var returned = await db.FeeCases.Where(f => f.MatterId == id && f.Kind == "Refund" && f.Status == "Approved").SumAsync(f => f.AmountCents, ct);
        if (amount > c.AmountCents - returned) return BadRequest("申请金额超过剩余金额。");
        var now = DateTime.UtcNow;
        var item = new FeeCase { MatterId = id, ApplicantId = actor.Id, Kind = kind, AmountCents = amount, Reason = reason,
            CreatedAt = now, DueAt = kind == "Refund" ? WorkdayCalculator.AddWorkdays(now, 5) : now.AddDays(3) };
        db.FeeCases.Add(item);
        await audit.WriteAsync(actor.Id, "matter.fee.open", "matter", $"{m.Code} {kind} {amount} 分", ct: ct);
        await notifier.NotifyOrgUnitAdminsAsync(m.OrgUnitId, "收费申请待处理", $"{m.Code} 请核对收费申请及时限。", NotificationType.System, "matter", id, ct);
        await tx.CommitAsync(ct);
        return Ok(item);
    }

    [HttpPost("{id:int}/fee-cases/{caseId:int}/decide")]
    public async Task<IActionResult> DecideFeeCase(int id, int caseId, FeeDecision request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var decision = request.Decision?.Trim();
        if (request.Approve == null || string.IsNullOrEmpty(decision) || decision.Length > 500)
            return BadRequest("须明确同意或驳回并载明理由（1—500 字）。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var m = await LockMatterAsync(id, ct);
        if (actor.Id == m.ApplicantId || !(await context.IsFounderAsync(actor.Id, ct) || await context.CanManageAsync(actor.Id, m.OrgUnitId, ct)))
            return Forbidden("限收费机关有权人员办理，申请人须回避。");
        var f = await db.FeeCases.SingleOrDefaultAsync(x => x.Id == caseId && x.MatterId == id && x.ApplicantId == m.ApplicantId, ct);
        if (f == null || f.Status != "Pending") return BadRequest("收费申请不存在或已处理。");
        if (f.Kind == "Relief" && !await context.IsBureauAsync(actor.Id, ct)) return Forbidden("减免由中央工作局决定。");
        var c = await db.MatterCharges.SingleAsync(x => x.MatterId == id, ct);
        var approved = request.Approve.Value;
        if (approved && f.Kind == "Relief")
        {
            if (m.Status != MatterStatus.Approved || m.FeeStatus != MatterFeeStatus.Unpaid || c.ReceiptNo != null ||
                c.AmountCents != m.FeeAmount * 100 || f.AmountCents > c.AmountCents) return BadRequest("收费状态已改变。");
            // 仅可调整未开票的应付额。全免保留原始定价，部分减收在申请记录中保留差额。
            m.FeeAmount -= f.AmountCents / 100m;
            if (m.FeeAmount == 0) m.FeeStatus = MatterFeeStatus.Waived;
            else c.AmountCents -= f.AmountCents;
        }
        if (approved && f.Kind == "Refund")
        {
            var returned = await db.FeeCases.Where(x => x.MatterId == id && x.Kind == "Refund" && x.Status == "Approved").SumAsync(x => x.AmountCents, ct);
            if (m.FeeStatus != MatterFeeStatus.Paid || c.PaidAt == null || c.ReceiptNo == null || c.ReceiptNo != m.ReceiptNo ||
                c.AmountCents != m.FeeAmount * 100 || f.AmountCents <= 0 || f.AmountCents > c.AmountCents - returned)
                return BadRequest("退费与原收款不符。");
            if (c.Method == "wallet")
            {
                if (!await db.WalletEntries.AnyAsync(e => e.MatterId == id && e.MemberId == m.ApplicantId &&
                    e.ReceiptNo == c.ReceiptNo && e.AmountCents == -c.AmountCents, ct)) return BadRequest("未找到匹配的原扣款流水。");
                var updated = await db.WalletAccounts.Where(a => a.MemberId == m.ApplicantId && a.BalanceCents <= 1_000_000_000_000L - f.AmountCents)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.BalanceCents, a => a.BalanceCents + f.AmountCents), ct);
                if (updated != 1) return BadRequest("原钱包不存在或余额将超限。");
                f.BalanceCents = await db.WalletAccounts.Where(a => a.MemberId == m.ApplicantId).Select(a => a.BalanceCents).SingleAsync(ct);
                f.Voucher = $"RF-{caseId}";
            }
            else
            {
                var voucher = request.Voucher?.Trim();
                if (c.Method != "manual" || string.IsNullOrEmpty(voucher) || voucher.Length > 56 || voucher.Any(char.IsControl))
                    return BadRequest("线下退费须核实并填写实际退款凭证号（最多 56 字）。");
                f.Voucher = "MAN-" + voucher;
            }
            if (returned + f.AmountCents == c.AmountCents && m.Status == MatterStatus.Approved)
                m.Status = MatterStatus.Cancelled; // 原票仍有效，已办结或归档记录不得改写。
        }
        f.Decision = decision;
        f.Status = approved ? "Approved" : "Rejected";
        f.DecidedAt = DateTime.UtcNow;
        f.DecidedById = actor.Id;
        var summary = $"{m.Code} #{f.Id} {f.Kind} {f.Status} {f.AmountCents} 分 {f.Voucher}";
        db.MatterEvents.Add(new MatterEvent { MatterId = id, Action = "feeDecision", Detail = summary, ByMemberId = actor.Id });
        try { await audit.WriteAsync(actor.Id, "matter.fee.decide", "matter", summary, ct: ct); }
        catch (DbUpdateException e) when (WalletPosting.IsDuplicate(e)) { return BadRequest("退费凭证已登记。"); }
        await notifier.SendAsync(m.ApplicantId, "收费申请已处理", summary, NotificationType.System, "matter", id, ct);
        await tx.CommitAsync(ct);
        return Ok(f);
    }
}
