// ─────────────────────────────────────────────────────────────
// 文件：ApplicationsController.cs
// 说明：入会申请与审批链。普通会员、护航人员不落机关；机构成员在最终批准后写入目标机关。审批只能由当前环节的管辖机关或会长推进，最终通过时刷新 JoinedAt，避免把待审期计入会龄。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record DecideRequest(int StepId, bool Approve, string? Remark);

/// <summary>
/// 入会申请与审批链。普通会员、护航人员不落机关；机构成员在最终批准后写入目标机关。审批只能由当前环节的管辖机关或会长推进，最终通过时刷新 JoinedAt，避免把待审期计入会龄。
/// </summary>
public sealed class ApplicationsController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    AuditService audit,
    NotificationService notifier) : ApiControllerBase
{
    /// <summary>
    /// 入会申请：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string scope = "mine", [FromQuery] string? status = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var query = db.MembershipApplications.AsNoTracking()
            .Include(a => a.Applicant).Include(a => a.TargetOrgUnit).AsQueryable();

        if (scope.Equals("inbox", StringComparison.OrdinalIgnoreCase))
        {
            var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
            if (!isAdmin) throw new UnauthorizedAccessException("仅管理员可查看待审批申请。");

            var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
            var isFounder = await context.IsFounderAsync(member.Id, ct);
            query = query.Where(a => a.Status == ApplicationStatus.Pending &&
                                     (isFounder || a.Steps.Any(s => s.Decision == ApprovalDecision.Pending &&
                                                                    managed.Contains(s.OrgUnitId))));
        }
        else if (scope.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (!await context.IsAdministrativeAsync(member.Id, ct))
                throw new UnauthorizedAccessException("仅管理员可查看全部申请。");
        }
        else
        {
            query = query.Where(a => a.ApplicantMemberId == member.Id);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ApplicationStatus>(status, true, out var parsed))
            query = query.Where(a => a.Status == parsed);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(a => a.CreatedAt).Skip(skip).Take(take)
            .Select(a => new
            {
                a.Id,
                applicant = a.Applicant!.DisplayName,
                handle = a.Applicant.Handle,
                category = a.Category,
                categoryLabel = Labels.Of(a.Category),
                targetOrgUnit = a.TargetOrgUnit != null ? a.TargetOrgUnit.Name : null,
                a.Status,
                statusLabel = Labels.Of(a.Status),
                a.CreatedAt,
                steps = a.Steps.Count,
                pendingSteps = a.Steps.Count(s => s.Decision == ApprovalDecision.Pending)
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 入会申请：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var application = await db.MembershipApplications.AsNoTracking()
            .Include(a => a.Applicant).Include(a => a.TargetOrgUnit)
            .Include(a => a.Steps).ThenInclude(s => s.OrgUnit)
            .FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new KeyNotFoundException("申请不存在。");

        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        if (application.ApplicantMemberId != member.Id && !isAdmin)
            throw new UnauthorizedAccessException("无权查看该申请。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        // 只能处理当前最前一序；若最前一序不在本人管辖，则不得越过它直接批后一序。
        var firstPending = application.Steps.Where(s => s.Decision == ApprovalDecision.Pending)
            .OrderBy(s => s.Order).FirstOrDefault();
        var myStep = firstPending is not null && managed.Contains(firstPending.OrgUnitId) ? firstPending : null;

        var deciders = await db.Members.AsNoTracking()
            .Where(m => application.Steps.Select(s => s.DecidedByMemberId).Contains(m.Id))
            .Select(m => new { m.Id, m.DisplayName })
            .ToListAsync(ct);

        return Ok(new
        {
            application.Id,
            applicant = new
            {
                application.Applicant!.Id,
                application.Applicant.Handle,
                application.Applicant.DisplayName,
                application.Applicant.Email,
                application.Applicant.Contact
            },
            targetOrgUnit = application.TargetOrgUnit is null
                ? null
                : new { application.TargetOrgUnit.Id, application.TargetOrgUnit.Name },
            application.Category, categoryLabel = Labels.Of(application.Category),
            application.Motto, application.Referrer, application.Source,
            application.HasBeenExpelled, application.ExpelledDetail,
            application.Status, statusLabel = Labels.Of(application.Status),
            application.CreatedAt, application.DecidedAt, application.DecisionNote,
            steps = application.Steps.OrderBy(s => s.Order).Select(s => new
            {
                s.Id, s.Order, orgUnit = s.OrgUnit!.Name, s.OrgUnitId, s.Decision,
                s.DecidedByMemberId,
                decidedBy = deciders.FirstOrDefault(d => d.Id == s.DecidedByMemberId)?.DisplayName,
                s.Remark, s.DecidedAt
            }),
            canDecide = myStep is not null,
            myStepId = myStep?.Id
        });
    }

    /// <summary>
    /// 入会申请：作出决定，校验参与人回避、表决结果与当前环节。
    /// </summary>
    [HttpPost("{id:int}/decide")]
    public async Task<IActionResult> Decide(int id, DecideRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var application = await db.MembershipApplications
            .Include(a => a.Steps).ThenInclude(s => s.OrgUnit)
            .Include(a => a.Applicant)
            .FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new KeyNotFoundException("申请不存在。");

        if (application.Status != ApplicationStatus.Pending)
            throw new DomainRuleException("该申请已有结论。");
        if (application.Steps.Count == 0)
            throw new DomainRuleException("申请缺少审批步骤，不能直接作出结论。");
        if (application.Applicant is null || application.Applicant.Status != MemberStatus.Pending)
            throw new DomainRuleException("申请人已不处于待审批状态，不能继续审批。");

        var step = application.Steps.FirstOrDefault(s => s.Id == request.StepId)
                   ?? throw new DomainRuleException("审批步骤不存在。");
        if (step.Decision != ApprovalDecision.Pending)
            throw new DomainRuleException("该步骤已处理。");

        // 逐级审批：前一序尚未通过时，后一序不得径行批准。
        var blocked = application.Steps.Any(s => s.Order < step.Order && s.Decision != ApprovalDecision.Approved);
        if (blocked) throw new DomainRuleException("前一序尚未通过，不得越级审批。");

        if (!await context.CanManageAsync(member.Id, step.OrgUnitId, ct))
            throw new UnauthorizedAccessException("您无权审批该步骤。");

        step.Decision = request.Approve ? ApprovalDecision.Approved : ApprovalDecision.Rejected;
        step.DecidedByMemberId = member.Id;
        step.Remark = request.Remark ?? "";
        step.DecidedAt = DateTime.UtcNow;

        if (!request.Approve)
        {
            application.Status = ApplicationStatus.Rejected;
            application.DecidedAt = DateTime.UtcNow;
            application.DecisionNote = request.Remark ?? "";
            await db.SaveChangesAsync(ct);

            await notifier.SendAsync(application.ApplicantMemberId, "入会申请被驳回",
                $"很遗憾，您的入会申请未获通过。理由：{request.Remark}", NotificationType.Approval,
                "membership_application", application.Id, ct);
        }
        else if (application.Steps.All(s => s.Decision == ApprovalDecision.Approved))
        {
            int? approvedOrgUnitId = null;
            if (application.Category == MemberCategory.Institutional)
            {
                if (application.TargetOrgUnitId is null)
                    throw new DomainRuleException("机构成员缺少意向机关，无法激活。");
                var targetOrgUnit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == application.TargetOrgUnitId && u.IsActive, ct);
                if (targetOrgUnit is null || !targetOrgUnit.AcceptsMembershipApplication())
                    throw new DomainRuleException("意向机关不存在、已停用，或属于大会、常委会、审计席、中央工作局等不可由入会直接进入的机构。");
                approvedOrgUnitId = targetOrgUnit.Id;
            }

            application.Status = ApplicationStatus.Approved;
            application.DecidedAt = DateTime.UtcNow;
            application.Applicant!.Status = MemberStatus.Active;
            application.Applicant.Category = application.Category;
            // 入会时间自审批通过起算，候选资格等「入会满六个月」条件不能把待审期计入。
            application.Applicant.JoinedAt = DateTime.UtcNow;
            // 只有机构成员在入会时落到其意向机关；普通会员与护航人员不加入机关。
            application.Applicant.OrgUnitId = approvedOrgUnitId;
            // 机构成员首次入会登记一条非行政的会员职务记录，与 PHP 版保持同一数据口径；
            // 该记录只用于展示成员在机关内的会员身份，不授予管理权限。
            if (approvedOrgUnitId is int joinedOrgUnitId)
            {
                var memberRole = await db.Roles.FirstOrDefaultAsync(r => r.Code == "MEMBER", ct);
                if (memberRole is not null)
                {
                    db.Appointments.Add(new Appointment
                    {
                        MemberId = application.ApplicantMemberId,
                        RoleId = memberRole.Id,
                        OrgUnitId = joinedOrgUnitId,
                        AppointedByMemberId = member.Id,
                        StartAt = DateTime.UtcNow,
                        TermNo = 1,
                        Note = "入会审批通过"
                    });
                }
            }
            await db.SaveChangesAsync(ct);

            await notifier.SendAsync(application.ApplicantMemberId, "入会申请已通过",
                $"恭喜！您已获准成为{Labels.Of(application.Category)}，账号已激活。" +
                (application.Category == MemberCategory.Institutional ? "机关归属已按申请登记。" : "无需加入机关。"),
                NotificationType.Account, "membership_application", application.Id, ct);
        }
        else
        {
            await db.SaveChangesAsync(ct);

            var next = application.Steps.Where(s => s.Decision == ApprovalDecision.Pending)
                .OrderBy(s => s.Order).FirstOrDefault();
            if (next is not null)
            {
                await notifier.NotifyOrgUnitAdminsAsync(next.OrgUnitId, "新的入会申请待审批",
                    $"{application.Applicant?.DisplayName ?? "申请人"} 的入会申请已由上级通过，请予审批。",
                    NotificationType.Approval, "membership_application", application.Id, ct);
            }
        }

        await audit.WriteAsync(member.Id, request.Approve ? "批准入会" : "驳回入会", "application",
            $"申请 #{application.Id}，步骤 #{step.Id}", ClientIp, ClientAgent, ct);

        return Ok(new { status = application.Status.ToString(), statusLabel = Labels.Of(application.Status) });
    }

    /// <summary>
    /// 入会申请：撤回或取消，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var application = await db.MembershipApplications.FirstOrDefaultAsync(a => a.Id == id, ct)
                          ?? throw new KeyNotFoundException("申请不存在。");

        if (application.ApplicantMemberId != member.Id)
            throw new UnauthorizedAccessException("只能撤回本人的申请。");
        if (application.Status != ApplicationStatus.Pending)
            throw new DomainRuleException("该申请已处理，不能撤回。");

        application.Status = ApplicationStatus.Cancelled;
        application.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "撤回入会申请", "application", $"#{id}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}





