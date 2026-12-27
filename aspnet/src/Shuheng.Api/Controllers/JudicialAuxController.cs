// ─────────────────────────────────────────────────────────────
// 文件：JudicialAuxController.cs
// 说明：司法的配套程序：调解、抗诉、回避、罪名目录与不受欢迎名单。与主案件控制器分开，便于权限与状态边界清晰。
// 维护：配套程序与主案件共享会员、通知、审计与编号；修改时同步 PHP 版。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record MediationCreateRequest(int? RespondentId, string? RespondentHandle, string Subject);
public sealed record MediationAssignRequest(int MediatorId);
public sealed record MediationSettleRequest(bool Settled, string? Agreement, string? FailureNote);
public sealed record ProtestCreateRequest(string Scope, string Grounds);
public sealed record ProtestReviewRequest(bool Upheld, string Decision);
public sealed record RecusalCreateRequest(int? CaseId, int TargetMemberId, string Reason);
public sealed record RecusalDecisionRequest(bool Granted, string Decision);
public sealed record OffenseUpsertRequest(
    string Code, string Name, string Article, SanctionType MinSanction, SanctionType MaxSanction,
    decimal FineMin, decimal FineMax, int SuspensionMinDays, int SuspensionMaxDays,
    bool AllowsConfiscation, bool AllowsExpulsion, bool AllowsUnwelcomeList, bool IsActive, string? Notes);
public sealed record UnwelcomeCreateRequest(int MemberId, int? CaseId, string Reason, int Months);

/// <summary>调解、抗诉、回避、罪名目录与不受欢迎名单。</summary>
[Route("api/judicial")]
public sealed class JudicialAuxController(
    ShuhengDbContext db, MemberContext context, AuditService audit,
    NotificationService notifier, SequenceService sequence) : ApiControllerBase
{
    [HttpGet("offenses")]
    public async Task<IActionResult> Offenses(CancellationToken ct)
    {
        await context.RequireMemberAsync(ct);
        var rows = await db.OffenseDefinitions.AsNoTracking().OrderBy(o => o.Code)
            .Select(o => new
            {
                o.Id, o.Code, o.Name, o.Article, o.MinSanction, o.MaxSanction,
                o.FineMin, o.FineMax, o.SuspensionMinDays, o.SuspensionMaxDays,
                o.AllowsConfiscation, o.AllowsExpulsion, o.AllowsUnwelcomeList, o.IsActive, o.Notes
            }).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("offenses")]
    public async Task<IActionResult> UpsertOffense(OffenseUpsertRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            throw new DomainRuleException("罪名代码与名称不能为空。");
        var offense = await db.OffenseDefinitions.FirstOrDefaultAsync(o => o.Code == request.Code, ct);
        if (offense is null)
        {
            offense = new OffenseDefinition { Code = request.Code };
            db.OffenseDefinitions.Add(offense);
        }
        offense.Name = request.Name;
        offense.Article = request.Article;
        offense.MinSanction = request.MinSanction;
        offense.MaxSanction = request.MaxSanction;
        offense.FineMin = request.FineMin;
        offense.FineMax = request.FineMax;
        offense.SuspensionMinDays = request.SuspensionMinDays;
        offense.SuspensionMaxDays = request.SuspensionMaxDays;
        offense.AllowsConfiscation = request.AllowsConfiscation;
        offense.AllowsExpulsion = request.AllowsExpulsion;
        offense.AllowsUnwelcomeList = request.AllowsUnwelcomeList;
        offense.IsActive = request.IsActive;
        offense.Notes = request.Notes ?? "";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "维护罪名目录", "judicial", request.Code, ClientIp, ClientAgent, ct);
        return Ok(new { offense.Id, offense.Code });
    }

    [HttpGet("mediations")]
    public async Task<IActionResult> Mediations([FromQuery] string? scope, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        var query = db.MediationCases.AsNoTracking().Include(m => m.Applicant)
            .Include(m => m.Respondent).Include(m => m.Mediator).AsQueryable();
        if (!judicial || scope == "mine")
            query = query.Where(m => m.ApplicantId == member.Id || m.RespondentId == member.Id || m.MediatorId == member.Id);
        var rows = await query.OrderByDescending(m => m.Id).Take(200).Select(m => new
        {
            m.Id, m.Code, m.Subject, m.Status, m.Agreement, m.FailureNote,
            m.CreatedAt, m.ClosedAt, m.ApplicantId, applicant = m.Applicant!.DisplayName,
            m.RespondentId, respondent = m.Respondent!.DisplayName,
            m.MediatorId, mediator = m.Mediator == null ? null : m.Mediator.DisplayName,
            canManage = judicial
        }).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("mediations")]
    public async Task<IActionResult> CreateMediation(MediationCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可以申请调解。");
        var respondentId = request.RespondentId;
        if (respondentId is null && !string.IsNullOrWhiteSpace(request.RespondentHandle))
            respondentId = await db.Members.Where(m => m.Handle == request.RespondentHandle && m.Status == MemberStatus.Active)
                .Select(m => (int?)m.Id).FirstOrDefaultAsync(ct);
        if (respondentId is null) throw new DomainRuleException("须指明调解相对方。");
        if (respondentId == member.Id) throw new DomainRuleException("不能与自身调解。");
        if (string.IsNullOrWhiteSpace(request.Subject)) throw new DomainRuleException("须叙明纠纷事项。");

        var code = await sequence.NextAsync("M", DateTime.UtcNow.Year, ct);
        var mediation = new MediationCase
        {
            // SequenceService 已返回完整的「M-年份-流水号」。
            Code = code, ApplicantId = member.Id,
            RespondentId = respondentId.Value, Subject = request.Subject,
            Status = MediationStatus.Requested
        };
        db.MediationCases.Add(mediation);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "申请调解", "judicial", mediation.Code, ClientIp, ClientAgent, ct);
        await notifier.SendAsync(respondentId.Value, "调解申请", $"{mediation.Code}：{request.Subject}",
            NotificationType.System, "mediation", mediation.Id, ct);
        return Ok(new { mediation.Id, mediation.Code });
    }

    [HttpPost("mediations/{id:int}/assign")]
    public async Task<IActionResult> AssignMediator(int id, MediationAssignRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var mediation = await db.MediationCases.FirstOrDefaultAsync(m => m.Id == id, ct)
                        ?? throw new KeyNotFoundException("调解不存在。");
        if (mediation.Status is MediationStatus.Settled or MediationStatus.Failed or MediationStatus.Withdrawn)
            throw new DomainRuleException("调解已终结。");
        var mediator = await db.Members.FirstOrDefaultAsync(m => m.Id == request.MediatorId && m.Status == MemberStatus.Active, ct)
                       ?? throw new DomainRuleException("调解员须为在册会员。");
        if (mediator.Id == mediation.ApplicantId || mediator.Id == mediation.RespondentId)
            throw new DomainRuleException("调解员不得为纠纷当事人。");
        mediation.MediatorId = mediator.Id;
        mediation.Status = MediationStatus.Mediating;
        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(mediation.ApplicantId, "调解员已指定",
            $"{mediation.Code} 由 {mediator.DisplayName} 调解。", NotificationType.System, "mediation", mediation.Id, ct);
        await notifier.SendAsync(mediation.RespondentId, "调解员已指定",
            $"{mediation.Code} 由 {mediator.DisplayName} 调解。", NotificationType.System, "mediation", mediation.Id, ct);
        await audit.WriteAsync(actor.Id, "指定调解员", "judicial", mediation.Code, ClientIp, ClientAgent, ct);
        return Ok(new { mediation.Status, mediation.MediatorId });
    }

    [HttpPost("mediations/{id:int}/settle")]
    public async Task<IActionResult> SettleMediation(int id, MediationSettleRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var mediation = await db.MediationCases.FirstOrDefaultAsync(m => m.Id == id, ct)
                        ?? throw new KeyNotFoundException("调解不存在。");
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        if (!judicial && mediation.MediatorId != member.Id)
            throw new UnauthorizedAccessException("仅调解员或者司法人员可以记录调解结果。");
        if (mediation.Status is MediationStatus.Settled or MediationStatus.Failed)
            throw new DomainRuleException("调解已终结。");
        mediation.Status = request.Settled ? MediationStatus.Settled : MediationStatus.Failed;
        mediation.Agreement = request.Settled ? request.Agreement ?? "" : "";
        mediation.FailureNote = request.Settled ? "" : request.FailureNote ?? "";
        mediation.ClosedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(mediation.ApplicantId, "调解结果",
            $"{mediation.Code}：{mediation.Status}", NotificationType.System, "mediation", mediation.Id, ct);
        await notifier.SendAsync(mediation.RespondentId, "调解结果",
            $"{mediation.Code}：{mediation.Status}", NotificationType.System, "mediation", mediation.Id, ct);
        await audit.WriteAsync(member.Id, "记录调解结果", "judicial", mediation.Code, ClientIp, ClientAgent, ct);
        return Ok(new { mediation.Status });
    }

    [HttpGet("protests")]
    public async Task<IActionResult> Protests(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!await context.IsJudicialInspectorAsync(member.Id, ct) && !await context.IsBureauAsync(member.Id, ct))
            throw new UnauthorizedAccessException("仅司法监察员或者中央工作局可以查看抗诉。");
        var rows = await db.JudicialProtests.AsNoTracking().Include(p => p.Inspector)
            .OrderByDescending(p => p.Id).Select(p => new
            {
                p.Id, p.Code, p.Scope, p.Grounds, p.Status, p.Decision, p.CreatedAt, p.DecidedAt,
                inspector = p.Inspector!.DisplayName
            }).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("protests")]
    public async Task<IActionResult> CreateProtest(ProtestCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!await context.IsJudicialInspectorAsync(member.Id, ct))
            throw new UnauthorizedAccessException("抗诉须由司法监察员提出。");
        if (string.IsNullOrWhiteSpace(request.Grounds)) throw new DomainRuleException("须载明抗诉事由。");
        var code = await sequence.NextAsync("K", DateTime.UtcNow.Year, ct);
        var protest = new JudicialProtest
        {
            // SequenceService 已返回完整的「K-年份-流水号」。
            Code = code, InspectorId = member.Id,
            Scope = request.Scope, Grounds = request.Grounds, Status = ProtestStatus.Filed
        };
        db.JudicialProtests.Add(protest);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "提出抗诉", "judicial", protest.Code, ClientIp, ClientAgent, ct);
        return Ok(new { protest.Id, protest.Code });
    }

    [HttpPost("protests/{id:int}/review")]
    public async Task<IActionResult> ReviewProtest(int id, ProtestReviewRequest request, CancellationToken ct)
    {
        var actor = await context.RequireBureauAsync(ct);
        var protest = await db.JudicialProtests.FirstOrDefaultAsync(p => p.Id == id, ct)
                      ?? throw new KeyNotFoundException("抗诉不存在。");
        if (protest.Status is ProtestStatus.Upheld or ProtestStatus.Rejected)
            throw new DomainRuleException("抗诉已审议。");
        if (string.IsNullOrWhiteSpace(request.Decision)) throw new DomainRuleException("须载明审议结论。");
        protest.Status = request.Upheld ? ProtestStatus.Upheld : ProtestStatus.Rejected;
        protest.Decision = request.Decision;
        protest.DecidedById = actor.Id;
        protest.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(protest.InspectorId, "抗诉审议结果",
            $"{protest.Code}：{protest.Status}。{request.Decision}", NotificationType.System,
            "protest", protest.Id, ct);
        await audit.WriteAsync(actor.Id, "审议抗诉", "judicial", protest.Code, ClientIp, ClientAgent, ct);
        return Ok(new { protest.Status });
    }

    [HttpGet("recusals")]
    public async Task<IActionResult> Recusals(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        var query = db.RecusalRequests.AsNoTracking().Include(r => r.TargetMember)
            .Include(r => r.RequestedBy).AsQueryable();
        if (!judicial)
            query = query.Where(r => r.TargetMemberId == member.Id || r.RequestedById == member.Id);
        var rows = await query.OrderByDescending(r => r.Id).Take(200).Select(r => new
        {
            r.Id, r.CaseId, r.TargetMemberId, target = r.TargetMember!.DisplayName,
            r.RequestedById, requester = r.RequestedBy!.DisplayName, r.Reason, r.Status,
            r.Decision, r.CreatedAt, r.DecidedAt
        }).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("recusals")]
    public async Task<IActionResult> CreateRecusal(RecusalCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainRuleException("须载明回避理由。");
        if (request.CaseId is not null &&
            !await db.DisciplineCases.AnyAsync(c => c.Id == request.CaseId, ct))
            throw new KeyNotFoundException("案件不存在。");
        var target = await db.Members.FirstOrDefaultAsync(m => m.Id == request.TargetMemberId && m.Status == MemberStatus.Active, ct)
                     ?? throw new DomainRuleException("被申请回避人须为在册会员。");
        var recusal = new RecusalRequest
        {
            CaseId = request.CaseId, TargetMemberId = target.Id, RequestedById = member.Id,
            Reason = request.Reason, Status = RecusalStatus.Requested
        };
        db.RecusalRequests.Add(recusal);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "申请回避", "judicial", $"{target.DisplayName}：{request.Reason}",
            ClientIp, ClientAgent, ct);
        return Ok(new { recusal.Id });
    }

    [HttpPost("recusals/{id:int}/decide")]
    public async Task<IActionResult> DecideRecusal(int id, RecusalDecisionRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var recusal = await db.RecusalRequests.FirstOrDefaultAsync(r => r.Id == id, ct)
                      ?? throw new KeyNotFoundException("回避申请不存在。");
        if (recusal.Status != RecusalStatus.Requested) throw new DomainRuleException("回避申请已处理。");
        var bureau = await context.IsBureauAsync(member.Id, ct);
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        if (!bureau && !judicial) throw new UnauthorizedAccessException("须由司法人员或者中央工作局决定回避。");
        if (recusal.TargetMemberId == member.Id) throw new UnauthorizedAccessException("不得决定自身回避。");
        if (string.IsNullOrWhiteSpace(request.Decision)) throw new DomainRuleException("须载明回避决定。");
        recusal.Status = request.Granted ? RecusalStatus.Granted : RecusalStatus.Denied;
        recusal.Decision = request.Decision;
        recusal.DecidedById = member.Id;
        recusal.DecidedAt = DateTime.UtcNow;
        if (request.Granted && recusal.CaseId is not null)
        {
            var panel = await db.JudicialPanelMembers.FirstOrDefaultAsync(p =>
                p.CaseId == recusal.CaseId && p.MemberId == recusal.TargetMemberId, ct);
            if (panel is not null) panel.IsRecused = true;
        }
        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(recusal.RequestedById, "回避决定",
            $"{recusal.TargetMember?.DisplayName ?? "被申请人"}：{recusal.Decision}", NotificationType.System,
            "recusal", recusal.Id, ct);
        await audit.WriteAsync(member.Id, "决定回避", "judicial", recusal.Decision, ClientIp, ClientAgent, ct);
        return Ok(new { recusal.Status });
    }

    [HttpGet("unwelcome")]
    public async Task<IActionResult> Unwelcome(CancellationToken ct)
    {
        await context.RequireMemberAsync(ct);
        var rows = await db.UnwelcomeListEntries.AsNoTracking().Include(u => u.Member)
            .Where(u => u.IsActive && u.EndAt > DateTime.UtcNow)
            .OrderByDescending(u => u.StartAt).Select(u => new
            {
                u.Id, u.MemberId, member = u.Member!.DisplayName, u.Reason,
                u.StartAt, u.EndAt, u.CaseId
            }).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("unwelcome")]
    public async Task<IActionResult> AddUnwelcome(UnwelcomeCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        if (await context.IsFounderAsync(request.MemberId, ct))
            throw new DomainRuleException("会长、副会长不适用不受欢迎名单。");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainRuleException("须载明列入理由。");
        var entry = new UnwelcomeListEntry
        {
            MemberId = request.MemberId, CaseId = request.CaseId, Reason = request.Reason,
            StartAt = DateTime.UtcNow, EndAt = DateTime.UtcNow.AddMonths(Math.Clamp(request.Months <= 0 ? 12 : request.Months, 1, 60))
        };
        db.UnwelcomeListEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(request.MemberId, "不受欢迎名单",
            $"{entry.StartAt:yyyy-MM-dd} 至 {entry.EndAt:yyyy-MM-dd}：{entry.Reason}",
            NotificationType.System, "unwelcome", entry.Id, ct);
        await audit.WriteAsync(actor.Id, "列入不受欢迎名单", "judicial", request.Reason, ClientIp, ClientAgent, ct);
        return Ok(new { entry.Id, entry.EndAt });
    }

    [HttpDelete("unwelcome/{id:int}")]
    public async Task<IActionResult> RemoveUnwelcome(int id, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var entry = await db.UnwelcomeListEntries.FirstOrDefaultAsync(u => u.Id == id, ct)
                    ?? throw new KeyNotFoundException("名单记录不存在。");
        entry.IsActive = false;
        entry.RemovedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "移出不受欢迎名单", "judicial", entry.Reason, ClientIp, ClientAgent, ct);
        return Ok(new { entry.IsActive });
    }
}
