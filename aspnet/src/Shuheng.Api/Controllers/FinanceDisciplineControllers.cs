// ─────────────────────────────────────────────────────────────
// 文件：FinanceDisciplineControllers.cs
// 说明：资金申请与纪律处分。资金走机关初审、工委会审议、工作局核准、付款四级；申请人不得自审自付。纪律走立案、调查、听证、决定、申诉、结案，除名采用“先封禁、再全员表决”的两阶段程序。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record FundingItemInput(string Item, decimal UnitPrice, decimal Quantity);
public sealed record FundingCreateRequest(int OrgUnitId, string Purpose, decimal Amount,
    IReadOnlyList<FundingItemInput>? Items, string? Basis);
public sealed record FundingOpinionRequest(bool Approve, string? Opinion);
public sealed record FundingPayRequest(string? Method, string? PaidBy);

[Route("api/funding")]
/// <summary>
/// 资金申请与纪律处分。资金走机关初审、工委会审议、工作局核准、付款四级；申请人不得自审自付。纪律走立案、调查、听证、决定、申诉、结案，除名采用“先封禁、再全员表决”的两阶段程序。
/// </summary>
public sealed class FundingController(
    ShuhengDbContext db, MemberContext context, AuditService audit,
    NotificationService notifier, SequenceService sequence,
    OrgHierarchyService hierarchy) : ApiControllerBase
{
    // 中央审议、核准及拨付岗位可跨机关阅卷；其他机关的管理权不是全会财务读取权。
    private Task<bool> IsCommitteeAsync(int id, CancellationToken ct) =>
        context.ActiveAppointments(id).AnyAsync(a => a.Role!.Code == "COMMITTEE_MEMBER", ct);

    private Task<bool> IsBureauHandlerAsync(int id, CancellationToken ct) =>
        context.ActiveAppointments(id).AnyAsync(a => a.Role!.Code == "FOUNDER" ||
            a.Role.Code == "VICE_FOUNDER" || a.Role.Code == "BUREAU_STAFF", ct);

    /// <summary>
    /// 资金或纪律业务：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? scope, [FromQuery] FundingStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var central = await IsCommitteeAsync(member.Id, ct) || await IsBureauHandlerAsync(member.Id, ct);

        var query = db.FundingRequests.AsNoTracking()
            .Include(f => f.Applicant).Include(f => f.OrgUnit).AsQueryable();

        if (scope == "mine")
            query = query.Where(f => f.ApplicantMemberId == member.Id);
        else if (!central)
            query = query.Where(f => f.ApplicantMemberId == member.Id || managed.Contains(f.OrgUnitId));

        if (status is not null) query = query.Where(f => f.Status == status);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(f => f.Id).Skip(skip).Take(take)
            .Select(f => new
            {
                f.Id, f.Code, f.Purpose, f.Amount, f.AmountInWords, f.Status, f.CreatedAt,
                f.PaidAt, applicant = f.Applicant!.DisplayName, orgUnit = f.OrgUnit!.Name,
                f.OrgUnitId
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 资金或纪律业务：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var funding = await db.FundingRequests.AsNoTracking()
            .Include(f => f.Applicant).Include(f => f.OrgUnit)
            .FirstOrDefaultAsync(f => f.Id == id, ct)
            ?? throw new KeyNotFoundException("资金申请不存在。");

        var isCommittee = await IsCommitteeAsync(member.Id, ct);
        var isBureau = await IsBureauHandlerAsync(member.Id, ct);
        if (funding.ApplicantMemberId != member.Id && !isCommittee && !isBureau &&
            !await context.CanManageAsync(member.Id, funding.OrgUnitId, ct))
            throw new UnauthorizedAccessException("无权查看该申请。");

        // 早期样本为 camelCase，控制器历史写入为 PascalCase，票据明细均须正确还原。
        var items = JsonSerializer.Deserialize<List<FundingItemInput>>(funding.ItemsJson, JsonSerializerOptions.Web) ?? [];
        var isFounder = await context.IsFounderAsync(member.Id, ct);
        var isApplicant = funding.ApplicantMemberId == member.Id;
        var canOrgApprove = !isApplicant && funding.Status == FundingStatus.Submitted &&
                            (isFounder || await context.CanManageAsync(member.Id, funding.OrgUnitId, ct));
        var canCommitteeApprove = !isApplicant && funding.Status == FundingStatus.OrgApproved && (isFounder || isCommittee);
        var canBureauApprove = !isApplicant && funding.Status == FundingStatus.CommitteeApproved && isBureau;
        var canPay = !isApplicant && funding.Status == FundingStatus.Approved && isBureau;

        return Ok(new
        {
            funding.Id, funding.Code, funding.Purpose, funding.Amount, funding.AmountInWords,
            funding.Basis, funding.Status, funding.CreatedAt,
            applicant = funding.Applicant?.DisplayName,
            orgUnit = funding.OrgUnit?.Name,
            funding.OrgUnitId,
            items = items.Select(i => new
            {
                i.Item, i.UnitPrice, i.Quantity, subtotal = i.UnitPrice * i.Quantity
            }),
            funding.OrgOpinion, funding.CommitteeOpinion, funding.BureauOpinion,
            funding.PaymentMethod, funding.PaidAt, funding.PaidBy,
            canOrgApprove, canCommitteeApprove, canBureauApprove, canPay,
            canWithdraw = funding.ApplicantMemberId == member.Id &&
                          funding.Status is FundingStatus.Submitted or FundingStatus.OrgApproved or FundingStatus.CommitteeApproved
        });
    }

    /// <summary>
    /// 资金或纪律业务：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(FundingCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Purpose)) throw new DomainRuleException("资金事由不可为空。");
        var fundingOrg = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.OrgUnitId && u.IsActive, ct)
                          ?? throw new DomainRuleException("申请机关不存在或已停用。");
        if (fundingOrg.Type.IsGovernanceBody())
            throw new DomainRuleException("大会、常委会与审计席不办理资金申请；请选择常设业务机关。");
        if (!await context.CanManageAsync(member.Id, request.OrgUnitId, ct) &&
            !await context.IsFounderAsync(member.Id, ct))
            throw new UnauthorizedAccessException("仅本机关管理员可提出资金申请。");
        if (request.Amount <= 0) throw new DomainRuleException("金额应大于零。");
        if (request.Amount > 10_000_000m) throw new DomainRuleException("单笔申请金额不得超过一千万元。");
        if (request.Amount != decimal.Round(request.Amount, 2)) throw new DomainRuleException("申请金额最多保留两位小数。");

        var items = request.Items ?? [];
        if (items.Count > 100) throw new DomainRuleException("费用明细不得超过一百项。");
        if (items.Any(i => i == null || string.IsNullOrWhiteSpace(i.Item)))
            throw new DomainRuleException("费用明细项目不可为空。");
        if (items.Any(i => i.UnitPrice < 0 || i.Quantity <= 0))
            throw new DomainRuleException("费用明细单价不可为负，数量应大于零。");
        decimal sum;
        try { sum = items.Sum(i => i.UnitPrice * i.Quantity); }
        catch (OverflowException) { throw new DomainRuleException("费用明细数值过大，请核对单价及数量。"); }
        if (items.Count > 0 && Math.Round(sum, 2) != Math.Round(request.Amount, 2))
            throw new DomainRuleException($"明细小计 {sum:0.00} 与申请金额 {request.Amount:0.00} 不符。");

        var year = DateTime.UtcNow.Year;
        var codePrefix = $"F-{year}-";
        var existingCodes = await db.FundingRequests.AsNoTracking()
            .Where(f => f.Code.StartsWith(codePrefix))
            .Select(f => f.Code)
            .ToListAsync(ct);
        var existingSerial = existingCodes
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync("F", year, existingSerial, ct);
        var code = await sequence.NextAsync("F", year, ct);

        var funding = new FundingRequest
        {
            Code = code,
            ApplicantMemberId = member.Id,
            OrgUnitId = request.OrgUnitId,
            Purpose = request.Purpose,
            Amount = request.Amount,
            AmountInWords = MoneyInWords.ToChinese(request.Amount),
            ItemsJson = JsonSerializer.Serialize(items),
            Basis = request.Basis ?? "",
            Status = FundingStatus.Submitted
        };

        db.FundingRequests.Add(funding);
        await db.SaveChangesAsync(ct);

        await notifier.NotifyOrgUnitAdminsAsync(request.OrgUnitId, "资金申请待审",
            $"{funding.Code}：{request.Purpose}，金额 {request.Amount:0.00} 元。",
            NotificationType.Finance, "funding", funding.Id, ct);

        await audit.WriteAsync(member.Id, "提出资金申请", "finance",
            $"{funding.Code} {request.Amount:0.00}", ClientIp, ClientAgent, ct);

        return Ok(new { funding.Id, funding.Code, funding.AmountInWords });
    }

    /// <summary>
    /// 资金或纪律业务：机关初审，校验管辖、申请人回避与当前环节。
    /// </summary>
    [HttpPost("{id:int}/org-approve")]
    public async Task<IActionResult> OrgApprove(int id, FundingOpinionRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        var funding = await db.FundingRequests.FirstOrDefaultAsync(f => f.Id == id, ct)
                      ?? throw new KeyNotFoundException("资金申请不存在。");

        if (!await context.IsFounderAsync(actor.Id, ct) &&
            !await context.CanManageAsync(actor.Id, funding.OrgUnitId, ct))
            throw new UnauthorizedAccessException("须由申请机关管理员初审。");
        if (funding.Status != FundingStatus.Submitted) throw new DomainRuleException("该申请不在机关初审阶段。");
        if (funding.ApplicantMemberId == actor.Id)
            throw new DomainRuleException("不得审批本人提出之资金申请。");

        funding.OrgOpinion = request.Opinion ?? "";
        funding.Status = request.Approve ? FundingStatus.OrgApproved : FundingStatus.Rejected;
        funding.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(funding.ApplicantMemberId, "资金申请机关初审结果",
            $"{funding.Code} {(request.Approve ? "已通过机关初审" : "未通过机关初审")}。{funding.OrgOpinion}",
            NotificationType.Finance, "funding", funding.Id, ct);

        await audit.WriteAsync(actor.Id, "资金初审", "finance", $"{funding.Code}：{funding.Status}",
            ClientIp, ClientAgent, ct);
        return Ok(new { funding.Status });
    }

    /// <summary>
    /// 资金或纪律业务：工委会审议，校验委员身份、回避与前一环节。
    /// </summary>
    [HttpPost("{id:int}/committee-approve")]
    public async Task<IActionResult> CommitteeApprove(int id, FundingOpinionRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var funding = await db.FundingRequests.FirstOrDefaultAsync(f => f.Id == id, ct)
                      ?? throw new KeyNotFoundException("资金申请不存在。");

        if (!await context.IsFounderAsync(actor.Id, ct) && !await IsCommitteeAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("须由委员会成员审核资金申请。");
        if (funding.Status != FundingStatus.OrgApproved)
            throw new DomainRuleException("须先经机关初审通过。");
        if (funding.ApplicantMemberId == actor.Id)
            throw new DomainRuleException("不得审批本人提出之资金申请。");

        funding.CommitteeOpinion = request.Opinion ?? "";
        funding.Status = request.Approve ? FundingStatus.CommitteeApproved : FundingStatus.Rejected;
        funding.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(funding.ApplicantMemberId, "资金申请委员会审核结果",
            $"{funding.Code} {(request.Approve ? "已通过委员会审核" : "未通过委员会审核")}。{funding.CommitteeOpinion}",
            NotificationType.Finance, "funding", funding.Id, ct);

        await audit.WriteAsync(actor.Id, "资金委员会审核", "finance", $"{funding.Code}：{funding.Status}",
            ClientIp, ClientAgent, ct);
        return Ok(new { funding.Status });
    }

    /// <summary>
    /// 资金或纪律业务：工作局核准，校验席位、回避与前一环节。
    /// </summary>
    [HttpPost("{id:int}/bureau-approve")]
    public async Task<IActionResult> BureauApprove(int id, FundingOpinionRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (!await IsBureauHandlerAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("须由工作局成员核准资金申请。");
        var funding = await db.FundingRequests.FirstOrDefaultAsync(f => f.Id == id, ct)
                      ?? throw new KeyNotFoundException("资金申请不存在。");

        if (funding.Status != FundingStatus.CommitteeApproved)
            throw new DomainRuleException("须先经委员会审核通过。");
        if (funding.ApplicantMemberId == actor.Id)
            throw new DomainRuleException("不得核准本人提出之资金申请。");

        funding.BureauOpinion = request.Opinion ?? "";
        funding.Status = request.Approve ? FundingStatus.Approved : FundingStatus.Rejected;
        funding.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(funding.ApplicantMemberId, "资金申请工作局核准结果",
            $"{funding.Code} {(request.Approve ? "已核准" : "未核准")}。{funding.BureauOpinion}",
            NotificationType.Finance, "funding", funding.Id, ct);

        await audit.WriteAsync(actor.Id, "资金工作局核准", "finance", $"{funding.Code}：{funding.Status}",
            ClientIp, ClientAgent, ct);
        return Ok(new { funding.Status });
    }

    /// <summary>
    /// 资金或纪律业务：撤回，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/withdraw")]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var funding = await db.FundingRequests.FirstOrDefaultAsync(f => f.Id == id, ct)
                      ?? throw new KeyNotFoundException("资金申请不存在。");
        if (funding.ApplicantMemberId != member.Id && !await context.IsFounderAsync(member.Id, ct))
            throw new UnauthorizedAccessException("仅申请人可撤回资金申请。");
        if (funding.Status is not (FundingStatus.Submitted or FundingStatus.OrgApproved or FundingStatus.CommitteeApproved))
            throw new DomainRuleException("仅审批中的资金申请可撤回。");

        funding.Status = FundingStatus.Withdrawn;
        funding.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "撤回资金申请", "finance", funding.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 登记对外拨付凭据，不改变会员预存款；经办人只取当前登录会员，不采信客户端传入的姓名。
    /// </summary>
    [HttpPost("{id:int}/pay")]
    public async Task<IActionResult> Pay(int id, FundingPayRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var funding = await db.FundingRequests.FirstOrDefaultAsync(f => f.Id == id, ct)
                      ?? throw new KeyNotFoundException("资金申请不存在。");
        if (!await IsBureauHandlerAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("须由工作局成员办理拨付。");

        if (funding.Status != FundingStatus.Approved) throw new DomainRuleException("须经三级核准后方可付款。");
        if (funding.ApplicantMemberId == actor.Id)
            throw new DomainRuleException("不得为本人提出之资金申请办理拨付。");

        if (string.IsNullOrWhiteSpace(request.Method)) throw new DomainRuleException("须填写拨付方式。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        funding.Status = FundingStatus.Paid;
        funding.PaymentMethod = request.Method.Trim();
        funding.PaidBy = actor.DisplayName;
        funding.PaidAt = DateTime.UtcNow;
        funding.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(funding.ApplicantMemberId, "资金已拨付",
            $"{funding.Code} 金额 {funding.Amount:0.00} 元已拨付（{funding.PaymentMethod}）。",
            NotificationType.Finance, "funding", funding.Id, ct);

        await audit.WriteAsync(actor.Id, "资金拨付", "finance",
            $"{funding.Code} {funding.Amount:0.00}", ClientIp, ClientAgent, ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true });
    }
}

public sealed record DisciplineReportRequest(int? SubjectMemberId, string? SubjectHandle,
    DisciplineType Type, string Summary, string? Evidence, bool Anonymous);

public sealed record DisciplineInvestigateRequest(int InvestigatorId);
public sealed record DisciplineHearingRequest(DateTime HearingAt);
public sealed record DisciplineDecisionRequest(SanctionType SanctionType, string Decision, string? Basis);
public sealed record AppealRequest(string Content);
public sealed record AppealReviewRequest(bool Accept, string? Decision);

/// <summary>
/// 纪律处分。立案、调查、听证、决定、申诉、复核与结案按状态机推进；
/// 除名必须先封禁再提交全员表决，申诉由未参与原决定的机关复核。
/// </summary>
[Route("api/discipline")]
public sealed class DisciplineController(
    ShuhengDbContext db, MemberContext context, AuditService audit,
    NotificationService notifier, SequenceService sequence) : ApiControllerBase
{
    /// <summary>
    /// 资金或纪律业务：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? scope, [FromQuery] DisciplineStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var query = db.DisciplineCases.AsNoTracking().Include(c => c.Subject).AsQueryable();
        if (scope == "mine")
            query = query.Where(c => c.SubjectMemberId == member.Id || c.ComplainantId == member.Id);
        else if (!isAdmin)
            query = query.Where(c => c.SubjectMemberId == member.Id || c.ComplainantId == member.Id);

        if (status is not null) query = query.Where(c => c.Status == status);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(c => c.Id).Skip(skip).Take(take)
            .Select(c => new
            {
                c.Id, c.Code, c.Type, c.Status, c.Summary, c.SanctionType, c.CreatedAt, c.DecidedAt,
                subject = c.Subject!.DisplayName, c.SubjectMemberId
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 资金或纪律业务：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var caseFile = await db.DisciplineCases.AsNoTracking()
            .Include(c => c.Subject).Include(c => c.Appeals).ThenInclude(a => a.Member)
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new KeyNotFoundException("案件不存在。");

        if (!isAdmin && caseFile.SubjectMemberId != member.Id && caseFile.ComplainantId != member.Id)
            throw new UnauthorizedAccessException("无权查看该案件。");

        var canAdjudicate = await context.IsFounderAsync(member.Id, ct) ||
                            await db.Appointments.AsNoTracking().AnyAsync(a =>
                                a.MemberId == member.Id && a.RevokedAt == null &&
                                (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                                (a.Role!.Code == "COMMITTEE_MEMBER" || a.Role.Code == "SECRETARY"), ct);

        return Ok(new
        {
            caseFile.Id, caseFile.Code, caseFile.Type, caseFile.Status, caseFile.Summary,
            caseFile.Evidence, caseFile.SanctionType, caseFile.Decision, caseFile.DecisionBasis,
            caseFile.HearingAt, caseFile.DecidedAt, caseFile.CreatedAt,
            canAdjudicate,
            subject = caseFile.Subject?.DisplayName,
            caseFile.SubjectMemberId,
            complainant = caseFile.IsAnonymousComplainant ? "匿名" : caseFile.ComplainantHandle,
            appeals = caseFile.Appeals.Select(a => new
            {
                a.Id, a.Content, a.Status, a.Decision, a.CreatedAt, a.DecidedAt,
                by = a.Member?.DisplayName
            })
        });
    }

    /// <summary>
    /// 资金或纪律业务：立案，校验证据、管辖与重复立案。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Report(DisciplineReportRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("仅现任会员可提出纪律案件。");

        var subjectId = request.SubjectMemberId;
        if (subjectId is null && !string.IsNullOrWhiteSpace(request.SubjectHandle))
        {
            var subject = await db.Members.FirstOrDefaultAsync(m => m.Handle == request.SubjectHandle, ct)
                          ?? throw new DomainRuleException("被举报之会内称谓不存在。");
            subjectId = subject.Id;
        }

        if (subjectId is null) throw new DomainRuleException("须指明被举报人。");
        var subjectMember = await db.Members.FirstOrDefaultAsync(m => m.Id == subjectId && m.Status != MemberStatus.Deleted, ct)
                            ?? throw new DomainRuleException("被举报之会员不存在。");
        subjectId = subjectMember.Id;
        if (subjectId == member.Id && request.Type != DisciplineType.SelfComplaint)
            throw new DomainRuleException("对自身之陈述应选择自诉。");
        if (string.IsNullOrWhiteSpace(request.Summary)) throw new DomainRuleException("请叙明事实。");

        var disciplineYear = DateTime.UtcNow.Year;
        var disciplinePrefix = $"D-{disciplineYear}-";
        var disciplineCodes = await db.DisciplineCases.AsNoTracking()
            .Where(c => c.Code.StartsWith(disciplinePrefix)).Select(c => c.Code).ToListAsync(ct);
        var disciplineSerial = disciplineCodes
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync("D", disciplineYear, disciplineSerial, ct);
        var code = await sequence.NextAsync("D", disciplineYear, ct);
        var caseFile = new DisciplineCase
        {
            Code = code,
            Type = request.Type,
            SubjectMemberId = subjectId.Value,
            ComplainantId = member.Id,
            ComplainantHandle = request.Anonymous ? "" : member.Handle,
            IsAnonymousComplainant = request.Anonymous,
            Summary = request.Summary,
            Evidence = request.Evidence ?? "",
            Status = DisciplineStatus.Filed
        };

        db.DisciplineCases.Add(caseFile);
        await db.SaveChangesAsync(ct);

        var judges = await db.Members.Where(m => m.Status == MemberStatus.Active &&
                                                 m.Appointments.Any(a => a.RevokedAt == null &&
                                                     (a.Role!.Code == "COMMITTEE_MEMBER" || a.Role.Code == "SECRETARY")))
            .Select(m => m.Id).ToListAsync(ct);

        foreach (var judgeId in judges)
            await notifier.SendAsync(judgeId, "新纪律案件",
                $"{caseFile.Code}：{request.Summary}", NotificationType.System, "discipline", caseFile.Id, ct);

        await audit.WriteAsync(member.Id, "提出纪律案件", "member",
            $"{caseFile.Code}（{request.Type}）", ClientIp, ClientAgent, ct);

        return Ok(new { caseFile.Id, caseFile.Code });
    }

    /// <summary>
    /// 资金或纪律业务：调查，记录调查材料与结论。
    /// </summary>
    [HttpPost("{id:int}/investigate")]
    public async Task<IActionResult> Investigate(int id, DisciplineInvestigateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        await EnsureJudicialAsync(actor.Id, ct);
        var caseFile = await db.DisciplineCases.FirstOrDefaultAsync(c => c.Id == id, ct)
                       ?? throw new KeyNotFoundException("案件不存在。");
        if (caseFile.Status is DisciplineStatus.Decided or DisciplineStatus.Closed or DisciplineStatus.Appealed)
            throw new DomainRuleException("案件已决、已进入申诉或已结案，不再调查。");
        if (caseFile.Status == DisciplineStatus.Hearing)
            throw new DomainRuleException("案件已进入听证，不得退回调查。");
        if (!await db.Members.AnyAsync(m => m.Id == request.InvestigatorId && m.Status == MemberStatus.Active, ct))
            throw new DomainRuleException("调查人不存在或不是现任会员。");
        if (request.InvestigatorId == caseFile.SubjectMemberId ||
            request.InvestigatorId == caseFile.ComplainantId)
            throw new DomainRuleException("案件当事人或举报人不得担任调查人。");

        caseFile.Status = DisciplineStatus.Investigating;
        caseFile.InvestigatorId = request.InvestigatorId;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(request.InvestigatorId, "指派调查",
            $"您受指派调查 {caseFile.Code}。", NotificationType.System, "discipline", caseFile.Id, ct);
        await audit.WriteAsync(actor.Id, "指派调查", "admin", caseFile.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 资金或纪律业务：听证，记录陈述、申辩与到场人员。
    /// </summary>
    [HttpPost("{id:int}/hearing")]
    public async Task<IActionResult> Hearing(int id, DisciplineHearingRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        await EnsureJudicialAsync(actor.Id, ct);
        var caseFile = await db.DisciplineCases.FirstOrDefaultAsync(c => c.Id == id, ct)
                       ?? throw new KeyNotFoundException("案件不存在。");
        if (caseFile.Status is DisciplineStatus.Decided or DisciplineStatus.Closed or DisciplineStatus.Appealed)
            throw new DomainRuleException("案件已决、已进入申诉或已结案，不能再定听证。");
        if (caseFile.Status == DisciplineStatus.Filed)
            throw new DomainRuleException("须先指派调查，再定听证。");
        if (request.HearingAt <= DateTime.UtcNow)
            throw new DomainRuleException("听证时间应晚于当前时间。");

        caseFile.Status = DisciplineStatus.Hearing;
        caseFile.HearingAt = request.HearingAt;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(caseFile.SubjectMemberId, "听证通知",
            $"{caseFile.Code} 定于 {request.HearingAt:yyyy-MM-dd HH:mm} 听证，您有陈述与申辩之权。",
            NotificationType.System, "discipline", caseFile.Id, ct);

        await audit.WriteAsync(actor.Id, "定听证", "admin", $"{caseFile.Code}：{request.HearingAt:yyyy-MM-dd HH:mm}",
            ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 资金或纪律业务：作出决定，校验参与人回避、表决结果与当前环节。
    /// </summary>
    [HttpPost("{id:int}/decide")]
    public async Task<IActionResult> Decide(int id, DisciplineDecisionRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        await EnsureJudicialAsync(actor.Id, ct);
        var caseFile = await db.DisciplineCases.Include(c => c.Subject)
                            .FirstOrDefaultAsync(c => c.Id == id, ct)
                        ?? throw new KeyNotFoundException("案件不存在。");

        if (caseFile.Status is DisciplineStatus.Decided or DisciplineStatus.Closed or DisciplineStatus.Appealed)
            throw new DomainRuleException("案件已决、已进入申诉或已结案，不能再次作出决定。");
        if (caseFile.Status == DisciplineStatus.Filed)
            throw new DomainRuleException("须先完成调查或听证，才能作出处分决定。");
        if (request.SanctionType == SanctionType.Expulsion)
        {
            if (caseFile.Status != DisciplineStatus.Hearing || caseFile.HearingAt is null)
                throw new DomainRuleException("除名须经听证程序；请先定听证并完成陈述申辩。");
            if (caseFile.HearingAt > DateTime.UtcNow)
                throw new DomainRuleException("听证尚未举行，不能径行作出除名决定。");
        }
        else if (caseFile.Status == DisciplineStatus.Hearing && caseFile.HearingAt > DateTime.UtcNow)
        {
            throw new DomainRuleException("听证尚未举行，不能提前作出决定。");
        }
        if (string.IsNullOrWhiteSpace(request.Decision)) throw new DomainRuleException("须载明决定。");
        if (await context.IsFounderAsync(caseFile.SubjectMemberId, ct) &&
            !await context.IsFounderAsync(actor.Id, ct))
            throw new DomainRuleException("会长之身份依纲要超然，不受一般处分；如需处理请依罢免程序办理。");
        if (actor.Id == caseFile.SubjectMemberId || actor.Id == caseFile.ComplainantId ||
            actor.Id == caseFile.InvestigatorId)
            throw new UnauthorizedAccessException("案件当事人、举报人或调查人不得自任裁判。");

        // 取号会触发流水保存；必须在修改案件/会员状态之前完成，避免流水保存把未完成的案件状态提前落库。
        var proposalCode = request.SanctionType == SanctionType.Expulsion
            ? await NextProposalCodeAsync(ct)
            : null;

        caseFile.SanctionType = request.SanctionType;
        caseFile.Decision = request.Decision;
        caseFile.DecisionBasis = request.Basis ?? "";
        caseFile.Status = DisciplineStatus.Decided;
        caseFile.DecidedAt = DateTime.UtcNow;

        if (caseFile.Subject is not null)
        {
            switch (request.SanctionType)
            {
                case SanctionType.Suspension:
                    caseFile.Subject.Status = MemberStatus.Suspended;
                    break;
                case SanctionType.Expulsion:
                    // 两阶段除名：纪律决定先封禁，再交全体会员线上表决；表决通过才正式除名。
                    caseFile.Subject.Status = MemberStatus.Banned;
                    await OpenExpulsionVoteAsync(caseFile, actor.Id, ct, proposalCode);
                    break;
            }
        }

        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(caseFile.SubjectMemberId, "纪律决定",
            $"{caseFile.Code} 决定：{request.Decision}（{request.SanctionType}）。如有不服，可于收到后十五日内申诉。",
            NotificationType.System, "discipline", caseFile.Id, ct);

        await audit.WriteAsync(actor.Id, "作出纪律决定", "admin",
            $"{caseFile.Code}：{request.SanctionType}", ClientIp, ClientAgent, ct);

        return Ok(new { ok = true });
    }

    /// <summary>纪律调查、听证、裁决与申诉复审属工作委员会司法职权，一般管理员不得代行。</summary>
    private async Task EnsureJudicialAsync(int memberId, CancellationToken ct)
    {
        if (await context.IsFounderAsync(memberId, ct)) return;
        var judicial = await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            (a.Role!.Code == "COMMITTEE_MEMBER" || a.Role.Code == "SECRETARY"), ct);
        if (!judicial)
            throw new UnauthorizedAccessException("纪律调查、听证与裁决属工作委员会职权。");
    }

    /// <summary>除名第二阶段：将案件转为全体会员线上表决，通过后由 VotesController 落库。</summary>
    private async Task OpenExpulsionVoteAsync(DisciplineCase caseFile, int actorId, CancellationToken ct,
        string? proposalCode = null)
    {
        if (caseFile.Subject is null) return;

        var alreadyVoting = await db.Proposals.AnyAsync(p =>
            p.Type == ProposalType.Sanction && p.TargetMemberId == caseFile.SubjectMemberId &&
            p.Status == ProposalStatus.Voting, ct);
        if (alreadyVoting)
            throw new DomainRuleException("该会员已有进行中的除名表决，不能重复发起。");

        var code = proposalCode ?? await NextProposalCodeAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var proposal = new Proposal
        {
            Code = code,
            Title = $"除名表决：{caseFile.Subject.DisplayName}",
            Body = $"纪律案件 {caseFile.Code} 经听证后认定应予除名，依纲要提交全体会员表决。\n\n决定：{caseFile.Decision}",
            Type = ProposalType.Sanction,
            Status = ProposalStatus.Voting,
            ProposerId = actorId,
            TargetMemberId = caseFile.SubjectMemberId,
            TargetSanction = SanctionType.Expulsion,
            RequiresAssent = false,
            DecisionNote = caseFile.DecisionBasis
        };
        db.Proposals.Add(proposal);
        await db.SaveChangesAsync(ct);

        var hoursText = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "vote.removal_hours").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var hours = int.TryParse(hoursText, out var configured) && configured is > 0 and <= 720 ? configured : 72;
        var totalEligible = await db.Members.CountAsync(m => m.Status == MemberStatus.Active, ct);

        var vote = new Vote
        {
            Title = proposal.Title,
            Description = proposal.Body,
            Type = VoteType.Proposal,
            Threshold = VoteThreshold.SimpleMajority,
            Scope = VoteScope.AllMembers,
            QuorumRatio = 0.5m,
            Deadline = DateTime.UtcNow.AddHours(hours),
            InitiatedByMemberId = actorId,
            IsAnonymous = true,
            RelatedType = "proposal",
            RelatedId = proposal.Id,
            TotalEligible = totalEligible
        };
        vote.Options.Add(new VoteOption { Text = "赞成除名", Value = "yes", SortOrder = 1 });
        vote.Options.Add(new VoteOption { Text = "反对除名", Value = "no", SortOrder = 2 });
        vote.Options.Add(new VoteOption { Text = "弃权", Value = "abstain", SortOrder = 3 });
        db.Votes.Add(vote);
        await db.SaveChangesAsync(ct);

        proposal.VoteId = vote.Id;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await notifier.SendAsync(caseFile.SubjectMemberId, "除名表决已启动",
            $"纪律案件 {caseFile.Code} 已提交全体会员表决，截止 {vote.Deadline:yyyy-MM-dd HH:mm}。您可依程序陈述。",
            NotificationType.Vote, "proposal", proposal.Id, ct);
    }

    /// <summary>
    /// 资金或纪律业务：关闭并进入终态，终态不可倒回。
    /// </summary>
    [HttpPost("{id:int}/close")]
    public async Task<IActionResult> Close(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        await EnsureJudicialAsync(actor.Id, ct);
        var caseFile = await db.DisciplineCases.FirstOrDefaultAsync(c => c.Id == id, ct)
                       ?? throw new KeyNotFoundException("案件不存在。");
        if (caseFile.Status == DisciplineStatus.Closed)
            throw new DomainRuleException("案件已经结案，不能重复结案。");
        if (caseFile.Status != DisciplineStatus.Decided)
            throw new DomainRuleException("仅已作出决定之案件可以结案；申诉中案件应先完成复审。");
        if (caseFile.SanctionType == SanctionType.Expulsion &&
            await db.Proposals.AnyAsync(p => p.Type == ProposalType.Sanction &&
                                             p.TargetMemberId == caseFile.SubjectMemberId &&
                                             p.Status == ProposalStatus.Voting, ct))
            throw new DomainRuleException("除名表决仍在进行，须待全体会员表决结束后方可结案。");

        caseFile.Status = DisciplineStatus.Closed;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "结案", "admin", caseFile.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 资金或纪律业务：申诉，校验期限、原决定与申诉人。
    /// </summary>
    [HttpPost("{id:int}/appeal")]
    public async Task<IActionResult> Appeal(int id, AppealRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var caseFile = await db.DisciplineCases.Include(c => c.Appeals).FirstOrDefaultAsync(c => c.Id == id, ct)
                       ?? throw new KeyNotFoundException("案件不存在。");

        if (caseFile.SubjectMemberId != member.Id)
            throw new UnauthorizedAccessException("仅受处罚人可申诉。");
        if (caseFile.Status != DisciplineStatus.Decided)
            throw new DomainRuleException("案件未决或已进入申诉程序。");
        if (await db.Proposals.AnyAsync(p => p.Type == ProposalType.Sanction &&
                                             p.TargetMemberId == caseFile.SubjectMemberId &&
                                             p.Status == ProposalStatus.Voting, ct))
            throw new DomainRuleException("除名表决正在进行，须待全体会员表决结束后再行申诉。");
        if (caseFile.DecidedAt is not null && caseFile.DecidedAt.Value.AddDays(15) < DateTime.UtcNow)
            throw new DomainRuleException("申诉期限已过（决定后十五日内）。");
        if (string.IsNullOrWhiteSpace(request.Content))
            throw new DomainRuleException("请叙明申诉理由。");
        if (caseFile.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("已有待复审之申诉，不能重复提出。");

        var appeal = new Appeal { CaseId = id, MemberId = member.Id, Content = request.Content };
        db.Appeals.Add(appeal);
        caseFile.Status = DisciplineStatus.Appealed;
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "提出申诉", "member", caseFile.Code, ClientIp, ClientAgent, ct);
        return Ok(new { appeal.Id });
    }

    /// <summary>
    /// 资金或纪律业务：列出待处理申诉，供纪律机关集中查看。
    /// </summary>
    [HttpGet("appeals")]
    public async Task<IActionResult> PendingAppeals(CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (!await context.IsAdministrativeAsync(actor.Id, ct) && !await context.IsJudicialAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("只有纪律机关可以查看申诉。");

        var rows = await db.Appeals.AsNoTracking()
            .Include(a => a.Case).Include(a => a.Member)
            .Where(a => a.Status == AppealStatus.Pending)
            .OrderBy(a => a.Id)
            .Select(a => new
            {
                a.Id, a.CaseId,
                caseCode = a.Case!.Code,
                originalDecision = a.Case!.Decision,
                a.MemberId,
                memberName = a.Member!.DisplayName,
                a.Content, a.Status, a.CreatedAt
            })
            .ToListAsync(ct);
        return Ok(rows);
    }

    /// <summary>
    /// 资金或纪律业务：复核申诉，原办案人员回避。
    /// </summary>
    [HttpPost("appeals/{id:int}/review")]
    public async Task<IActionResult> ReviewAppeal(int id, AppealReviewRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        await EnsureJudicialAsync(actor.Id, ct);
        var appeal = await db.Appeals.Include(a => a.Case).FirstOrDefaultAsync(a => a.Id == id, ct)
                     ?? throw new KeyNotFoundException("申诉不存在。");
        if (appeal.Status != AppealStatus.Pending)
            throw new DomainRuleException("该申诉已复审，不能重复处理。");
        if (string.IsNullOrWhiteSpace(request.Decision))
            throw new DomainRuleException("请载明复审结论。");
        if (appeal.Case is not null &&
            (actor.Id == appeal.Case.SubjectMemberId || actor.Id == appeal.Case.ComplainantId ||
             actor.Id == appeal.Case.InvestigatorId))
            throw new UnauthorizedAccessException("案件当事人、举报人或调查人不得复审本人参与之案件。");

        appeal.Status = request.Accept ? AppealStatus.Accepted : AppealStatus.Rejected;
        appeal.Decision = request.Decision ?? "";
        appeal.ReviewedByMemberId = actor.Id;
        appeal.DecidedAt = DateTime.UtcNow;

        if (appeal.Case is not null)
        {
            if (request.Accept)
            {
                appeal.Case.Status = DisciplineStatus.Closed;
                var subject = await db.Members.FirstOrDefaultAsync(m => m.Id == appeal.Case.SubjectMemberId, ct);
                if (subject is not null && subject.Status is MemberStatus.Suspended or MemberStatus.Banned or MemberStatus.Expelled)
                {
                    // 只有本案是唯一生效处分时才恢复在册，避免撤销一案却放行另一案之停权。
                    var otherActiveSanction = await db.DisciplineCases.AnyAsync(c =>
                        c.Id != appeal.Case.Id && c.SubjectMemberId == subject.Id &&
                        c.Status != DisciplineStatus.Closed &&
                        (c.SanctionType == SanctionType.Suspension || c.SanctionType == SanctionType.Expulsion), ct);
                    var pendingExpulsionVote = await db.Proposals.AnyAsync(p =>
                        p.Type == ProposalType.Sanction && p.TargetMemberId == subject.Id &&
                        p.Status == ProposalStatus.Voting, ct);
                    if (!otherActiveSanction && !pendingExpulsionVote)
                        subject.Status = MemberStatus.Active;
                }
            }
            else
            {
                // 申诉不成立时回到「已决定」，主持人仍可依程序结案。
                appeal.Case.Status = DisciplineStatus.Decided;
            }
        }

        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(appeal.MemberId, "申诉结果",
            $"申诉{(request.Accept ? "成立" : "不成立")}。{appeal.Decision}",
            NotificationType.System, "appeal", appeal.Id, ct);

        await audit.WriteAsync(actor.Id, "复审申诉", "admin",
            $"{appeal.Id}：{appeal.Status}", ClientIp, ClientAgent, ct);

        return Ok(new { appeal.Status });
    }

    private async Task<string> NextProposalCodeAsync(CancellationToken ct)
    {
        var year = DateTime.UtcNow.Year;
        var prefix = $"P-{year}-";
        var existing = await db.Proposals.AsNoTracking()
            .Where(p => p.Code.StartsWith(prefix)).Select(p => p.Code).ToListAsync(ct);
        var max = existing
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync("P", year, max, ct);
        return await sequence.NextAsync("P", year, ct);
    }
}



