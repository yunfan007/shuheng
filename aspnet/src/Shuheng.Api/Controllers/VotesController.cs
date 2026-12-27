// ─────────────────────────────────────────────────────────────
// 文件：VotesController.cs
// 说明：表决与选举计票。支持全员/机关/机关树/职务范围，实名或匿名，过半/三分之二/全体一致门槛；达到期限自动开票；选举结果按得票顺序落任职，提案结果回写提案状态并执行处分、罢免或预算等后续动作。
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

public sealed record VoteCreateRequest(string Title, string? Description, VoteType Type, VoteThreshold Threshold,
    VoteScope Scope, int? OrgUnitId, string? RoleCode, decimal QuorumRatio, DateTime? Deadline,
    bool IsAnonymous, string? RelatedType, int? RelatedId);

public sealed record BallotRequest(int OptionId);

/// <summary>
/// 表决与选举计票。支持全员/机关/机关树/职务范围，实名或匿名，过半/三分之二/全体一致门槛；达到期限自动开票；选举结果按得票顺序落任职，提案结果回写提案状态并执行处分、罢免或预算等后续动作。
/// </summary>
public sealed class VotesController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit,
    NotificationService notifier,
    VoteEligibility eligibility) : ApiControllerBase
{
    /// <summary>
    /// 表决：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        await CloseExpiredAsync(ct);

        var query = db.Votes.AsNoTracking().Include(v => v.InitiatedBy).AsQueryable();
        var memberId = context.MemberId ?? 0;
        var isAdmin = memberId != 0 && await context.IsAdministrativeAsync(memberId, ct);
        if (!isAdmin) query = query.Where(v => v.Status != VoteStatus.Draft);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<VoteStatus>(status, true, out var parsed))
            query = query.Where(v => v.Status == parsed);

        var all = await query.Include(v => v.Ballots).OrderByDescending(v => v.CreatedAt).ToListAsync(ct);
        if (!isAdmin)
        {
            var visible = new List<Vote>();
            foreach (var vote in all)
            {
                if (vote.Scope == VoteScope.AllMembers ||
                    (await EligibleIdsAsync(vote, ct)).Contains(memberId))
                    visible.Add(vote);
            }
            all = visible;
        }

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = all.Count;
        var items = all.Skip(skip).Take(take)
            .Select(v => new
            {
                v.Id, v.Title, v.Type, v.Status, v.Threshold, v.Scope, v.Deadline,
                statusLabel = Labels.Of(v.Status),
                initiatedBy = v.InitiatedBy!.DisplayName,
                v.TotalEligible,
                cast = v.Ballots.Count,
                voted = v.Ballots.Any(b => b.MemberId == memberId),
                v.ResultSummary
            })
            .ToList();

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 表决：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        await CloseExpiredAsync(ct);

        var vote = await db.Votes.AsNoTracking()
            .Include(v => v.InitiatedBy).Include(v => v.Options).Include(v => v.Ballots)
            .FirstOrDefaultAsync(v => v.Id == id, ct)
            ?? throw new KeyNotFoundException("表决不存在。");

        var memberId = context.MemberId ?? 0;
        var eligible = await EligibleIdsAsync(vote, ct);
        var isAdmin = memberId != 0 && await context.IsAdministrativeAsync(memberId, ct);
        if (!isAdmin && vote.Status == VoteStatus.Draft)
            throw new UnauthorizedAccessException("草拟中的表决尚未公布。");
        if (!isAdmin && vote.Scope != VoteScope.AllMembers && !eligible.Contains(memberId))
            throw new UnauthorizedAccessException("您不属于本次表决范围，不能查阅。");
        var myBallot = vote.Ballots.FirstOrDefault(b => b.MemberId == memberId);

        var counts = vote.Options
            .Select(o => new
            {
                o.Id, o.Text, o.Value,
                count = vote.Ballots.Count(b => b.OptionId == o.Id)
            })
            .OrderBy(o => o.Id)
            .ToList();

        // 匿名表决不披露投票人；实名表决仅向管理员给出名单。
        var voters = vote.IsAnonymous || !isAdmin
            ? null
            : vote.Ballots.Select(b => new { b.MemberId, b.OptionId, b.CastAt }).ToList();

        return Ok(new
        {
            vote.Id, vote.Title, vote.Description, vote.Type, vote.Status, vote.Threshold, vote.Scope,
            vote.OrgUnitId, vote.RoleCode, vote.QuorumRatio, vote.Deadline, vote.CreatedAt, vote.ClosedAt,
            statusLabel = Labels.Of(vote.Status),
            initiatedBy = vote.InitiatedBy?.DisplayName,
            vote.TotalEligible, eligibleCount = eligible.Count,
            canVote = vote.Status == VoteStatus.Active && eligible.Contains(memberId) && myBallot is null,
            myOptionId = myBallot?.OptionId,
            options = counts,
            vote.ResultSummary, voters
        });
    }

    /// <summary>
    /// 表决：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(VoteCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("表决题目不可为空。");
        if (!Enum.IsDefined(request.Type)) throw new DomainRuleException("表决类型无效。");
        if (!Enum.IsDefined(request.Threshold)) throw new DomainRuleException("表决门槛无效。");
        if (!Enum.IsDefined(request.Scope)) throw new DomainRuleException("投票范围无效。");
        if (request.Type == VoteType.Election)
            throw new DomainRuleException("选举须通过选举模块发起，不能以一般表决代替。");
        var settingKey = request.Type == VoteType.Recall ? "vote.removal_hours" : "vote.default_hours";
        var settingText = await db.Settings.AsNoTracking()
            .Where(s => s.Key == settingKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        var fallbackHours = request.Type == VoteType.Recall
            ? GovernanceDefaults.RemovalVoteDurationHours
            : GovernanceDefaults.VoteDurationHours;
        var hours = int.TryParse(settingText, out var configuredHours) && configuredHours is > 0 and <= 24 * 30
            ? configuredHours
            : fallbackHours;
        var deadline = request.Deadline ?? DateTime.UtcNow.AddHours(hours);
        if (deadline <= DateTime.UtcNow) throw new DomainRuleException("截止时间应晚于当前时间。");
        if (request.QuorumRatio is < 0 or > 1) throw new DomainRuleException("法定人数比例应在 0 至 1 之间。");
        if (request.Type == VoteType.Assembly && request.Scope != VoteScope.AllMembers)
            throw new DomainRuleException("全体会员大会表决即线上全员投票，投票范围必须是全体在册会员。");
        if (request.Scope == VoteScope.AllMembers && request.OrgUnitId is not null)
            throw new DomainRuleException("全员投票不隶属于某一机关，请留空机关范围。");

        switch (request.Scope)
        {
            case VoteScope.OrgUnit:
            case VoteScope.OrgUnitTree:
                if (request.OrgUnitId is null ||
                    !await db.OrgUnits.AnyAsync(u => u.Id == request.OrgUnitId && u.IsActive &&
                                                     u.Type != OrgUnitType.Assembly && u.Type != OrgUnitType.StandingCommittee && u.Type != OrgUnitType.AuditBoard, ct))
                    throw new DomainRuleException("请选择有效的常设业务机关；大会职权请使用全员投票。");
                break;
            case VoteScope.RoleCode:
                if (string.IsNullOrWhiteSpace(request.RoleCode) ||
                    !await db.Roles.AnyAsync(r => r.Code == request.RoleCode))
                    throw new DomainRuleException("请选择有效的投票职务范围。");
                break;
        }

        var vote = new Vote
        {
            Title = request.Title,
            Description = request.Description ?? "",
            Type = request.Type,
            Threshold = request.Threshold,
            Scope = request.Scope,
            OrgUnitId = request.OrgUnitId,
            RoleCode = request.RoleCode ?? "",
            QuorumRatio = request.QuorumRatio,
            IsAnonymous = request.IsAnonymous,
            Deadline = deadline,
            InitiatedByMemberId = actor.Id,
            RelatedType = request.RelatedType ?? "",
            RelatedId = request.RelatedId
        };

        vote.Options.Add(new VoteOption { Text = "赞成", Value = "yes", SortOrder = 1 });
        vote.Options.Add(new VoteOption { Text = "反对", Value = "no", SortOrder = 2 });
        vote.Options.Add(new VoteOption { Text = "弃权", Value = "abstain", SortOrder = 3 });

        vote.TotalEligible = (await EligibleIdsAsync(vote, ct)).Count;
        if (vote.TotalEligible == 0) throw new DomainRuleException("该投票范围内没有在册会员，无法发起表决。");

        db.Votes.Add(vote);
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(actor.Id, "发起表决", "vote", vote.Title, ClientIp, ClientAgent, ct);
        return Ok(new { vote.Id });
    }

    /// <summary>
    /// 表决：投票，校验选民资格、投票范围与是否已投。
    /// </summary>
    [HttpPost("{id:int}/ballot")]
    public async Task<IActionResult> Cast(int id, BallotRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        await CloseExpiredAsync(ct);

        var vote = await db.Votes.Include(v => v.Options).Include(v => v.Ballots)
            .FirstOrDefaultAsync(v => v.Id == id, ct)
            ?? throw new KeyNotFoundException("表决不存在。");

        if (vote.Status != VoteStatus.Active) throw new DomainRuleException("本次表决已结束。");
        if (vote.Deadline <= DateTime.UtcNow) throw new DomainRuleException("已过表决截止时间。");
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员享有表决权。");

        var option = vote.Options.FirstOrDefault(o => o.Id == request.OptionId)
                     ?? throw new DomainRuleException("选项不存在。");

        if (vote.Ballots.Any(b => b.MemberId == member.Id))
            throw new DomainRuleException("已投过票，不得重投或改投。");

        var eligible = await EligibleIdsAsync(vote, ct);
        if (!eligible.Contains(member.Id)) throw new DomainRuleException("您不属于本次表决的应投票人范围。");

        vote.Ballots.Add(new VoteBallot { MemberId = member.Id, OptionId = option.Id });
        // TotalEligible 是开票时的选民快照。会员状态变化只影响其能否继续投票，
        // 不得在投票期间把新出现的会员并入分母，否则法定人数与投票率会被改变。
        await db.SaveChangesAsync(ct);

        // 匿名表决之审计只记参与事实，不得把选项写进日志。
        await audit.WriteAsync(member.Id, "投票", "vote",
            vote.IsAnonymous ? $"{vote.Title}（匿名）" : $"{vote.Title} → {option.Text}",
            ClientIp, ClientAgent, ct);

        // 应投票人全部投完即自动计票（纲要：平局再议；此处仅结票，不代行复议）。
        if (vote.Ballots.Count >= vote.TotalEligible)
        {
            await CloseAsync(vote, ct);
        }

        return Ok(new { ok = true, cast = vote.Ballots.Count, total = vote.TotalEligible });
    }

    /// <summary>
    /// 表决：关闭并进入终态，终态不可倒回。
    /// </summary>
    [HttpPost("{id:int}/close")]
    public async Task<IActionResult> Close(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var vote = await db.Votes.Include(v => v.Options).Include(v => v.Ballots)
                       .FirstOrDefaultAsync(v => v.Id == id, ct)
                   ?? throw new KeyNotFoundException("表决不存在。");

        if (vote.Status != VoteStatus.Active) throw new DomainRuleException("本次表决不在进行中。");

        await CloseAsync(vote, ct);
        await audit.WriteAsync(actor.Id, "结票", "vote", vote.ResultSummary, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true, summary = vote.ResultSummary });
    }

    /// <summary>
    /// 表决：撤回或取消，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var vote = await db.Votes.FirstOrDefaultAsync(v => v.Id == id, ct)
                   ?? throw new KeyNotFoundException("表决不存在。");
        if (vote.Status is not (VoteStatus.Draft or VoteStatus.Active))
            throw new DomainRuleException("仅草拟或进行中的表决可以撤销。");

        vote.Status = VoteStatus.Cancelled;
        vote.ClosedAt = DateTime.UtcNow;

        if (vote.RelatedType == "proposal" && vote.RelatedId is not null)
        {
            var proposal = await db.Proposals.FirstOrDefaultAsync(p => p.Id == vote.RelatedId, ct);
            if (proposal is not null && proposal.Status == ProposalStatus.Voting)
            {
                // 撤销表决不是否决提案：退回审议，并解除旧表决绑定，允许重新付诸表决。
                proposal.Status = ProposalStatus.Review;
                proposal.VoteId = null;
            }
        }

        if (vote.RelatedType == "election" && vote.RelatedId is not null)
        {
            var election = await db.Elections.FirstOrDefaultAsync(e => e.Id == vote.RelatedId, ct);
            if (election is not null && election.Status == ElectionStatus.Voting)
            {
                election.Status = ElectionStatus.Cancelled;
                election.VoteId = null;
                election.ResultJson = "{\"cancelled\":true}";
            }
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "撤销表决", "vote", vote.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    internal async Task CloseAsync(Vote vote, CancellationToken ct)
    {
        var counts = vote.Options.ToDictionary(o => o.Value, o => vote.Ballots.Count(b => b.OptionId == o.Id));
        var tally = VoteTallyCalculator.Tally(vote.TotalEligible, counts, vote.Threshold, vote.QuorumRatio);

        // 结票可能由最后一张选票、管理员和多个读请求同时触发。
        // 在事务内条件抢占 Active 状态，只有一个请求可以继续执行落库副作用；
        // 其他请求看到 0 行受影响后直接退出，避免重复任命、处分和通知。
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var closedAt = DateTime.UtcNow;
        var claimed = await db.Votes
            .Where(v => v.Id == vote.Id && v.Status == VoteStatus.Active)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(v => v.Status, VoteStatus.Closed)
                .SetProperty(v => v.ClosedAt, closedAt)
                .SetProperty(v => v.ResultSummary, tally.Summary), ct);
        if (claimed == 0)
            return;

        vote.Status = VoteStatus.Closed;
        vote.ClosedAt = closedAt;
        vote.ResultSummary = tally.Summary;

        if (vote.RelatedType == "proposal" && vote.RelatedId is not null)
        {
            var proposal = await db.Proposals.Include(p => p.TargetMember)
                .FirstOrDefaultAsync(p => p.Id == vote.RelatedId, ct);
            if (proposal is not null && proposal.Status == ProposalStatus.Voting)
            {
                proposal.Status = tally.Passed ? ProposalStatus.Adopted : ProposalStatus.Rejected;
                proposal.DecidedAt = DateTime.UtcNow;
                proposal.DecisionNote = tally.Summary;

                // 处罚类提案（含两阶段除名之第二次全体会员表决）在此落地。
                if (proposal.Type == ProposalType.Sanction && proposal.TargetMember is not null)
                {
                    var target = proposal.TargetMember;
                    var sanction = proposal.TargetSanction ?? SanctionType.Expulsion;
                    if (tally.Passed)
                    {
                        if (sanction == SanctionType.Expulsion)
                        {
                            target.Status = MemberStatus.Expelled;
                            var activeAppointments = await db.Appointments
                                .Where(a => a.MemberId == target.Id && a.RevokedAt == null &&
                                            a.StartAt <= DateTime.UtcNow &&
                                            (a.EndAt == null || a.EndAt > DateTime.UtcNow))
                                .ToListAsync(ct);
                            foreach (var appointment in activeAppointments)
                            {
                                appointment.RevokedAt = DateTime.UtcNow;
                                appointment.EndAt = DateTime.UtcNow;
                            }
                        }
                        else if (sanction == SanctionType.Suspension)
                        {
                            target.Status = MemberStatus.Suspended;
                        }
                    }
                    else if (target.Status == MemberStatus.Banned)
                    {
                        // 除名表决未通过，解除封禁，恢复在册。
                        target.Status = MemberStatus.Active;
                    }

                    await notifier.SendAsync(target.Id, "全体会员表决结果",
                        $"关于您的处罚提案已{(tally.Passed ? "通过" : "未通过")}：{tally.Summary}",
                        NotificationType.Vote, "proposal", proposal.Id, ct);
                    proposal.DecisionNote = $"{tally.Summary}；处分：{sanction}；结果：{(tally.Passed ? "通过" : "未通过")}";
                }
                else if (proposal.Type == ProposalType.Recall && proposal.TargetMember is not null && tally.Passed)
                {
                    // 罢免通过：终止该会员所有在任职务，会籍本身保留。
                    var activeAppointments = await db.Appointments
                        .Where(a => a.MemberId == proposal.TargetMemberId && a.RevokedAt == null &&
                                    a.StartAt <= DateTime.UtcNow &&
                                    (a.EndAt == null || a.EndAt > DateTime.UtcNow))
                        .ToListAsync(ct);
                    foreach (var appointment in activeAppointments)
                    {
                        appointment.RevokedAt = DateTime.UtcNow;
                        appointment.EndAt = DateTime.UtcNow;
                    }
                    proposal.DecisionNote = $"{tally.Summary}；罢免成立，已终止其在任职务。";
                    await notifier.SendAsync(proposal.TargetMember.Id, "罢免表决结果",
                        $"关于您的罢免提案已通过：{tally.Summary}", NotificationType.Vote, "proposal", proposal.Id, ct);
                }

                await db.SaveChangesAsync(ct);
            }
        }

        if (vote.RelatedType == "election" && vote.RelatedId is not null)
        {
            var election = await db.Elections.Include(e => e.OrgUnit).Include(e => e.Candidates).ThenInclude(c => c.Member)
                .FirstOrDefaultAsync(e => e.Id == vote.RelatedId, ct);
            if (election is not null && election.Status == ElectionStatus.Voting)
            {
                foreach (var candidate in election.Candidates)
                {
                    candidate.VoteCount = vote.Ballots.Count(b => b.OptionId ==
                        vote.Options.FirstOrDefault(o => o.Value == candidate.MemberId.ToString())?.Id);
                }

                var ranked = election.Candidates.OrderByDescending(c => c.VoteCount).ThenBy(c => c.Id).ToList();
                var seatCount = Math.Max(1, election.SeatCount);
                var winners = ranked.Take(seatCount).ToList();
                // 与 VoteTallyCalculator 保持一致：0.5 表示严格过半，偶数选民时
                // 恰好半数不构成法定人数。
                var requiredVotes = vote.QuorumRatio <= 0m
                    ? 0
                    : vote.QuorumRatio == 0.5m
                        ? vote.TotalEligible / 2 + 1
                        : (int)Math.Ceiling(vote.TotalEligible * vote.QuorumRatio);
                var quorumMet = vote.Ballots.Count >= requiredVotes;
                var tieAtCutoff = quorumMet && winners.Count == seatCount && ranked.Count > seatCount &&
                                  ranked[seatCount].VoteCount == winners[^1].VoteCount;
                var turnout = vote.TotalEligible <= 0 ? 0m : (decimal)vote.Ballots.Count / vote.TotalEligible;

                if (!quorumMet)
                {
                    winners.Clear();
                    election.Status = ElectionStatus.Candidates;
                    election.VoteId = null;
                    election.Deadline = DateTime.UtcNow.AddDays(15);
                    election.ResultJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        quorumMet, cast = vote.Ballots.Count, required = requiredVotes,
                        seatCount, tieAtCutoff, winners = Array.Empty<int>(),
                        rerunBy = election.Deadline,
                        votes = ranked.Select(c => new { c.MemberId, name = c.Member?.DisplayName, c.VoteCount })
                    });
                    vote.ResultSummary = $"投票率 {turnout:P1}，未达法定人数（须 {requiredVotes} 人投票），选举无效。";
                }
                else if (tieAtCutoff)
                {
                    // 第 188 条要求：在当选名次临界线上出现同票时必须举行第二轮投票。
                    // 因此保留候选人并重新开放选举。
                    election.Status = ElectionStatus.Candidates;
                    election.VoteId = null;
                    election.Deadline = DateTime.UtcNow.AddDays(7);
                    election.ResultJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        quorumMet, cast = vote.Ballots.Count, required = requiredVotes,
                        seatCount, tieAtCutoff, winners = Array.Empty<int>(),
                        rerunBy = election.Deadline,
                        votes = ranked.Select(c => new { c.MemberId, name = c.Member?.DisplayName, c.VoteCount })
                    });
                    vote.ResultSummary = $"投票率 {turnout:P1}；第 {seatCount} 席出现同票，依纲要须另行复选，本次不作任命。";
                }
                else
                {
                    election.Status = ElectionStatus.Completed;
                    var applied = await ApplyElectionResultAsync(election, winners, ct);
                    election.ResultAppliedAt = applied ? DateTime.UtcNow : null;
                    election.ResultJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        quorumMet, cast = vote.Ballots.Count, required = requiredVotes, seatCount, tieAtCutoff,
                        winners = winners.Select(c => c.MemberId),
                        applied,
                        votes = ranked.Select(c => new { c.MemberId, name = c.Member?.DisplayName, c.VoteCount })
                    });
                    var winnerText = winners.Count == 0
                        ? "无"
                        : string.Join("、", winners.Select(c => c.Member?.DisplayName ?? $"会员 {c.MemberId}"));
                    var termText = election.TermMonths is int term ? $"，每届 {term} 个月" : "";
                    vote.ResultSummary = $"投票率 {turnout:P1}；应选 {seatCount} 席{termText}；当选：{winnerText}。" +
                        (election.Kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor
                            ? " 继承选举只产生继承人，须待原任者发出继承命令后正式就任。"
                            : "");
                }

                await db.SaveChangesAsync(ct);
            }
        }

        await notifier.SendAsync(vote.InitiatedByMemberId, "表决已结票", vote.ResultSummary,
            NotificationType.Vote, "vote", vote.Id, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>把当选人写入任职记录，并按机关配置设置任期与连续任职届数。</summary>
    private async Task<bool> ApplyElectionResultAsync(Election election, IReadOnlyList<ElectionCandidate> winners,
        CancellationToken ct)
    {
        if (election.OrgUnitId is not int bodyId || winners.Count == 0) return false;
        var body = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == bodyId, ct);
        if (body is null) return false;

        // 会长、副会长继承：全体会员投票只选出继承人；须待原任者发出继承命令才发生职务移转。
        if (election.Kind is ElectionKind.PresidentSuccessor or ElectionKind.ViceSuccessor)
        {
            var heir = winners[0];
            election.HeirMemberId = heir.MemberId;
            election.IsInherited = false;
            election.InheritedAt = null;
            await notifier.SendAsync(heir.MemberId, "继承选举结果",
                $"您已在「{election.Title}」中得票最多，成为继承人；待原任者发出继承命令后正式就任。",
                NotificationType.Vote, "election", election.Id, ct);
            if (election.IncumbentMemberId is int incumbentId)
                await notifier.SendAsync(incumbentId, "继承选举已结束",
                    $"「{election.Title}」已选出继承人 {heir.Member?.DisplayName ?? $"会员 {heir.MemberId}"}，请依纲要决定是否发出继承命令。",
                    NotificationType.Vote, "election", election.Id, ct);
            return false;
        }

        var roleCode = election.Kind switch
        {
            ElectionKind.PresidentSuccessor => "FOUNDER",
            ElectionKind.ViceSuccessor => "VICE_FOUNDER",
            _ => body.SeatRoleCodes().FirstOrDefault() ?? ""
        };
        if (string.IsNullOrWhiteSpace(roleCode)) return false;
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Code == roleCode, ct);
        if (role is null) return false;

        var now = DateTime.UtcNow;
        var previous = await db.Appointments
            .Where(a => a.OrgUnitId == bodyId && a.RevokedAt == null &&
                        a.StartAt <= now &&
                        (a.EndAt == null || a.EndAt > now) && a.Role != null && a.Role.Code == roleCode)
            .ToListAsync(ct);
        foreach (var old in previous)
            old.EndAt = now;

        foreach (var winner in winners)
        {
            db.Appointments.Add(new Appointment
            {
                MemberId = winner.MemberId,
                RoleId = role.Id,
                OrgUnitId = bodyId,
                StartAt = now,
                EndAt = election.TermMonths is int months ? now.AddMonths(months) : null,
                TermNo = winner.PriorTerms + 1,
                Note = $"{election.Title} 当选"
            });
            if (winner.Member is not null)
            {
                winner.Member.Category = MemberCategory.Institutional;
                // 选举产生的常委会、审计席是兼任职务；已有主工作机关的会员保留原归属，避免一次选举抹掉原单位。
                winner.Member.OrgUnitId ??= bodyId;
            }
        }
        return true;
    }

    internal Task<HashSet<int>> EligibleIdsAsync(Vote vote, CancellationToken ct) =>
        eligibility.EligibleIdsAsync(vote, ct);

    private async Task CloseExpiredAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var expired = await db.Votes.Include(v => v.Options).Include(v => v.Ballots)
            .Where(v => v.Status == VoteStatus.Active && v.Deadline < now)
            .ToListAsync(ct);

        foreach (var vote in expired)
            await CloseAsync(vote, ct);
    }
}
