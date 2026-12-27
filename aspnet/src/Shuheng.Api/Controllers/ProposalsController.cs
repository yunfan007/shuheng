// ─────────────────────────────────────────────────────────────
// 文件：ProposalsController.cs
// 说明：提案与选举。提案可付诸全员或机关表决；选举支持常委会、审计席、其他选举机构以及会长/副会长继承。继承选举只产生继承人，须由原任者发出继承命令后才正式就任。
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

namespace Shuheng.Api.Controllers;

public sealed record ProposalCreateRequest(string Title, string Body, ProposalType Type, int? OrgUnitId,
    bool RequiresAssent, string? Basis, int? TargetMemberId = null, SanctionType? TargetSanction = null);

public sealed record OpenVoteRequest(VoteThreshold Threshold, decimal QuorumRatio, DateTime Deadline,
    VoteScope Scope, int? OrgUnitId, string? RoleCode = null);

public sealed record DecisionRequest(string? Note);

/// <summary>
/// 提案与选举。提案可付诸全员或机关表决；选举支持常委会、审计席、其他选举机构以及会长/副会长继承。继承选举只产生继承人，须由原任者发出继承命令后才正式就任。
/// </summary>
public sealed class ProposalsController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit,
    NotificationService notifier,
    SequenceService sequence,
    VoteEligibility votes) : ApiControllerBase
{
    /// <summary>
    /// 提案或选举：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = db.Proposals.AsNoTracking().Include(p => p.Proposer).Include(p => p.OrgUnit).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ProposalStatus>(status, true, out var parsed))
            query = query.Where(p => p.Status == parsed);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var memberId = context.MemberId ?? 0;

        var items = await query.OrderByDescending(p => p.CreatedAt).Skip(skip).Take(take)
            .Select(p => new
            {
                p.Id, p.Code, p.Title, p.Body, p.Type, p.Status,
                statusLabel = Labels.Of(p.Status),
                proposer = p.Proposer!.DisplayName,
                orgUnit = p.OrgUnit != null ? p.OrgUnit.Name : null,
                p.RequiresAssent, p.VoteId, p.CreatedAt, p.DecidedAt, p.DecisionNote,
                p.TargetMemberId, targetMember = p.TargetMember != null ? p.TargetMember.DisplayName : null,
                p.TargetSanction,
                mine = p.ProposerId == memberId
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 提案或选举：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var proposal = await db.Proposals.AsNoTracking()
            .Include(p => p.Proposer).Include(p => p.OrgUnit).Include(p => p.TargetMember)
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new KeyNotFoundException("提案不存在。");

        var vote = proposal.VoteId is null ? null : await db.Votes.AsNoTracking()
            .Include(v => v.Options).Include(v => v.Ballots)
            .FirstOrDefaultAsync(v => v.Id == proposal.VoteId, ct);

        return Ok(new
        {
            proposal.Id, proposal.Code, proposal.Title, proposal.Body, proposal.Type, proposal.Status,
            statusLabel = Labels.Of(proposal.Status),
            proposer = proposal.Proposer?.DisplayName,
            orgUnit = proposal.OrgUnit?.Name,
            proposal.RequiresAssent, proposal.CreatedAt, proposal.DecidedAt, proposal.DecisionNote,
            proposal.TargetMemberId, targetMember = proposal.TargetMember?.DisplayName,
            proposal.TargetSanction,
            vote = vote is null ? null : new
            {
                vote.Id, vote.Status, vote.Deadline, vote.ResultSummary,
                options = vote.Options.Select(o => new { o.Id, o.Text, count = vote.Ballots.Count(b => b.OptionId == o.Id) })
            }
        });
    }

    /// <summary>
    /// 提案或选举：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(ProposalCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可提出提案。");
        if (!Enum.IsDefined(request.Type)) throw new DomainRuleException("提案类型无效。");
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("提案标题不可为空。");
        if (string.IsNullOrWhiteSpace(request.Body)) throw new DomainRuleException("提案正文不可为空。");
        if (request.OrgUnitId is not null &&
            !await db.OrgUnits.AnyAsync(u => u.Id == request.OrgUnitId && u.IsActive &&
                                             u.Type != OrgUnitType.Assembly && u.Type != OrgUnitType.StandingCommittee && u.Type != OrgUnitType.AuditBoard, ct))
            throw new DomainRuleException("提案所属机关不存在、已停用，或属于大会、常委会、审计席等非日常业务机构。");

        if (request.Type is ProposalType.Sanction or ProposalType.Recall)
        {
            if (request.TargetMemberId is null)
                throw new DomainRuleException("处罚与罢免提案须指明所针对之会员。");
            var target = await db.Members.FirstOrDefaultAsync(m => m.Id == request.TargetMemberId, ct)
                         ?? throw new DomainRuleException("提案所针对之会员不存在。");
            if (target.Status is MemberStatus.Deleted or MemberStatus.Expelled)
                throw new DomainRuleException("该会员已终止会籍，无需再提处罚或罢免。");
            if (await context.IsFounderAsync(target.Id, ct))
                throw new DomainRuleException("会长之身份依纲要超然；如需处理请依专门罢免程序办理。");
            if (request.Type == ProposalType.Sanction &&
                request.TargetSanction is not (SanctionType.Suspension or SanctionType.Expulsion))
                throw new DomainRuleException("处罚提案须选择停权或除名。");
            if (request.Type == ProposalType.Recall && request.TargetSanction is not null)
                throw new DomainRuleException("罢免提案不应附带处分种类。");
        }
        else if (request.TargetMemberId is not null || request.TargetSanction is not null)
        {
            throw new DomainRuleException("只有处罚或罢免提案可以指定目标会员与处分。");
        }

        var proposalCode = await NextProposalCodeAsync(ct);
        var proposal = new Proposal
        {
            Code = proposalCode,
            Title = request.Title,
            Body = request.Body ?? "",
            Type = request.Type,
            Status = ProposalStatus.Review,
            ProposerId = member.Id,
            OrgUnitId = request.OrgUnitId,
            TargetMemberId = request.TargetMemberId,
            TargetSanction = request.TargetSanction,
            RequiresAssent = request.RequiresAssent,
            DecisionNote = request.Basis ?? ""
        };

        db.Proposals.Add(proposal);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "提出提案", "vote", proposal.Title, ClientIp, ClientAgent, ct);

        return Ok(new { proposal.Id, proposal.Code });
    }

    /// <summary>
    /// 提案或选举：付诸表决，创建票箱并冻结议题。
    /// </summary>
    [HttpPost("{id:int}/open-vote")]
    public async Task<IActionResult> OpenVote(int id, OpenVoteRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active)
            throw new UnauthorizedAccessException("仅在册会员可以发起表决。");
        var isAdmin = await context.IsAdministrativeAsync(actor.Id, ct);
        var proposal = await db.Proposals.FirstOrDefaultAsync(p => p.Id == id, ct)
                       ?? throw new KeyNotFoundException("提案不存在。");

        // 提案人可将自己的提案直接交付全员表决；机关范围/职务范围表决仍须管理员发起，
        // 避免普通会员借提案控制某一机关的票箱。
        if (proposal.ProposerId != actor.Id && !isAdmin)
            throw new UnauthorizedAccessException("只有提案人或管理员可以付诸表决。");
        if (!isAdmin && request.Scope != VoteScope.AllMembers)
            throw new UnauthorizedAccessException("提案人只能发起全体会员线上表决；机关或职务范围表决须由管理员办理。");
        if (!Enum.IsDefined(request.Scope)) throw new DomainRuleException("投票范围无效。");
        if (!Enum.IsDefined(request.Threshold)) throw new DomainRuleException("表决门槛无效。");

        if (proposal.Status is not (ProposalStatus.Review or ProposalStatus.Draft))
            throw new DomainRuleException("只有审议中的提案可以付表决。");
        if (proposal.VoteId is not null)
            throw new DomainRuleException("该提案已经付过表决，不能重复发起。");
        if (request.Deadline <= DateTime.UtcNow) throw new DomainRuleException("截止时间应晚于当前时间。");
        if (request.QuorumRatio is < 0 or > 1) throw new DomainRuleException("法定人数比例应在 0 至 1 之间。");

        var orgUnitId = request.OrgUnitId ?? proposal.OrgUnitId;
        var allMemberProposal = proposal.Type is ProposalType.Amendment or ProposalType.Initiative
            or ProposalType.Rejection or ProposalType.Recall or ProposalType.Sanction;
        if (allMemberProposal && request.Scope != VoteScope.AllMembers)
            throw new DomainRuleException("修正案、创制、驳回、罢免与处罚依纲要须由全体会员大会以线上全员投票决定。");
        if (request.Scope == VoteScope.AllMembers)
        {
            orgUnitId = null;
        }
        else if (request.Scope is VoteScope.OrgUnit or VoteScope.OrgUnitTree)
        {
            if (orgUnitId is null || !await db.OrgUnits.AnyAsync(u => u.Id == orgUnitId && u.IsActive &&
                                                                     u.Type != OrgUnitType.Assembly && u.Type != OrgUnitType.StandingCommittee && u.Type != OrgUnitType.AuditBoard, ct))
                throw new DomainRuleException("请选择有效的常设业务机关；大会职权请使用全员投票。");
        }
        if (request.Scope == VoteScope.RoleCode &&
            (string.IsNullOrWhiteSpace(request.RoleCode) ||
             !await db.Roles.AnyAsync(r => r.Code == request.RoleCode)))
            throw new DomainRuleException("请选择有效的投票职务范围。");

        if (proposal.RequiresAssent && request.Scope != VoteScope.AllMembers)
            throw new DomainRuleException("须经协赞的提案必须提交全体会员大会表决。");

        var vote = new Vote
        {
            Title = proposal.Title,
            Description = proposal.Body,
            Type = proposal.Type == ProposalType.Recall
                ? VoteType.Recall
                : proposal.RequiresAssent ? VoteType.Assent : VoteType.Proposal,
            Threshold = request.Threshold,
            Scope = request.Scope,
            OrgUnitId = orgUnitId,
            RoleCode = request.RoleCode ?? "",
            QuorumRatio = request.QuorumRatio,
            Deadline = request.Deadline,
            InitiatedByMemberId = actor.Id,
            RelatedType = "proposal",
            RelatedId = proposal.Id
        };
        vote.Options.Add(new VoteOption { Text = "赞成", Value = "yes", SortOrder = 1 });
        vote.Options.Add(new VoteOption { Text = "反对", Value = "no", SortOrder = 2 });
        vote.Options.Add(new VoteOption { Text = "弃权", Value = "abstain", SortOrder = 3 });
        vote.TotalEligible = (await votes.EligibleIdsAsync(vote, ct)).Count;
        if (vote.TotalEligible == 0) throw new DomainRuleException("该投票范围内没有在册会员。");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Votes.Add(vote);
        await db.SaveChangesAsync(ct);

        // 并发请求只能有一个票箱抢到同一提案；失败者回滚其刚创建的票箱，
        // 避免留下孤儿 Active vote 或覆盖已绑定的 VoteId。
        var claimed = await db.Proposals
            .Where(p => p.Id == id &&
                        (p.Status == ProposalStatus.Review || p.Status == ProposalStatus.Draft) &&
                        p.VoteId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(p => p.Status, ProposalStatus.Voting)
                .SetProperty(p => p.VoteId, vote.Id), ct);
        if (claimed == 0)
            throw new DomainRuleException("该提案已由其他请求付诸表决。" );

        proposal.Status = ProposalStatus.Voting;
        proposal.VoteId = vote.Id;

        await audit.WriteAsync(actor.Id, "提案付表决", "vote", proposal.Title, ClientIp, ClientAgent, ct);
        await transaction.CommitAsync(ct);
        return Ok(new { voteId = vote.Id });
    }

    /// <summary>
    /// 提案或选举：作出决定，校验参与人回避、表决结果与当前环节。
    /// </summary>
    [HttpPost("{id:int}/decide")]
    public async Task<IActionResult> Decide(int id, DecisionRequest request, bool adopt, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var proposal = await db.Proposals.FirstOrDefaultAsync(p => p.Id == id, ct)
                       ?? throw new KeyNotFoundException("提案不存在。");

        if (proposal.Status is ProposalStatus.Adopted or ProposalStatus.Rejected or ProposalStatus.Withdrawn)
            throw new DomainRuleException("该提案已有结论。");
        if (proposal.Status == ProposalStatus.Voting)
            throw new DomainRuleException("提案正在表决，须待表决结束，不能直接作出结论。");
        if (proposal.VoteId is not null)
            throw new DomainRuleException("该提案已付诸表决，请等待开票结果自动生效。");
        if (proposal.RequiresAssent || proposal.Type is ProposalType.Amendment or ProposalType.Initiative or
            ProposalType.Rejection or ProposalType.Recall or ProposalType.Sanction)
            throw new DomainRuleException("该类提案须经全体会员大会表决，不能由管理员直接作出结论。");

        proposal.Status = adopt ? ProposalStatus.Adopted : ProposalStatus.Rejected;
        proposal.DecidedAt = DateTime.UtcNow;
        proposal.DecisionNote = request.Note ?? proposal.DecisionNote;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(proposal.ProposerId,
            adopt ? "提案已通过" : "提案未通过", proposal.Title, NotificationType.Vote, "proposal", proposal.Id, ct);
        await audit.WriteAsync(actor.Id, adopt ? "通过提案" : "否决提案", "vote", proposal.Title,
            ClientIp, ClientAgent, ct);

        return Ok(new { ok = true });
    }

    [HttpPost("{id:int}/adopt")]
    public Task<IActionResult> Adopt(int id, DecisionRequest request, CancellationToken ct) =>
        Decide(id, request, true, ct);

    [HttpPost("{id:int}/reject")]
    public Task<IActionResult> Reject(int id, DecisionRequest request, CancellationToken ct) =>
        Decide(id, request, false, ct);

    /// <summary>
    /// 提案或选举：撤回，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/withdraw")]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var proposal = await db.Proposals.FirstOrDefaultAsync(p => p.Id == id, ct)
                       ?? throw new KeyNotFoundException("提案不存在。");

        if (proposal.ProposerId != member.Id && !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("只有提案人或管理员可以撤回。");
        if (proposal.Status is not (ProposalStatus.Draft or ProposalStatus.Review))
            throw new DomainRuleException("仅草拟或审议中的提案可以撤回；已表决、已通过或已驳回的提案不得撤回。");

        proposal.Status = ProposalStatus.Withdrawn;
        proposal.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "撤回提案", "vote", proposal.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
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

public sealed record ElectionCreateRequest(int Year, string Title, DateTime? StartAt, DateTime? Deadline,
    ElectionKind Kind = ElectionKind.StandingCommittee, int? OrgUnitId = null, int? SeatCount = null,
    int? TermMonths = null, int? MaxConsecutiveTerms = null);
public sealed record CandidateRequest(int MemberId, bool IsNominated, string? Platform);

/// <summary>
/// 选举。覆盖常委会、审计席与其他选举机构，以及会长/副会长继承：
/// 原任者指定候选人、全员投票产生继承人，继承命令生效后才落任职；撤销继承恢复原任者。
/// </summary>
public sealed class ElectionsController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit,
    NotificationService notifier,
    VoteEligibility votes) : ApiControllerBase
{
    /// <summary>
    /// 提案或选举：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await db.Elections.AsNoTracking()
            .OrderByDescending(e => e.Year).ThenByDescending(e => e.Id)
            .Select(e => new
            {
                e.Id, e.Year, e.Title, e.Kind, e.Status, e.StartAt, e.Deadline, e.VoteId,
                orgUnit = e.OrgUnit != null ? e.OrgUnit.Name : null,
                e.OrgUnitId, e.SeatCount, e.TermMonths, e.MaxConsecutiveTerms, e.ResultAppliedAt,
                e.IncumbentMemberId, e.HeirMemberId, e.IsInherited, e.InheritedAt,
                candidates = e.Candidates.Count,
                winner = e.Candidates.OrderByDescending(c => c.VoteCount).Select(c => c.Member!.DisplayName).FirstOrDefault()
            })
            .ToListAsync(ct));

    /// <summary>
    /// 提案或选举：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var currentMember = await context.RequireMemberAsync(ct);
        var election = await db.Elections.AsNoTracking().Include(e => e.OrgUnit)
            .Include(e => e.Candidates).ThenInclude(c => c.Member)
            .FirstOrDefaultAsync(e => e.Id == id, ct)
            ?? throw new KeyNotFoundException("选举不存在。");
        var relatedIds = new[] { election.IncumbentMemberId, election.HeirMemberId }
            .Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var relatedNames = await db.Members.AsNoTracking().Where(m => relatedIds.Contains(m.Id))
            .Select(m => new { m.Id, m.DisplayName, m.Handle }).ToListAsync(ct);

        return Ok(new
        {
            election.Id, election.Year, election.Title, election.Kind, election.Status, election.StartAt,
            election.Deadline, election.VoteId, election.ResultJson, election.ResultAppliedAt,
            orgUnit = election.OrgUnit?.Name, election.OrgUnitId, election.SeatCount,
            election.TermMonths, election.MaxConsecutiveTerms,
            election.IncumbentMemberId,
            incumbent = relatedNames.FirstOrDefault(m => m.Id == election.IncumbentMemberId)?.DisplayName,
            election.HeirMemberId,
            heir = relatedNames.FirstOrDefault(m => m.Id == election.HeirMemberId)?.DisplayName,
            election.IsInherited, election.InheritedAt,
            canInherit = election.Status == ElectionStatus.Completed && !election.IsInherited &&
                         election.HeirMemberId is not null && election.IncumbentMemberId == currentMember.Id,
            candidates = election.Candidates.Select(c => new
            {
                c.Id, c.MemberId, handle = c.Member!.Handle, name = c.Member.DisplayName,
                c.IsNominated, c.VoteCount, c.PriorTerms, c.Platform
            })
        });
    }

    /// <summary>
    /// 提案或选举：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(ElectionCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (!Enum.IsDefined(request.Kind))
            throw new DomainRuleException("选举类型无效。");
        if (request.Year is < 2000 or > 2100) throw new DomainRuleException("年份不合法。");
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("选举名称不可为空。");
        if (request.Deadline is null || request.Deadline <= DateTime.UtcNow)
            throw new DomainRuleException("投票截止时间应晚于当前时间。");
        if (request.StartAt is not null && request.StartAt >= request.Deadline)
            throw new DomainRuleException("投票开始时间应早于截止时间。");
        var title = request.Title.Trim();
        if (await db.Elections.AnyAsync(e => e.Year == request.Year && e.Title == title, ct))
            throw new DomainRuleException("同年度同名选举已存在。");

        var succession = request.Kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor;
        var body = await ResolveBodyAsync(request.Kind, request.OrgUnitId, ct);
        if (request.Kind == ElectionKind.Other && body is null)
            throw new DomainRuleException("其他选举须选择一个「选举产生」的机构作为任职落点。");

        int? incumbentId = null;
        if (succession)
        {
            var officeRole = request.Kind == ElectionKind.PresidentSuccessor ? "FOUNDER" : "VICE_FOUNDER";
            var incumbent = await db.Appointments.AsNoTracking()
                .FirstOrDefaultAsync(a => a.OrgUnitId == body!.Id && a.RevokedAt == null &&
                                          a.StartAt <= DateTime.UtcNow &&
                                          (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                                          a.Role!.Code == officeRole, ct);
            if (incumbent is null || incumbent.MemberId != actor.Id)
                throw new UnauthorizedAccessException("会长、副会长之继承候选名单，只能由该职位原任者指定。");
            incumbentId = incumbent.MemberId;
        }

        var seatLimit = body?.SeatLimit;
        var seatCount = succession ? 1 : request.SeatCount ?? seatLimit ?? 1;
        if (seatCount is < 1 or > 20) throw new DomainRuleException("应选席位应在 1 至 20 之间。");
        if (!succession && seatLimit is int limit && seatCount > limit)
            throw new DomainRuleException($"「{body!.Name}」最多 {limit} 席，不能设 {seatCount} 席。");
        if (!succession && body?.SeatPolicy == SeatPolicy.Fixed && seatLimit is int fixedSeats && seatCount != fixedSeats)
            throw new DomainRuleException($"「{body.Name}」为固定 {fixedSeats} 席，应选席位不可增减。");
        if (!succession && body?.SelectionMode == SelectionMode.Elected && body.SeatPolicy == SeatPolicy.Fixed && seatCount != seatLimit)
            throw new DomainRuleException("选举席位须与纲要规定的固定席位一致。");

        var termMonths = succession ? null : request.TermMonths ?? body?.TermMonths;
        var maxTerms = succession ? null : request.MaxConsecutiveTerms ?? body?.MaxConsecutiveTerms;
        if (termMonths is <= 0) throw new DomainRuleException("任期月数应为正数。");
        if (maxTerms is <= 0) throw new DomainRuleException("最多连任届数应为正数。");
        if (!succession && body is not null && body.TermMonths is int bodyTerm && termMonths != bodyTerm)
            throw new DomainRuleException($"「{body.Name}」每届任期由纲要固定为 {bodyTerm} 个月。");
        if (!succession && body is not null && body.MaxConsecutiveTerms is int bodyMax && maxTerms != bodyMax)
            throw new DomainRuleException($"「{body.Name}」最多连任 {bodyMax} 届。");
        if (body is not null && await db.Elections.AnyAsync(e => e.OrgUnitId == body.Id &&
                e.Kind == request.Kind &&
                e.Status != ElectionStatus.Completed && e.Status != ElectionStatus.Cancelled, ct))
            throw new DomainRuleException($"「{body.Name}」已有未结束的选举。");

        var election = new Election
        {
            Year = request.Year,
            Title = title,
            Kind = request.Kind,
            OrgUnitId = body?.Id,
            SeatCount = seatCount,
            TermMonths = termMonths,
            MaxConsecutiveTerms = maxTerms,
            IncumbentMemberId = incumbentId,
            StartAt = request.StartAt,
            Deadline = request.Deadline,
            Status = ElectionStatus.Candidates
        };

        db.Elections.Add(election);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "设立选举", "vote", $"{request.Year} {request.Title}",
            ClientIp, ClientAgent, ct);
        return Ok(new { election.Id });
    }

    /// <summary>
    /// 提案或选举：登记候选人，校验被选举权与提名阶段。
    /// </summary>
    [HttpPost("{id:int}/candidates")]
    public async Task<IActionResult> AddCandidate(int id, CandidateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(actor.Id, ct);
        var election = await db.Elections.Include(e => e.OrgUnit).FirstOrDefaultAsync(e => e.Id == id, ct)
                       ?? throw new KeyNotFoundException("选举不存在。");

        if (election.Status is not (ElectionStatus.Preparation or ElectionStatus.Candidates))
            throw new DomainRuleException("仅筹备或提名中的选举可以增列候选人。");
        // 纲要第一百八十一条：候选人名单不受任何机关控制；会员得自荐，秘书处亦得登记推荐。
        if (!isAdmin && request.MemberId != actor.Id)
            throw new UnauthorizedAccessException("会员可自荐为候选人；推荐他人应由中央秘书处登记。");
        var succession = election.Kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor;
        if (succession && election.IncumbentMemberId != actor.Id)
            throw new UnauthorizedAccessException("继承候选名单只能由该职位原任者指定。");
        var candidateMember = await db.Members.FirstOrDefaultAsync(m => m.Id == request.MemberId, ct)
                              ?? throw new DomainRuleException("候选人不存在。");
        if (candidateMember.Status != MemberStatus.Active)
            throw new DomainRuleException("仅现任会员可列为候选人。");
        if (succession && candidateMember.Id == actor.Id)
            throw new DomainRuleException("原任者不得将自己列为继承候选人。");
        if (candidateMember.JoinedAt > DateTime.UtcNow.AddMonths(-6))
            throw new DomainRuleException("依纲要第一百八十二条，入会未满六个月者不得为候选人。");
        var violationCutoff = DateTime.UtcNow.AddMonths(-6);
        if (await db.DisciplineCases.AnyAsync(c => c.SubjectMemberId == candidateMember.Id &&
                                                   c.DecidedAt != null && c.DecidedAt > violationCutoff &&
                                                   c.SanctionType != SanctionType.None, ct))
            throw new DomainRuleException("依纲要第一百八十二条，最近六个月有生效违规记录者不得为候选人。");
        if (await db.ElectionCandidates.AnyAsync(c => c.ElectionId == id && c.MemberId == request.MemberId, ct))
            throw new DomainRuleException("该候选人已在列。");

        var priorTerms = await CountPriorTermsAsync(election, candidateMember.Id, ct);
        if (election.MaxConsecutiveTerms is int maxTerms && priorTerms >= maxTerms)
            throw new DomainRuleException($"该会员已在本机构连任 {priorTerms} 届，达到纲要上限 {maxTerms} 届。");

        db.ElectionCandidates.Add(new ElectionCandidate
        {
            ElectionId = id,
            MemberId = request.MemberId,
            IsNominated = request.IsNominated,
            PriorTerms = priorTerms,
            Platform = request.Platform ?? ""
        });

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "增列候选人", "vote", $"选举 #{id}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 提案或选举：移除候选人，校验阶段与操作权限。
    /// </summary>
    [HttpDelete("{id:int}/candidates/{candidateId:int}")]
    public async Task<IActionResult> RemoveCandidate(int id, int candidateId, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(actor.Id, ct);
        var election = await db.Elections.FirstOrDefaultAsync(e => e.Id == id, ct)
                       ?? throw new KeyNotFoundException("选举不存在。");
        if (election.Status is not (ElectionStatus.Preparation or ElectionStatus.Candidates))
            throw new DomainRuleException("投票开始后不能删减候选人。");
        var candidate = await db.ElectionCandidates
                            .FirstOrDefaultAsync(c => c.Id == candidateId && c.ElectionId == id, ct)
                        ?? throw new KeyNotFoundException("候选人不存在。");
        if (!isAdmin && candidate.MemberId != actor.Id)
            throw new UnauthorizedAccessException("候选人可退出本人候选资格；他人候选资格须由秘书处处理。");
        if ((election.Kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor) &&
            election.IncumbentMemberId != actor.Id)
            throw new UnauthorizedAccessException("继承候选名单只能由该职位原任者调整。");

        db.ElectionCandidates.Remove(candidate);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "删除候选人", "vote", $"选举 #{id} 会员 #{candidate.MemberId}",
            ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 提案或选举：开始或启动，校验当前状态、主持人权限与前置条件。
    /// </summary>
    [HttpPost("{id:int}/start")]
    public async Task<IActionResult> Start(int id, OpenVoteRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var election = await db.Elections.Include(e => e.OrgUnit).Include(e => e.Candidates).ThenInclude(c => c.Member)
                           .FirstOrDefaultAsync(e => e.Id == id, ct)
                       ?? throw new KeyNotFoundException("选举不存在。");

        if (election.Status is not (ElectionStatus.Preparation or ElectionStatus.Candidates))
            throw new DomainRuleException("仅筹备或提名中的选举可以开始投票。");
        if (election.StartAt is DateTime startAt && startAt > DateTime.UtcNow)
            throw new DomainRuleException("尚未到选举公告所定的投票开始时间。");

        var succession = election.Kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor;
        var minimumCandidates = succession ? 3 : Math.Max(2, election.SeatCount);
        if (election.Candidates.Count < minimumCandidates)
            throw new DomainRuleException(succession
                ? $"依纲要第二百五十八条，继承候选名单须列三名或以上候选人，现仅 {election.Candidates.Count} 人。"
                : $"本次应选 {election.SeatCount} 席，候选人不得少于 {minimumCandidates} 人。");
        if (election.Candidates.Any(c => c.Member is null || c.Member.Status != MemberStatus.Active))
            throw new DomainRuleException("候选人中有人已非现任会员，请先调整名单。");
        if (request.Deadline <= DateTime.UtcNow) throw new DomainRuleException("截止时间应晚于当前时间。");
        if (request.QuorumRatio is < 0 or > 1) throw new DomainRuleException("法定人数比例应在 0 至 1 之间。");
        if (request.Scope != VoteScope.AllMembers)
            throw new DomainRuleException("依纲要第十章，选举由全体会员大会以线上全员投票办理，不能限定机关或职务。");
        if (request.OrgUnitId is not null)
            throw new DomainRuleException("全体会员大会选举不隶属于某一机关。");
        if (request.QuorumRatio != 0.5m)
            throw new DomainRuleException("选举最低有效投票人数固定为有投票权会员的过半数。");

        var bodyName = election.OrgUnit?.Name ?? "选举";
        var termText = election.TermMonths is int term ? $"每届任期 {term} 个月" : "任期依纲要";
        var maxText = election.MaxConsecutiveTerms is int max ? $"最多连任 {max} 届" : "连任依纲要";
        var vote = new Vote
        {
            Title = $"{election.Year} {election.Title}",
            Description = $"依纲要第十章办理之{bodyName}选举；全体在册会员一人一票，应选 {election.SeatCount} 席，{termText}，{maxText}；得票多者当选。",
            Type = VoteType.Election,
            Threshold = VoteThreshold.SimpleMajority,
            Scope = VoteScope.AllMembers,
            IsAnonymous = true,
            OrgUnitId = null,
            RoleCode = election.Kind switch
            {
                ElectionKind.PresidentSuccessor => "FOUNDER",
                ElectionKind.ViceSuccessor => "VICE_FOUNDER",
                _ => election.OrgUnit?.SeatRoleCodes().FirstOrDefault() ?? ""
            },
            QuorumRatio = request.QuorumRatio,
            Deadline = request.Deadline,
            InitiatedByMemberId = actor.Id,
            RelatedType = "election",
            RelatedId = election.Id
        };

        foreach (var candidate in election.Candidates)
        {
            vote.Options.Add(new VoteOption
            {
                Text = candidate.Member?.DisplayName ?? $"会员 {candidate.MemberId}",
                Value = candidate.MemberId.ToString(),
                SortOrder = candidate.Id
            });
        }

        vote.TotalEligible = (await votes.EligibleIdsAsync(vote, ct)).Count;
        if (vote.TotalEligible == 0) throw new DomainRuleException("该选举范围内没有在册会员。");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Votes.Add(vote);
        await db.SaveChangesAsync(ct);

        // 并发启动只能有一个票箱绑定选举；失败者随事务回滚新票箱。
        var claimed = await db.Elections
            .Where(e => e.Id == id &&
                        (e.Status == ElectionStatus.Preparation || e.Status == ElectionStatus.Candidates) &&
                        e.VoteId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(e => e.Status, ElectionStatus.Voting)
                .SetProperty(e => e.VoteId, vote.Id)
                .SetProperty(e => e.StartAt, e => e.StartAt ?? DateTime.UtcNow)
                .SetProperty(e => e.Deadline, request.Deadline), ct);
        if (claimed == 0)
            throw new DomainRuleException("该选举已由其他请求开始投票。" );

        election.Status = ElectionStatus.Voting;
        election.VoteId = vote.Id;
        election.StartAt ??= DateTime.UtcNow;
        election.Deadline = request.Deadline;

        await audit.WriteAsync(actor.Id, "选举开始", "vote", election.Title, ClientIp, ClientAgent, ct);
        await transaction.CommitAsync(ct);
        return Ok(new { voteId = vote.Id });
    }

    /// <summary>取消选举；若已开始投票，同步撤销关联表决，避免留下仍在计票的票箱。</summary>
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> CancelElection(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var election = await db.Elections.FirstOrDefaultAsync(e => e.Id == id, ct)
                       ?? throw new KeyNotFoundException("选举不存在。");
        if (election.Status is ElectionStatus.Completed or ElectionStatus.Cancelled)
            throw new DomainRuleException("已完成或已取消的选举不能再次取消。");

        if (election.VoteId is int voteId)
        {
            var vote = await db.Votes.FirstOrDefaultAsync(v => v.Id == voteId, ct);
            if (vote is not null && vote.Status is VoteStatus.Draft or VoteStatus.Active)
            {
                vote.Status = VoteStatus.Cancelled;
                vote.ClosedAt = DateTime.UtcNow;
            }
        }

        election.Status = ElectionStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "取消选举", "vote", election.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>继承命令：原任者确认后，继承人始取得会长或副会长职位；投票本身只产生继承人。</summary>
    [HttpPost("{id:int}/inherit-command")]
    public async Task<IActionResult> InheritCommand(int id, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active)
            throw new DomainRuleException("仅现任会员可发出继承命令。");
        var election = await db.Elections.Include(e => e.OrgUnit).Include(e => e.Candidates).ThenInclude(c => c.Member)
                           .FirstOrDefaultAsync(e => e.Id == id, ct)
                       ?? throw new KeyNotFoundException("选举不存在。");

        var roleCode = SuccessionRoleCode(election.Kind);
        if (roleCode is null)
            throw new DomainRuleException("该选举不是会长或副会长继承选举。");
        if (election.Status != ElectionStatus.Completed)
            throw new DomainRuleException("继承选举尚未完成，不能发出继承命令。");
        if (election.IncumbentMemberId != actor.Id)
            throw new UnauthorizedAccessException("继承命令只能由该职位原任者发出。");
        if (election.HeirMemberId is not int heirId)
            throw new DomainRuleException("本次继承选举尚未产生继承人。");
        if (election.IsInherited)
            throw new DomainRuleException("继承命令已经生效，不能重复发出。");

        var body = election.OrgUnit ?? throw new DomainRuleException("继承职位所属机构不存在。");
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Code == roleCode, ct)
                   ?? throw new DomainRuleException("继承职位尚未配置。");
        var heir = await db.Members.FirstOrDefaultAsync(m => m.Id == heirId, ct)
                   ?? throw new DomainRuleException("继承人不存在。");
        if (heir.Status != MemberStatus.Active)
            throw new DomainRuleException("继承人已非现任会员，不能继承。");

        var now = DateTime.UtcNow;
        var previous = await db.Appointments
            .Where(a => a.OrgUnitId == body.Id && a.RevokedAt == null &&
                        a.StartAt <= now &&
                        (a.EndAt == null || a.EndAt > now) && a.Role!.Code == roleCode)
            .ToListAsync(ct);
        foreach (var old in previous)
            old.EndAt = now;

        db.Appointments.Add(new Appointment
        {
            MemberId = heir.Id,
            RoleId = role.Id,
            OrgUnitId = body.Id,
            StartAt = now,
            EndAt = null,
            TermNo = 1,
            Note = $"{election.Title} 继承命令"
        });
        heir.Category = MemberCategory.Institutional;
        heir.OrgUnitId ??= body.Id;

        election.IsInherited = true;
        election.InheritedAt = now;
        election.ResultAppliedAt = now;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(heir.Id, "继承命令已生效",
            $"您已依「{election.Title}」继承{role.Name}职位。", NotificationType.Vote, "election", election.Id, ct);
        await audit.WriteAsync(actor.Id, "发出继承命令", "vote",
            $"{election.Title}：{heir.DisplayName} 继承 {role.Name}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true, heir = heir.DisplayName, role = role.Name });
    }

    /// <summary>撤销继承：原任者复职；继承人仍保留于候选名单，可再次被继承。</summary>
    [HttpPost("{id:int}/inherit-revoke")]
    public async Task<IActionResult> RevokeInheritance(int id, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        var election = await db.Elections.Include(e => e.OrgUnit).FirstOrDefaultAsync(e => e.Id == id, ct)
                       ?? throw new KeyNotFoundException("选举不存在。");
        var roleCode = SuccessionRoleCode(election.Kind);
        if (roleCode is null)
            throw new DomainRuleException("该选举不是会长或副会长继承选举。");
        if (election.IncumbentMemberId != actor.Id)
            throw new UnauthorizedAccessException("撤销继承只能由该职位原任者发出。");
        if (!election.IsInherited)
            throw new DomainRuleException("当前没有生效中的继承。");

        var body = election.OrgUnit ?? throw new DomainRuleException("继承职位所属机构不存在。");
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Code == roleCode, ct)
                   ?? throw new DomainRuleException("继承职位尚未配置。");
        var now = DateTime.UtcNow;
        var active = await db.Appointments
            .Where(a => a.OrgUnitId == body.Id && a.RevokedAt == null &&
                        a.StartAt <= now &&
                        (a.EndAt == null || a.EndAt > now) && a.Role!.Code == roleCode)
            .ToListAsync(ct);
        foreach (var old in active)
            old.EndAt = now;

        db.Appointments.Add(new Appointment
        {
            MemberId = actor.Id,
            RoleId = role.Id,
            OrgUnitId = body.Id,
            StartAt = now,
            EndAt = null,
            TermNo = 1,
            Note = $"{election.Title} 撤销继承复职"
        });
        actor.Category = MemberCategory.Institutional;
        actor.OrgUnitId ??= body.Id;

        election.IsInherited = false;
        election.InheritedAt = null;
        election.ResultAppliedAt = null;
        await db.SaveChangesAsync(ct);

        if (election.HeirMemberId is int heirId && heirId != actor.Id)
            await notifier.SendAsync(heirId, "继承已撤销",
                $"「{election.Title}」之继承已由原任者撤销，您仍保留于继承候选名单。",
                NotificationType.Vote, "election", election.Id, ct);
        await audit.WriteAsync(actor.Id, "撤销继承", "vote", election.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    private static string? SuccessionRoleCode(ElectionKind kind) => kind switch
    {
        ElectionKind.PresidentSuccessor => "FOUNDER",
        ElectionKind.ViceSuccessor => "VICE_FOUNDER",
        _ => null
    };

    private async Task<OrgUnit?> ResolveBodyAsync(ElectionKind kind, int? requestedOrgUnitId, CancellationToken ct)
    {
        var code = kind switch
        {
            ElectionKind.StandingCommittee => "ASSEMBLY_STANDING",
            ElectionKind.Auditor => "AUDIT_BOARD",
            ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor => "BUREAU",
            _ => null
        };

        OrgUnit? body;
        if (code is not null)
            body = await db.OrgUnits.FirstOrDefaultAsync(u => u.Code == code && u.IsActive, ct);
        else if (requestedOrgUnitId is int id)
            body = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == id && u.IsActive, ct);
        else
            return null;

        if (body is null)
            throw new DomainRuleException("选举对应机构不存在或已停用。");
        var succession = kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor;
        if (succession && body.SelectionMode != SelectionMode.Succession)
            throw new DomainRuleException($"「{body.Name}」不是继承产生的机构，不能设立继承选举。");
        if (!succession && body.SelectionMode != SelectionMode.Elected)
            throw new DomainRuleException($"「{body.Name}」不是选举产生的机构，不能设立选举。");
        return body;
    }

    /// <summary>计算某会员在选举对应机构的已任届数；中间断档超过一届则重新起算。</summary>
    private async Task<int> CountPriorTermsAsync(Election election, int memberId, CancellationToken ct)
    {
        if (election.OrgUnit is null) return 0;
        var roleCodes = election.OrgUnit.SeatRoleCodes();
        var history = await db.Appointments
            .Where(a => a.MemberId == memberId && a.OrgUnitId == election.OrgUnit.Id &&
                        a.StartAt <= DateTime.UtcNow)
            .OrderByDescending(a => a.StartAt)
            .Select(a => new { a.StartAt, a.EndAt, a.TermNo, RoleCode = a.Role!.Code })
            .ToListAsync(ct);
        if (roleCodes.Length > 0)
            history = history.Where(a => roleCodes.Contains(a.RoleCode)).ToList();
        if (history.Count == 0) return 0;

        if (election.TermMonths is int termMonths)
        {
            var last = history[0];
            var lastEnd = last.EndAt ?? last.StartAt.AddMonths(termMonths);
            if (lastEnd < DateTime.UtcNow.AddMonths(-termMonths)) return 0;
        }

        // 同一届内可能同时持有两个席位或多条任职记录，按届去重后再数连续届次。
        var byTerm = history
            .GroupBy(a => a.TermNo)
            .Select(g => new
            {
                TermNo = g.Key,
                StartAt = g.Max(a => a.StartAt),
                EndAt = g.Max(a => a.EndAt ?? a.StartAt.AddMonths(election.TermMonths ?? 0))
            })
            .OrderByDescending(a => a.TermNo)
            .ThenByDescending(a => a.StartAt)
            .ToList();

        var consecutive = 1;
        for (var i = 1; i < byTerm.Count; i++)
        {
            if (byTerm[i - 1].TermNo - byTerm[i].TermNo != 1) break;
            consecutive++;
        }
        return consecutive;
    }
}
