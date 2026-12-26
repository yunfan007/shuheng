// ─────────────────────────────────────────────────────────────
// 文件：TicketsController.cs
// 说明：工单。会员向业务机关提交工单，机关受理、办理、答复、关闭；统一状态机禁止跳过受理或从终态倒回；逾期工单自动置为 Expired，并对双方发送通知。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record TicketCreateRequest(string Title, string Description, int ReceiverOrgUnitId,
    TicketPriority Priority, int? TimeoutDays);

public sealed record TicketUpdateRequest(string? Action, string? Remark, TicketStatus? Status);

/// <summary>
/// 工单。会员向业务机关提交工单，机关受理、办理、答复、关闭；统一状态机禁止跳过受理或从终态倒回；逾期工单自动置为 Expired，并对双方发送通知。
/// </summary>
public sealed class TicketsController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    AuditService audit,
    NotificationService notifier,
    SequenceService sequence,
    IConfiguration config) : ApiControllerBase
{
    /// <summary>
    /// 工单：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string scope = "mine", [FromQuery] string? status = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        await ExpireOverdueAsync(ct);

        var member = await context.RequireMemberAsync(ct);
        var query = db.Tickets.AsNoTracking().Include(t => t.Submitter).Include(t => t.ReceiverOrgUnit).AsQueryable();

        if (scope.Equals("inbox", StringComparison.OrdinalIgnoreCase))
        {
            var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
            query = query.Where(t => managed.Contains(t.ReceiverOrgUnitId));
        }
        else if (scope.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (!await context.IsAdministrativeAsync(member.Id, ct))
                throw new UnauthorizedAccessException("仅管理员可查看全部工单。");
        }
        else
        {
            query = query.Where(t => t.SubmitterId == member.Id);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<TicketStatus>(status, true, out var parsed))
            query = query.Where(t => t.Status == parsed);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(t => t.CreatedAt).Skip(skip).Take(take)
            .Select(t => new
            {
                t.Id, t.Code, t.Title, t.Status, t.Priority, t.Deadline, t.CreatedAt,
                statusLabel = Labels.Of(t.Status),
                submitter = t.Submitter!.DisplayName,
                receiver = t.ReceiverOrgUnit!.Name,
                overdue = t.Deadline < DateTime.UtcNow && t.Status != TicketStatus.Closed &&
                          t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Expired
                        && t.Status != TicketStatus.Withdrawn
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 工单：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var ticket = await db.Tickets.AsNoTracking()
            .Include(t => t.Submitter).Include(t => t.ReceiverOrgUnit).Include(t => t.Handler)
            .Include(t => t.Updates).ThenInclude(u => u.Member)
            .FirstOrDefaultAsync(t => t.Id == id, ct)
            ?? throw new KeyNotFoundException("工单不存在。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var canHandle = managed.Contains(ticket.ReceiverOrgUnitId);
        if (ticket.SubmitterId != member.Id && !canHandle && !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("无权查看该工单。");

        return Ok(new
        {
            ticket.Id, ticket.Code, ticket.Title, ticket.Description, ticket.Status,
            statusLabel = Labels.Of(ticket.Status),
            ticket.Priority, ticket.Deadline, ticket.CreatedAt, ticket.ClosedAt, ticket.Resolution,
            submitter = ticket.Submitter?.DisplayName,
            receiver = ticket.ReceiverOrgUnit?.Name,
            handler = ticket.Handler?.DisplayName,
            canHandle,
            canWithdraw = ticket.SubmitterId == member.Id &&
                          ticket.Status is TicketStatus.Submitted or TicketStatus.Accepted,
            updates = ticket.Updates.OrderBy(u => u.CreatedAt).Select(u => new
            {
                u.Id, u.Action, u.Remark, u.CreatedAt, by = u.Member?.DisplayName
            })
        });
    }

    /// <summary>
    /// 工单：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(TicketCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可提交工单。");
        if (!Enum.IsDefined(request.Priority)) throw new DomainRuleException("工单优先级无效。");
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("工单标题不可为空。");

        var receiver = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.ReceiverOrgUnitId && u.IsActive, ct)
                       ?? throw new DomainRuleException("受理机关不存在。");
        if (receiver.Type.IsGovernanceBody())
            throw new DomainRuleException("大会、常委会与审计席不受理工单；请选择工作局、工委会或秘书处。");

        var configuredText = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "ticket.timeout_days").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var timeoutDays = request.TimeoutDays is > 0 and <= 90
            ? request.TimeoutDays!.Value
            : int.TryParse(configuredText, out var fromSetting) && fromSetting is > 0 and <= 90
                ? fromSetting
                : int.TryParse(config["ticket:timeout_days"], out var configured) && configured is > 0 and <= 90
                    ? configured
                    : GovernanceDefaults.TicketTimeoutDays;

        var year = DateTime.UtcNow.Year;
        var codePrefix = $"T-{year}-";
        var existingCodes = await db.Tickets.AsNoTracking()
            .Where(t => t.Code.StartsWith(codePrefix)).Select(t => t.Code).ToListAsync(ct);
        var existingSerial = existingCodes
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync("T", year, existingSerial, ct);
        var ticket = new Ticket
        {
            Code = await sequence.NextAsync("T", year, ct),
            Title = request.Title,
            Description = request.Description ?? "",
            SubmitterId = member.Id,
            ReceiverOrgUnitId = receiver.Id,
            Priority = request.Priority,
            Deadline = DateTime.UtcNow.AddDays(timeoutDays)
        };
        ticket.Updates.Add(new TicketUpdate { MemberId = member.Id, Action = "提交工单", Remark = ticket.Description });

        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        await notifier.NotifyOrgUnitAdminsAsync(receiver.Id, "收到新工单",
            $"{member.DisplayName} 提交工单：{ticket.Title}（限 {timeoutDays} 日办结）。",
            NotificationType.Ticket, "ticket", ticket.Id, ct);
        await audit.WriteAsync(member.Id, "提交工单", "ticket", ticket.Code, ClientIp, ClientAgent, ct);

        return Ok(new { ticket.Id, ticket.Code, ticket.Deadline });
    }

    /// <summary>
    /// 工单：追加办理记录并推进工单状态，校验承办机关与状态机。
    /// </summary>
    [HttpPost("{id:int}/updates")]
    public async Task<IActionResult> AddUpdate(int id, TicketUpdateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var ticket = await db.Tickets.Include(t => t.Updates).FirstOrDefaultAsync(t => t.Id == id, ct)
                     ?? throw new KeyNotFoundException("工单不存在。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var isHandler = managed.Contains(ticket.ReceiverOrgUnitId);
        var isSubmitter = ticket.SubmitterId == member.Id;
        if (!isHandler && !isSubmitter) throw new UnauthorizedAccessException("无权跟进该工单。");

        if (ticket.Status is TicketStatus.Closed or TicketStatus.Expired or TicketStatus.Withdrawn)
            throw new DomainRuleException("工单已关闭，如需继续请另开工单。");

        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        if (request.Status is not null)
        {
            var target = request.Status.Value;
            if (!isHandler && !isAdmin)
                throw new UnauthorizedAccessException("仅受理机关可变更工单状态；提交人可撤回未办结工单。");
            var allowed = ticket.Status switch
            {
                TicketStatus.Submitted => target is TicketStatus.Accepted or TicketStatus.Rejected,
                TicketStatus.Accepted => target is TicketStatus.Processing or TicketStatus.Resolved or TicketStatus.Rejected,
                TicketStatus.Processing => target is TicketStatus.Resolved or TicketStatus.Rejected,
                TicketStatus.Resolved => target is TicketStatus.Closed,
                TicketStatus.Rejected => target is TicketStatus.Closed,
                _ => false
            };
            // 管理员可以代受理机关直接办结，但同样不能把已关闭/已过期的工单倒回办理中。
            if (isAdmin && target == TicketStatus.Closed &&
                ticket.Status is not (TicketStatus.Closed or TicketStatus.Expired or TicketStatus.Withdrawn))
                allowed = true;
            if (!allowed)
                throw new DomainRuleException("工单状态不能从当前环节直接变更为该状态。");

            ticket.Status = target;
            if (target is TicketStatus.Resolved or TicketStatus.Closed)
            {
                ticket.ClosedAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(request.Remark)) ticket.Resolution = request.Remark!;
            }
        }

        ticket.HandlerId ??= isHandler ? member.Id : ticket.HandlerId;
        ticket.UpdatedAt = DateTime.UtcNow;
        ticket.Updates.Add(new TicketUpdate
        {
            MemberId = member.Id,
            Action = request.Action ?? (request.Status?.ToString() ?? "跟进"),
            Remark = request.Remark ?? ""
        });

        await db.SaveChangesAsync(ct);

        var notifyTarget = isHandler ? ticket.SubmitterId : 0;
        if (notifyTarget > 0)
        {
            await notifier.SendAsync(notifyTarget, "工单有新的进展",
                $"工单 {ticket.Code}：{request.Remark}", NotificationType.Ticket, "ticket", ticket.Id, ct);
        }
        else if (isSubmitter)
        {
            // 提交人补充说明时，让受理人（或受理机关管理员）也能收到提醒，避免对话只走一半。
            if (ticket.HandlerId is int handlerId)
                await notifier.SendAsync(handlerId, "工单有新的补充",
                    $"工单 {ticket.Code}：{request.Remark}", NotificationType.Ticket, "ticket", ticket.Id, ct);
            else
                await notifier.NotifyOrgUnitAdminsAsync(ticket.ReceiverOrgUnitId, "工单有新的补充",
                    $"工单 {ticket.Code}：{request.Remark}", NotificationType.Ticket, "ticket", ticket.Id, ct);
        }

        await audit.WriteAsync(member.Id, "跟进工单", "ticket", ticket.Code, ClientIp, ClientAgent, ct);
        return Ok(new { status = ticket.Status.ToString(), statusLabel = Labels.Of(ticket.Status) });
    }

    /// <summary>
    /// 工单：关闭并进入终态，终态不可倒回。
    /// </summary>
    [HttpPost("{id:int}/close")]
    public async Task<IActionResult> Close(int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] TicketUpdateRequest? request,
        CancellationToken ct)
    {
        request ??= new TicketUpdateRequest(null, null, null);
        return await AddUpdate(id, request with { Status = TicketStatus.Closed }, ct);
    }

    /// <summary>提交人撤回尚未办结的工单；已受理后仍可撤回，但须留痕并通知受理机关。</summary>
    [HttpPost("{id:int}/withdraw")]
    public async Task<IActionResult> Withdraw(int id, TicketUpdateRequest? request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var ticket = await db.Tickets.Include(t => t.Updates).FirstOrDefaultAsync(t => t.Id == id, ct)
                     ?? throw new KeyNotFoundException("工单不存在。");

        if (ticket.SubmitterId != member.Id && !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("仅提交人可撤回工单。");
        if (ticket.Status is TicketStatus.Closed or TicketStatus.Expired or TicketStatus.Withdrawn)
            throw new DomainRuleException("工单已关闭或过期，不能撤回。");
        if (ticket.Status is not (TicketStatus.Submitted or TicketStatus.Accepted))
            throw new DomainRuleException("工单已进入办理或答复环节，不能撤回；请联系受理机关。");

        ticket.Status = TicketStatus.Withdrawn;
        ticket.ClosedAt = DateTime.UtcNow;
        ticket.Resolution = "会员撤回";
        ticket.UpdatedAt = DateTime.UtcNow;
        ticket.Updates.Add(new TicketUpdate
        {
            MemberId = member.Id,
            Action = "撤回",
            Remark = request?.Remark ?? ""
        });
        await db.SaveChangesAsync(ct);

        await notifier.NotifyOrgUnitAdminsAsync(ticket.ReceiverOrgUnitId, "工单已撤回",
            $"{ticket.Code}「{ticket.Title}」已由提交人撤回。", NotificationType.Ticket,
            "ticket", ticket.Id, ct);
        await audit.WriteAsync(member.Id, "撤回工单", "ticket", ticket.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    private async Task ExpireOverdueAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var overdue = await db.Tickets
            .Where(t => t.Deadline < now &&
                        t.Status != TicketStatus.Closed && t.Status != TicketStatus.Resolved &&
                        t.Status != TicketStatus.Rejected && t.Status != TicketStatus.Expired
                        && t.Status != TicketStatus.Withdrawn)
            .ToListAsync(ct);

        if (overdue.Count == 0) return;

        foreach (var ticket in overdue)
        {
            ticket.Status = TicketStatus.Expired;
            ticket.ClosedAt = now;
            ticket.Updates.Add(new TicketUpdate
            {
                MemberId = ticket.SubmitterId,
                Action = "系统自动关闭",
                Remark = "已超过办理时限，系统依规关闭。"
            });
        }

        await db.SaveChangesAsync(ct);
    }
}




