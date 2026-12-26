// ─────────────────────────────────────────────────────────────
// 文件：MeetingsController.cs
// 说明：会议与会议纪要。会议按机关管辖召集，支持签到、发言、禁言、闭会、取消与纪要保存；离开会议后不能继续发言，停权/封禁期间不能参会或主持。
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

public sealed record MeetingCreateRequest(string Title, string? Description, int OrgUnitId,
    DateTime ScheduledAt, string? Agenda, IReadOnlyList<int>? ParticipantIds = null);

public sealed record MeetingCreateMessage(string Content);
public sealed record MeetingMinutesRequest(string Minutes);
public sealed record MeetingMuteRequest(bool Muted);

[Route("api/meetings")]
/// <summary>
/// 会议与会议纪要。会议按机关管辖召集，支持签到、发言、禁言、闭会、取消与纪要保存；离开会议后不能继续发言，停权/封禁期间不能参会或主持。
/// </summary>
public sealed class MeetingsController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    AuditService audit,
    NotificationService notifier) : ApiControllerBase
{
    /// <summary>
    /// 会议：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);

        var query = db.Meetings.AsNoTracking().Include(m => m.OrgUnit).Include(m => m.Host).AsQueryable();
        query = query.Where(m => m.OrgUnitId == member.OrgUnitId ||
                                 managed.Contains(m.OrgUnitId) ||
                                 m.Participants.Any(p => p.MemberId == member.Id));

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(m => m.ScheduledAt).Skip(skip).Take(take)
            .Select(m => new
            {
                m.Id, m.Title, m.Agenda, m.Status, m.ScheduledAt, m.StartedAt, m.EndedAt,
                statusLabel = m.Status == MeetingStatus.Scheduled ? "待召开"
                    : m.Status == MeetingStatus.Active ? "进行中"
                    : m.Status == MeetingStatus.Ended ? "已结束" : "已取消",
                orgUnit = m.OrgUnit!.Name,
                host = m.Host!.DisplayName,
                participants = m.Participants.Count,
                canHost = managed.Contains(m.OrgUnitId) || m.HostId == member.Id
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 会议：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, [FromQuery] long? afterMessageId, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var meeting = await db.Meetings.AsNoTracking()
            .Include(m => m.OrgUnit).Include(m => m.Host)
            .Include(m => m.Participants).ThenInclude(p => p.Member)
            .FirstOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new KeyNotFoundException("会议不存在。");

        var messages = await db.MeetingMessages.AsNoTracking().Include(m => m.Member)
            .Where(m => m.MeetingId == id && (afterMessageId == null || m.Id > afterMessageId))
            .OrderBy(m => m.Id).Take(200)
            .Select(m => new { m.Id, m.Content, m.CreatedAt, by = m.Member!.DisplayName, m.MemberId })
            .ToListAsync(ct);

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var myParticipant = meeting.Participants.FirstOrDefault(p => p.MemberId == member.Id);
        var canAccess = meeting.HostId == member.Id || managed.Contains(meeting.OrgUnitId) ||
                        meeting.OrgUnitId == member.OrgUnitId ||
                        myParticipant is not null;
        if (!canAccess) throw new UnauthorizedAccessException("无权查阅该会议。");

        return Ok(new
        {
            meeting.Id, meeting.Title, meeting.Description, meeting.Status,
            meeting.ScheduledAt, meeting.StartedAt, meeting.EndedAt, meeting.Agenda, meeting.Minutes,
            orgUnit = meeting.OrgUnit?.Name,
            host = meeting.Host?.DisplayName,
            canHost = managed.Contains(meeting.OrgUnitId) || meeting.HostId == member.Id,
            // 与 PHP 版一致：任何与会者（包括召集人）离会后都视为不在场，不能再发言。
            joined = myParticipant is not null && myParticipant.LeftAt == null,
            canPost = meeting.Status == MeetingStatus.Active &&
                      myParticipant is not null && myParticipant.LeftAt == null && !myParticipant.IsMuted,
            // 只列出当前仍在场的与会人员，已离会者不再计入。
            participants = meeting.Participants.Where(p => p.LeftAt == null).Select(p => new
            {
                p.Id, p.MemberId, name = p.Member?.DisplayName, p.IsHost, p.IsMuted, p.JoinedAt
            }),
            messages
        });
    }

    /// <summary>
    /// 会议：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(MeetingCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("会议名称不可为空。");
        var meetingOrg = await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.OrgUnitId, ct);
        if (meetingOrg is null || !meetingOrg.IsActive)
            throw new DomainRuleException("会议机关不存在或已停用。");
        if (meetingOrg.Type.IsGovernanceBody())
            throw new DomainRuleException("大会、常委会与审计席不设日常会议场所；大会职权请使用「表决」发起线上全员投票。");
        if (!await context.CanManageAsync(member.Id, request.OrgUnitId, ct))
            throw new UnauthorizedAccessException("仅机关管理员可召集会议。");
        if (request.ScheduledAt < DateTime.UtcNow.AddMinutes(-5))
            throw new DomainRuleException("会议时间不得早于当前时间。");

        var meeting = new Meeting
        {
            Title = request.Title,
            Description = request.Description ?? "",
            OrgUnitId = request.OrgUnitId,
            HostId = member.Id,
            ScheduledAt = request.ScheduledAt,
            Agenda = request.Agenda ?? ""
        };
        meeting.Participants.Add(new MeetingParticipant { MemberId = member.Id, IsHost = true });

        // 受邀会员可来自本机关之外：登记为尚未签到（LeftAt 有值），因此能查看详情并签到，
        // 但未签到前不会出现在在场名单、也不能发言。仅接受在册会员并去重。
        var invitedIds = (request.ParticipantIds ?? [])
            .Where(id => id > 0 && id != member.Id).Distinct().ToList();
        var invitedMembers = invitedIds.Count == 0
            ? new List<Member>()
            : await db.Members.AsNoTracking()
                .Where(m => invitedIds.Contains(m.Id) && m.Status == MemberStatus.Active)
                .ToListAsync(ct);
        var invitedAt = DateTime.UtcNow;
        foreach (var invited in invitedMembers)
        {
            meeting.Participants.Add(new MeetingParticipant
            {
                MemberId = invited.Id, IsHost = false, JoinedAt = invitedAt, LeftAt = invitedAt
            });
        }

        db.Meetings.Add(meeting);
        await db.SaveChangesAsync(ct);

        await notifier.NotifyOrgUnitAdminsAsync(request.OrgUnitId, "会议通知",
            $"{request.ScheduledAt:yyyy-MM-dd HH:mm} 召开「{meeting.Title}」。", NotificationType.Meeting,
            "meeting", meeting.Id, ct);
        foreach (var invited in invitedMembers)
        {
            await notifier.SendAsync(invited.Id, "会议邀请：" + meeting.Title,
                $"时间：{meeting.ScheduledAt:yyyy-MM-dd HH:mm}；召集人：{member.DisplayName}。",
                NotificationType.Meeting, "meeting", meeting.Id, ct);
        }

        await audit.WriteAsync(member.Id, "召集会议", "meeting", meeting.Title, ClientIp, ClientAgent, ct);
        return Ok(new { meeting.Id });
    }

    /// <summary>
    /// 会议：加入或签到，校验在册状态与会议开放状态。
    /// </summary>
    [HttpPost("{id:int}/join")]
    public async Task<IActionResult> Join(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能参加会议。");
        var meeting = await db.Meetings.Include(m => m.Participants)
            .FirstOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new KeyNotFoundException("会议不存在。");

        if (meeting.Status is MeetingStatus.Ended or MeetingStatus.Cancelled)
            throw new DomainRuleException("会议已结束。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var isAllowed = meeting.HostId == member.Id || managed.Contains(meeting.OrgUnitId) ||
                        meeting.OrgUnitId == member.OrgUnitId ||
                        meeting.Participants.Any(p => p.MemberId == member.Id);
        if (!isAllowed) throw new UnauthorizedAccessException("该会议不面向您所在机关，无法签到。");

        var participant = meeting.Participants.FirstOrDefault(p => p.MemberId == member.Id);
        if (participant is null)
        {
            participant = new MeetingParticipant { MeetingId = id, MemberId = member.Id };
            meeting.Participants.Add(participant);
        }

        participant.JoinedAt ??= DateTime.UtcNow;
        participant.LeftAt = null;
        await db.SaveChangesAsync(ct);

        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会议：离开，离开后不再具备发言或办理资格。
    /// </summary>
    [HttpPost("{id:int}/leave")]
    public async Task<IActionResult> Leave(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var participant = await db.MeetingParticipants
            .FirstOrDefaultAsync(p => p.MeetingId == id && p.MemberId == member.Id, ct)
            ?? throw new KeyNotFoundException("未参加该会议。");

        participant.LeftAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会议：开始或启动，校验当前状态、主持人权限与前置条件。
    /// </summary>
    [HttpPost("{id:int}/start")]
    public async Task<IActionResult> Start(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能主持或管理会议。");
        var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new KeyNotFoundException("会议不存在。");

        if (!await context.CanManageAsync(member.Id, meeting.OrgUnitId, ct) && meeting.HostId != member.Id)
            throw new UnauthorizedAccessException("仅召集人可宣布开会。");
        if (meeting.Status != MeetingStatus.Scheduled) throw new DomainRuleException("会议不在待召开状态。");
        if (meeting.ScheduledAt > DateTime.UtcNow.AddMinutes(5))
            throw new DomainRuleException("会议尚未到预定时间，不能提前召开。");

        meeting.Status = MeetingStatus.Active;
        meeting.StartedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "宣布开会", "meeting", meeting.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会议：结束，写入终态并保存会议纪要。
    /// </summary>
    [HttpPost("{id:int}/end")]
    public async Task<IActionResult> End(int id, MeetingMinutesRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能主持或管理会议。");
        var meeting = await db.Meetings.Include(m => m.Participants)
                          .FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new KeyNotFoundException("会议不存在。");

        if (!await context.CanManageAsync(member.Id, meeting.OrgUnitId, ct) && meeting.HostId != member.Id)
            throw new UnauthorizedAccessException("仅召集人可宣布闭会。");
        if (meeting.Status != MeetingStatus.Active) throw new DomainRuleException("会议不在进行中。");

        meeting.Status = MeetingStatus.Ended;
        meeting.EndedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Minutes)) meeting.Minutes = request.Minutes;
        await db.SaveChangesAsync(ct);
        foreach (var memberId in meeting.Participants.Select(p => p.MemberId).Where(x => x != member.Id).Distinct())
            await notifier.SendAsync(memberId, "会议已闭会",
                $"「{meeting.Title}」已闭会。", NotificationType.Meeting, "meeting", meeting.Id, ct);
        await audit.WriteAsync(member.Id, "宣布闭会", "meeting", meeting.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会议：保存会议纪要，校验主持人权限与会议状态。
    /// </summary>
    [HttpPut("{id:int}/minutes")]
    public async Task<IActionResult> SaveMinutes(int id, MeetingMinutesRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能编辑会议纪要。");
        var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new KeyNotFoundException("会议不存在。");
        if (!await context.CanManageAsync(member.Id, meeting.OrgUnitId, ct) && meeting.HostId != member.Id)
            throw new UnauthorizedAccessException("仅召集人可编辑会议纪要。");
        if (meeting.Status == MeetingStatus.Cancelled)
            throw new DomainRuleException("已取消的会议不能录入纪要。");
        if (meeting.Status != MeetingStatus.Ended)
            throw new DomainRuleException("会议纪要应在闭会后录入。");

        meeting.Minutes = request.Minutes ?? "";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "保存会议纪要", "meeting", meeting.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会议：撤回或取消，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能取消会议。");
        var meeting = await db.Meetings.Include(m => m.Participants)
                          .FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new KeyNotFoundException("会议不存在。");

        if (!await context.CanManageAsync(member.Id, meeting.OrgUnitId, ct) && meeting.HostId != member.Id)
            throw new UnauthorizedAccessException("仅召集人可取消会议。");
        if (meeting.Status != MeetingStatus.Scheduled)
            throw new DomainRuleException("仅待召开的会议可以取消；进行中的会议请宣布闭会。");

        meeting.Status = MeetingStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        foreach (var memberId in meeting.Participants.Select(p => p.MemberId).Where(x => x != member.Id).Distinct())
            await notifier.SendAsync(memberId, "会议已取消",
                $"「{meeting.Title}」（原定 {meeting.ScheduledAt:yyyy-MM-dd HH:mm}）已取消。",
                NotificationType.Meeting, "meeting", meeting.Id, ct);
        await audit.WriteAsync(member.Id, "取消会议", "meeting", meeting.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会议：禁言或解除禁言，校验主持人权限。
    /// </summary>
    [HttpPost("{id:int}/participants/{memberId:int}/mute")]
    public async Task<IActionResult> Mute(int id, int memberId, MeetingMuteRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能管理会议秩序。");
        var meeting = await db.Meetings.Include(m => m.Participants)
                          .FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new KeyNotFoundException("会议不存在。");
        if (!await context.CanManageAsync(member.Id, meeting.OrgUnitId, ct) && meeting.HostId != member.Id)
            throw new UnauthorizedAccessException("仅召集人或本机关管理员可管理会议秩序。");
        if (meeting.Status is MeetingStatus.Ended or MeetingStatus.Cancelled)
            throw new DomainRuleException("会议已结束或已取消，不能再管理发言秩序。");
        if (memberId == meeting.HostId)
            throw new DomainRuleException("不能禁言会议召集人。");
        if (!await db.Members.AnyAsync(m => m.Id == memberId && m.Status == MemberStatus.Active, ct))
            throw new DomainRuleException("该会员不存在或已不在册。");

        var participant = meeting.Participants.FirstOrDefault(p => p.MemberId == memberId);
        if (participant is null)
        {
            participant = new MeetingParticipant { MeetingId = id, MemberId = memberId };
            meeting.Participants.Add(participant);
        }

        participant.IsMuted = request.Muted;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, request.Muted ? "会议禁言" : "解除禁言", "meeting",
            $"会议 #{id} / 会员 #{memberId}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true, muted = participant.IsMuted });
    }

    /// <summary>
    /// 会议：发送消息，校验参会、禁言状态与字数限制。
    /// </summary>
    [HttpPost("{id:int}/messages")]
    public async Task<IActionResult> Message(int id, MeetingCreateMessage request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能在会议中发言。");
        var meeting = await db.Meetings.Include(m => m.Participants)
                          .FirstOrDefaultAsync(m => m.Id == id, ct)
                      ?? throw new KeyNotFoundException("会议不存在。");

        if (meeting.Status != MeetingStatus.Active) throw new DomainRuleException("会议未在进行中。");
        if (string.IsNullOrWhiteSpace(request.Content)) throw new DomainRuleException("发言内容不可为空。");
        if (request.Content.Length > 2000) throw new DomainRuleException("单次发言不应超过 2000 字。");

        var participant = meeting.Participants.FirstOrDefault(p => p.MemberId == member.Id);
        var isHost = meeting.HostId == member.Id;
        if (participant is null && !isHost)
            throw new UnauthorizedAccessException("仅与会人员可在会议中发言。");
        if (participant?.LeftAt is not null && !isHost)
            throw new DomainRuleException("您已离开会议，重新签到后方可发言。");
        if (participant?.IsMuted == true && !isHost)
            throw new DomainRuleException("您已被禁言，不能发言。");

        var message = new MeetingMessage { MeetingId = id, MemberId = member.Id, Content = request.Content.Trim() };
        db.MeetingMessages.Add(message);
        await db.SaveChangesAsync(ct);

        return Ok(new { message.Id, message.CreatedAt });
    }
}




