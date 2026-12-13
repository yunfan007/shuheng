// ─────────────────────────────────────────────────────────────
// 文件：Deliberation.cs
// 说明：议事领域实体。提案、表决、选项、选票与选举；选举额外记录目标机关、应选席位、任期、连任上限、原任者、继承人和继承命令状态。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>表决。门槛与法定人数可配置，取代旧系统写死的 2/3 与半小时清理逻辑。</summary>
public class Vote
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public VoteType Type { get; set; } = VoteType.Assembly;
    public VoteStatus Status { get; set; } = VoteStatus.Active;
    public bool IsAnonymous { get; set; }
    public VoteThreshold Threshold { get; set; } = VoteThreshold.SimpleMajority;
    public VoteScope Scope { get; set; } = VoteScope.AllMembers;
    public int? OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    public string RoleCode { get; set; } = "";
    public decimal QuorumRatio { get; set; } = 0m;   // 法定人数比例，0 表示不设
    public int InitiatedByMemberId { get; set; }
    public Member? InitiatedBy { get; set; }
    public DateTime Deadline { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
    public string RelatedType { get; set; } = "";
    public int? RelatedId { get; set; }
    public int TotalEligible { get; set; }
    public string ResultSummary { get; set; } = "";
    public List<VoteOption> Options { get; set; } = new();
    public List<VoteBallot> Ballots { get; set; } = new();
}

/// <summary>
/// 议事领域实体。提案、表决、选项、选票与选举；选举额外记录目标机关、应选席位、任期、连任上限、原任者、继承人和继承命令状态。
/// </summary>
public class VoteOption
{
    public int Id { get; set; }
    public int VoteId { get; set; }
    public Vote? Vote { get; set; }
    public string Text { get; set; } = "";
    public string Value { get; set; } = "";
    public int SortOrder { get; set; }
}

public class VoteBallot
{
    public int Id { get; set; }
    public int VoteId { get; set; }
    public Vote? Vote { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public int OptionId { get; set; }
    public VoteOption? Option { get; set; }
    public DateTime CastAt { get; set; } = DateTime.UtcNow;
}

/// <summary>提案。议事程序：草拟→审议→表决→生效；处罚类另走纪律程序。</summary>
public class Proposal
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public ProposalType Type { get; set; }
    public ProposalStatus Status { get; set; } = ProposalStatus.Draft;
    public int ProposerId { get; set; }
    public Member? Proposer { get; set; }
    public int? OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    /// <summary>处罚、罢免类提案所指向的会员。</summary>
    public int? TargetMemberId { get; set; }
    public Member? TargetMember { get; set; }
    /// <summary>当提案获通过时拟施加之处分；仅处罚类提案使用。</summary>
    public SanctionType? TargetSanction { get; set; }
    public bool RequiresAssent { get; set; }
    public int? VoteId { get; set; }
    public Vote? Vote { get; set; }
    public string DecisionNote { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
}

public class Election
{
    public int Id { get; set; }
    public int Year { get; set; }
    public string Title { get; set; } = "";
    public ElectionKind Kind { get; set; } = ElectionKind.StandingCommittee;
    public int? OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    /// <summary>本次应选席位数。常委会最多 5 席，审计席 2 席，继承确认 1 席。</summary>
    public int SeatCount { get; set; } = 1;
    public int? TermMonths { get; set; }
    public int? MaxConsecutiveTerms { get; set; }
    public ElectionStatus Status { get; set; } = ElectionStatus.Preparation;
    public int? VoteId { get; set; }
    public Vote? Vote { get; set; }
    public DateTime? StartAt { get; set; }
    public DateTime? Deadline { get; set; }
    public string ResultJson { get; set; } = "";
    /// <summary>选举结果已写入任职记录的时间；防止重复计票或重复任命。</summary>
    public DateTime? ResultAppliedAt { get; set; }
    /// <summary>会长/副会长继承选举中，指定继承候选名单的原任者。</summary>
    public int? IncumbentMemberId { get; set; }
    /// <summary>继承选举中获票最多、待原任者发出继承命令的继承人。</summary>
    public int? HeirMemberId { get; set; }
    /// <summary>继承命令是否已生效；撤销继承后恢复为 false，但候选人仍保留。</summary>
    public bool IsInherited { get; set; }
    public DateTime? InheritedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<ElectionCandidate> Candidates { get; set; } = new();
}

public class ElectionCandidate
{
    public int Id { get; set; }
    public int ElectionId { get; set; }
    public Election? Election { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public bool IsNominated { get; set; }
    public int VoteCount { get; set; }
    /// <summary>列入候选人时已在本机关连续任职的届数，用于连续任职限制与展示。</summary>
    public int PriorTerms { get; set; }
    public string Platform { get; set; } = "";
}


