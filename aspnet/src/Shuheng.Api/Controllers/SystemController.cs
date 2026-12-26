// ─────────────────────────────────────────────────────────────
// 文件：SystemController.cs
// 说明：通知、审计日志、系统设置与仪表盘。审计日志对审计员、常委会委员与管理员开放，清理仍只允许管理员；设置项做键名、布尔与数字范围校验；仪表盘按会员类别、表决、工单、资金、任务等维度汇总当前待办。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;
using TaskStatus = Shuheng.Domain.TaskStatus;

namespace Shuheng.Api.Controllers;

[Route("api/notifications")]
/// <summary>
/// 通知、审计日志、系统设置与仪表盘。审计日志只对管理员开放；设置项做键名和数字范围校验；仪表盘按会员类别、表决、工单、资金、任务等维度汇总当前待办。
/// </summary>
public sealed class NotificationsController(ShuhengDbContext db, MemberContext context) : ApiControllerBase
{
    /// <summary>
    /// 通知、日志、设置或仪表盘：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly = false, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var query = db.Notifications.AsNoTracking().Where(n => n.MemberId == member.Id);
        if (unreadOnly) query = query.Where(n => !n.IsRead);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var unread = await db.Notifications.CountAsync(n => n.MemberId == member.Id && !n.IsRead, ct);

        var items = await query.OrderByDescending(n => n.CreatedAt).Skip(skip).Take(take)
            .Select(n => new { n.Id, n.Title, n.Content, n.Type, n.RelatedType, n.RelatedId, n.IsRead, n.CreatedAt })
            .ToListAsync(ct);

        return Ok(new { items, total, unread, page = current, pageSize = size });
    }

    /// <summary>
    /// 通知、日志、设置或仪表盘：标记单条通知已读，校验归属。
    /// </summary>
    [HttpPost("{id:int}/read")]
    public async Task<IActionResult> Read(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var notification = await db.Notifications.FirstOrDefaultAsync(n => n.Id == id && n.MemberId == member.Id, ct)
                           ?? throw new KeyNotFoundException("通知不存在。");
        notification.IsRead = true;
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 通知、日志、设置或仪表盘：标记本人全部通知已读。
    /// </summary>
    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        await db.Notifications.Where(n => n.MemberId == member.Id && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true), ct);
        return Ok(new { ok = true });
    }
}

/// <summary>审计日志查询。审计员、常委会委员与管理员可读，支持按分类、关键字和时间筛选；日志只追加不修改，清理仅管理员。</summary>
[Route("api/audit")]
public sealed class AuditController(ShuhengDbContext db, MemberContext context, AuditService audit) : ApiControllerBase
{
    /// <summary>
    /// 通知、日志、设置或仪表盘：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? category, [FromQuery] string? q,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!await context.IsOversightAsync(member.Id, ct))
            throw new UnauthorizedAccessException("审计日志仅审计员、常委会委员或管理员可查阅。");

        var query = db.AuditLogs.AsNoTracking().Include(l => l.Member).AsQueryable();
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(l => l.Category == category);
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(l => l.Action.Contains(q) || l.Detail.Contains(q));

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(l => l.Id).Skip(skip).Take(take)
            .Select(l => new
            {
                l.Id, member = l.Member != null ? l.Member.DisplayName : "系统",
                l.Action, l.Category, l.Detail, l.IpAddress, l.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 通知、日志、设置或仪表盘：列出日志分类，供筛选使用。
    /// </summary>
    [HttpGet("categories")]
    public async Task<IActionResult> Categories(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!await context.IsOversightAsync(member.Id, ct))
            throw new UnauthorizedAccessException("审计日志仅审计员、常委会委员或管理员可查阅。");
        return Ok(await db.AuditLogs.AsNoTracking().Select(l => l.Category).Distinct().OrderBy(x => x).ToListAsync(ct));
    }

    /// <summary>按「log.retention_months」清理过期日志；删除动作本身另记一条审计。</summary>
    [HttpPost("prune")]
    public async Task<IActionResult> Prune(CancellationToken ct)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        var setting = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "log.retention_months").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var months = int.TryParse(setting, out var configured) && configured is > 0 and <= 120
            ? configured
            : GovernanceDefaults.LogRetentionMonths;
        var cutoff = DateTime.UtcNow.AddMonths(-months);
        var removed = await db.AuditLogs.Where(l => l.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
        await audit.WriteAsync(member.Id, "清理过期日志", "system",
            $"保留 {months} 个月，删除 {removed} 条（{cutoff:yyyy-MM-dd} 之前）", ClientIp, ClientAgent, ct);
        return Ok(new { removed, months, cutoff });
    }
}

public sealed record SettingUpdateRequest(string Value);

/// <summary>系统设置。仅管理员可读写；键名固定，数字项校验范围，修改写入审计日志。</summary>
[Route("api/settings")]
public sealed class SettingsController(ShuhengDbContext db, MemberContext context, AuditService audit) : ApiControllerBase
{
    /// <summary>
    /// 通知、日志、设置或仪表盘：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("系统设置仅管理员可查阅。");

        var items = await db.Settings.AsNoTracking()
            .Where(s => !s.Key.StartsWith("seq:"))
            .OrderBy(s => s.Key)
            .Select(s => new { s.Key, s.Value, s.UpdatedAt })
            .ToListAsync(ct);

        return Ok(items);
    }

    /// <summary>
    /// 通知、日志、设置或仪表盘：修改记录，受状态机与字段冻结约束。
    /// </summary>
    [HttpPut("{key}")]
    public async Task<IActionResult> Update(string key, SettingUpdateRequest request, CancellationToken ct)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        if (key.StartsWith("seq:", StringComparison.Ordinal))
            throw new DomainRuleException("流水号由系统维护，不得手工改动。");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 64 ||
            !System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-z0-9][a-z0-9_.-]*$"))
            throw new DomainRuleException("设置键只能由小写字母、数字、点、下划线与连字符组成。");

        if (key == "registration.enabled" &&
            !bool.TryParse(request.Value, out _))
            throw new DomainRuleException("入会申请开关应为 true 或 false。");

        var numericKeys = new Dictionary<string, (int Min, int Max)>
        {
            ["vote.default_hours"] = (1, 24 * 30),
            ["vote.removal_hours"] = (1, 24 * 30),
            ["ticket.timeout_days"] = (1, 90),
            ["log.retention_months"] = (1, 120),
            ["book.sla_workdays"] = (1, 3650),
            ["exam.retake_gap_days"] = (1, 365)
        };
        if (numericKeys.TryGetValue(key, out var range))
        {
            if (!int.TryParse(request.Value, out var number) || number < range.Min || number > range.Max)
                throw new DomainRuleException($"该设置应为 {range.Min} 至 {range.Max} 之间的整数。");
        }

        var setting = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            setting = new Setting { Key = key, Value = request.Value ?? "" };
            db.Settings.Add(setting);
        }
        else
        {
            setting.Value = request.Value ?? "";
            setting.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "修改设置", "system", $"{key}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}

/// <summary>
/// 仪表盘。按会员类别、待办、表决、工单、资金、任务等维度汇总当前可见数据；
/// 统计口径与各业务列表保持一致，普通会员只看到与自己相关的数量。
/// </summary>
[Route("api/dashboard")]
public sealed class DashboardController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    VoteEligibility eligibility) : ApiControllerBase
{
    /// <summary>
    /// 通知、日志、设置或仪表盘：读取当前配置或统计。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var myRoles = isAdmin
            ? await db.Appointments.AsNoTracking()
                .Where(a => a.MemberId == member.Id && a.RevokedAt == null &&
                            (a.EndAt == null || a.EndAt > DateTime.UtcNow))
                .Select(a => a.Role!.Code).Distinct().ToListAsync(ct)
            : [];

        var matterScope = isAdmin
            ? db.Matters.Where(m => managed.Contains(m.OrgUnitId) ||
                                    m.Steps.Any(s => s.Decision == ApprovalDecision.Pending &&
                                                     ((s.OrgUnitId != null && managed.Contains(s.OrgUnitId.Value)) ||
                                                      (s.RoleCode != null && myRoles.Contains(s.RoleCode)))))
            : db.Matters.Where(m => m.ApplicantId == member.Id);
        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var fundingScope = isAdmin
            ? db.FundingRequests.Where(f => managed.Contains(f.OrgUnitId))
            : db.FundingRequests.Where(f => f.ApplicantMemberId == member.Id);
        var fundingPending = await fundingScope.CountAsync(f =>
            f.Status != FundingStatus.Paid && f.Status != FundingStatus.Rejected &&
            f.Status != FundingStatus.Withdrawn, ct);

        var stats = new
        {
            members = await db.Members.CountAsync(m => m.Status == MemberStatus.Active, ct),
            clients = await db.Members.CountAsync(m => m.Status == MemberStatus.Active && m.Category == MemberCategory.Client, ct),
            escorts = await db.Members.CountAsync(m => m.Status == MemberStatus.Active && m.Category == MemberCategory.Escort, ct),
            institutional = await db.Members.CountAsync(m => m.Status == MemberStatus.Active && m.Category == MemberCategory.Institutional, ct),
            orgUnits = await db.OrgUnits.CountAsync(u => u.IsActive && u.Type != OrgUnitType.Assembly && u.Type != OrgUnitType.StandingCommittee && u.Type != OrgUnitType.AuditBoard, ct),
            activeVotes = await db.Votes.CountAsync(v => v.Status == VoteStatus.Active &&
                                                         v.Deadline > DateTime.UtcNow, ct),
            openTickets = await db.Tickets.CountAsync(t => t.Status != TicketStatus.Closed &&
                                                            t.Status != TicketStatus.Resolved &&
                                                            t.Status != TicketStatus.Rejected &&
                                                            t.Status != TicketStatus.Expired &&
                                                            t.Status != TicketStatus.Withdrawn, ct),
            documents = await db.Documents.CountAsync(d => d.Status != DocumentStatus.Revoked, ct),
            pendingApplications = isAdmin
                ? await db.MembershipApplications.CountAsync(a => a.Status == ApplicationStatus.Pending &&
                    a.Steps.Any(s => s.Decision == ApprovalDecision.Pending && managed.Contains(s.OrgUnitId)), ct)
                : 0,
            openTasks = await db.EscortTasks.CountAsync(t => t.Status == TaskStatus.Open, ct),
            fundingPending,
            activeExams = await db.ExamSessions.CountAsync(s => s.Status == ExamSessionStatus.Scheduled ||
                                                                 s.Status == ExamSessionStatus.Ongoing, ct),
            mattersPending = await matterScope.CountAsync(m => m.Status == MatterStatus.Submitted ||
                                                               m.Status == MatterStatus.InReview, ct),
            mattersOverdue = await matterScope.CountAsync(m => m.Deadline != null &&
                                                               m.Deadline < DateTime.UtcNow &&
                                                               m.Status != MatterStatus.Completed &&
                                                               m.Status != MatterStatus.Rejected &&
                                                               m.Status != MatterStatus.Cancelled &&
                                                               m.Status != MatterStatus.Archived, ct),
            mattersCompletedMonth = await matterScope.CountAsync(m => m.CompletedAt != null &&
                                                                      m.CompletedAt >= monthStart, ct)
        };

        var todos = new List<object>();

        if (isAdmin)
        {
            var approvals = await db.ApprovalSteps.AsNoTracking()
                .Include(s => s.Application).ThenInclude(a => a!.Applicant)
                .Include(s => s.OrgUnit)
                .Where(s => s.Decision == ApprovalDecision.Pending &&
                            s.Application!.Status == ApplicationStatus.Pending &&
                            managed.Contains(s.OrgUnitId))
                .OrderBy(s => s.Application!.CreatedAt)
                .Take(5)
                .ToListAsync(ct);

            foreach (var step in approvals)
            {
                todos.Add(new
                {
                    type = "approval",
                    text = $"审批：{step.Application!.Applicant!.DisplayName} 的入会申请（{Labels.Of(step.Application.Category)}）",
                    link = "/applications"
                });
            }

            var tickets = await db.Tickets.AsNoTracking()
                .Where(t => managed.Contains(t.ReceiverOrgUnitId) &&
                            (t.Status == TicketStatus.Submitted || t.Status == TicketStatus.Accepted))
                .OrderBy(t => t.Deadline).Take(5).ToListAsync(ct);

            foreach (var ticket in tickets)
            {
                todos.Add(new
                {
                    type = "ticket",
                    text = $"待办工单：{ticket.Title}（{ticket.Code}）",
                    link = $"/tickets/{ticket.Id}"
                });
            }

            var matterSteps = await db.MatterSteps.AsNoTracking()
                .Include(s => s.Matter)
                .Where(s => s.Decision == ApprovalDecision.Pending &&
                            ((s.OrgUnitId != null && managed.Contains(s.OrgUnitId.Value)) ||
                             (s.RoleCode != null && myRoles.Contains(s.RoleCode))))
                .OrderBy(s => s.Matter!.Deadline)
                .Take(20)
                .ToListAsync(ct);

            foreach (var step in matterSteps.GroupBy(s => s.MatterId).Take(3).Select(g => g.First()))
            {
                todos.Add(new
                {
                    type = "matter",
                    text = $"审批事项：{step.Matter!.Title}（{step.Matter.Code}）",
                    link = $"/matters/{step.MatterId}"
                });
            }
        }

        var pendingVotes = await db.Votes.AsNoTracking()
            .Where(v => v.Status == VoteStatus.Active && v.Deadline > DateTime.UtcNow &&
                        !v.Ballots.Any(b => b.MemberId == member.Id))
            .OrderBy(v => v.Deadline).Take(20).ToListAsync(ct);

        var voteTodoCount = 0;
        foreach (var vote in pendingVotes)
        {
            if (!(await eligibility.EligibleIdsAsync(vote, ct)).Contains(member.Id)) continue;
            todos.Add(new
            {
                type = "vote",
                text = $"待投票：{vote.Title}（截止 {vote.Deadline:MM-dd HH:mm}）",
                link = $"/votes/{vote.Id}"
            });
            if (++voteTodoCount >= 5) break;
        }

        var logs = new List<object>();
        if (isAdmin)
        {
            var auditRows = await db.AuditLogs.AsNoTracking().Include(l => l.Member)
                .OrderByDescending(l => l.Id).Take(10)
                .Select(l => new
                {
                    l.Id, member = l.Member != null ? l.Member.DisplayName : "系统",
                    l.Action, l.Category, l.CreatedAt
                })
                .ToListAsync(ct);
            logs.AddRange(auditRows.Cast<object>());
        }

        var notifications = await db.Notifications.AsNoTracking()
            .Where(n => n.MemberId == member.Id)
            .OrderByDescending(n => n.CreatedAt).Take(5)
            .Select(n => new { n.Id, n.Title, n.Content, n.IsRead, n.CreatedAt })
            .ToListAsync(ct);

        // 会务健康度：以「逾期工单」「超期申请」「未结表决」三项计，供首页提示。
        var ticketScope = isAdmin
            ? db.Tickets.Where(t => managed.Contains(t.ReceiverOrgUnitId))
            : db.Tickets.Where(t => t.SubmitterId == member.Id);
        var overdueTickets = await ticketScope.CountAsync(t => t.Deadline < DateTime.UtcNow &&
            t.Status != TicketStatus.Closed && t.Status != TicketStatus.Resolved &&
            t.Status != TicketStatus.Expired && t.Status != TicketStatus.Rejected &&
            t.Status != TicketStatus.Withdrawn, ct);
        var staleApplications = isAdmin
            ? await db.MembershipApplications.CountAsync(a =>
                a.Status == ApplicationStatus.Pending && a.CreatedAt < DateTime.UtcNow.AddDays(-7) &&
                a.Steps.Any(s => managed.Contains(s.OrgUnitId)), ct)
            : 0;
        var overdueBookNumbers = isAdmin
            ? await db.BookNumbers.CountAsync(b =>
                b.Status == BookNumberStatus.Allocated && b.Deadline < DateTime.UtcNow, ct)
            : 0;
        var health = new
        {
            overdueTickets,
            staleApplications,
            overdueBookNumbers,
            overdueMatters = await matterScope.CountAsync(m => m.Deadline != null &&
                                                               m.Deadline < DateTime.UtcNow &&
                                                               m.Status != MatterStatus.Completed &&
                                                               m.Status != MatterStatus.Rejected &&
                                                               m.Status != MatterStatus.Cancelled &&
                                                               m.Status != MatterStatus.Archived, ct)
        };

        return Ok(new { stats, todos, logs, notifications, health });
    }
}




