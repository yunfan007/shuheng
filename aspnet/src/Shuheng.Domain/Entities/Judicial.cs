// ─────────────────────────────────────────────────────────────
// 文件：Judicial.cs
// 说明：司法程序的从属实体。审判小组、证据、听证笔录、送达、执行与异议、调解、赦免、抗诉、回避、罪名目录、不受欢迎名单与司法日志。
// 维护：新增字段或状态时，同步检查两套实现的数据库升级脚本、权限边界与前端表单。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>审判小组成员。简单程序可一人独任，一般程序一至三人，复杂程序另设会员裁决团。</summary>
public class JudicialPanelMember
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Role { get; set; } = "Judge"; // Presiding / Judge / Recorder / Jury
    public string Vote { get; set; } = "";       // Guilty / NotGuilty / Abstain
    public string Opinion { get; set; } = "";
    public bool IsRecused { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>证据。电子数据须保留来源、生成时间、主体与完整性校验值；未经质证不得单独定案。</summary>
public class JudicialEvidence
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public string ExhibitNo { get; set; } = "";
    public EvidenceType Type { get; set; } = EvidenceType.Other;
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public string Description { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Hash { get; set; } = "";
    public int? CollectedById { get; set; }
    public Member? CollectedBy { get; set; }
    public DateTime CollectedAt { get; set; } = DateTime.UtcNow;
    public EvidenceAdmissibility Admissibility { get; set; } = EvidenceAdmissibility.Pending;
    public string ExaminationNote { get; set; } = "";
    public DateTime? ExaminedAt { get; set; }
    public bool IsSealed { get; set; }
}

/// <summary>听证笔录。身份核验、权利告知、事实调查、质证、辩论、最后陈述依次记载。</summary>
public class JudicialHearing
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public DateTime ScheduledAt { get; set; }
    public DateTime? HeldAt { get; set; }
    public int? PresidedById { get; set; }
    public Member? PresidedBy { get; set; }
    public string Participants { get; set; } = "";
    public bool IsPublic { get; set; } = true;
    public string Transcript { get; set; } = "";
    public string Statements { get; set; } = "";
    public string EvidenceNote { get; set; } = "";
    public string FinalStatement { get; set; } = "";
    public string AbsentNote { get; set; } = "";
    public int? SignedById { get; set; }
    public DateTime? SignedAt { get; set; }
}

/// <summary>送达记录。决定书、起诉书、听证通知、执行通知均须留痕。</summary>
public class JudicialServiceRecord
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public string DocType { get; set; } = "";
    public string Method { get; set; } = "Platform"; // Platform / Email / Written
    public DateTime ServedAt { get; set; } = DateTime.UtcNow;
    public string Receipt { get; set; } = "";
    public DateTime? Deadline { get; set; }
    public string Note { get; set; } = "";
    public int? ServedById { get; set; }
    public Member? ServedBy { get; set; }
}

/// <summary>执行记录。核查、告知、执行、记录、公示五步；可中止、终结与纠错。</summary>
public class JudicialExecution
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public ExecutionStatus Status { get; set; } = ExecutionStatus.Pending;
    public string Measures { get; set; } = "";
    public decimal FineAmount { get; set; }
    public decimal FinePaid { get; set; }
    public DateTime? SuspendedUntil { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string Note { get; set; } = "";
    public DateTime? PublishedAt { get; set; }
    public int? CreatedById { get; set; }
    public Member? CreatedBy { get; set; }
    public List<ExecutionObjection> Objections { get; set; } = new();
}

public class ExecutionObjection
{
    public int Id { get; set; }
    public int ExecutionId { get; set; }
    public JudicialExecution? Execution { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "Pending"; // Pending / Sustained / Dismissed
    public string Decision { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    public int? DecidedById { get; set; }
}

/// <summary>民事性纠纷调解。与违规案件分流，不因调解而取代司法程序。</summary>
public class MediationCase
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public int ApplicantId { get; set; }
    public Member? Applicant { get; set; }
    public int RespondentId { get; set; }
    public Member? Respondent { get; set; }
    public string Subject { get; set; } = "";
    public MediationStatus Status { get; set; } = MediationStatus.Requested;
    public int? MediatorId { get; set; }
    public Member? Mediator { get; set; }
    public string Agreement { get; set; } = "";
    public string FailureNote { get; set; } = "";
    public int? RelatedCaseId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
}

/// <summary>赦免令。大赦及于一类或一群，特赦及于特定会员之特定处罚。</summary>
public class PardonOrder
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public PardonType Type { get; set; } = PardonType.Special;
    public int? TargetMemberId { get; set; }
    public Member? TargetMember { get; set; }
    public string Scope { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime EffectiveAt { get; set; } = DateTime.UtcNow;
    public string OrderText { get; set; } = "";
    public int? CaseId { get; set; }
    public int CreatedById { get; set; }
    public Member? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>司法监察员抗诉。只监督司法工作整体合法性与一致性，不直接改变个案实体结论。</summary>
public class JudicialProtest
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public int InspectorId { get; set; }
    public Member? Inspector { get; set; }
    public string Scope { get; set; } = "";
    public string Grounds { get; set; } = "";
    public ProtestStatus Status { get; set; } = ProtestStatus.Filed;
    public string Decision { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    public int? DecidedById { get; set; }
}

/// <summary>回避申请与决定。应回避而未回避所作决定无效。</summary>
public class RecusalRequest
{
    public int Id { get; set; }
    public int? CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public int TargetMemberId { get; set; }
    public Member? TargetMember { get; set; }
    public int RequestedById { get; set; }
    public Member? RequestedBy { get; set; }
    public string Reason { get; set; } = "";
    public RecusalStatus Status { get; set; } = RecusalStatus.Requested;
    public string Decision { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    public int? DecidedById { get; set; }
}

/// <summary>罪名与裁量幅度目录。由纲要第二十八章整理，管理员可增补但不得逾越纲要幅度。</summary>
public class OffenseDefinition
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Article { get; set; } = "";
    public SanctionType MinSanction { get; set; } = SanctionType.Warning;
    public SanctionType MaxSanction { get; set; } = SanctionType.Warning;
    public decimal FineMin { get; set; }
    public decimal FineMax { get; set; }
    public int SuspensionMinDays { get; set; }
    public int SuspensionMaxDays { get; set; }
    public bool AllowsConfiscation { get; set; }
    public bool AllowsExpulsion { get; set; }
    public bool AllowsUnwelcomeList { get; set; }
    public bool IsActive { get; set; } = true;
    public string Notes { get; set; } = "";
}

/// <summary>不受欢迎名单。只限制公众知悉与防范，不当然剥夺会籍与表决权。</summary>
public class UnwelcomeListEntry
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public int? CaseId { get; set; }
    public string Reason { get; set; } = "";
    public DateTime StartAt { get; set; } = DateTime.UtcNow;
    public DateTime EndAt { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? RemovedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>司法过程日志。每一步留痕，长期保存。</summary>
public class JudicialEvent
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public string Stage { get; set; } = "";
    public string Action { get; set; } = "";
    public int? ActorId { get; set; }
    public Member? Actor { get; set; }
    public string Detail { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>司法参与人。被告、检举人、公诉人、辩护人、受害人、证人、调解员、监察员。</summary>
public class JudicialParticipant
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public int? MemberId { get; set; }
    public Member? Member { get; set; }
    public JudicialParticipantRole Role { get; set; }
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
}
