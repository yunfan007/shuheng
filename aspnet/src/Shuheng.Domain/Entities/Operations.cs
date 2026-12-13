// ─────────────────────────────────────────────────────────────
// 文件：Operations.cs
// 说明：业务运行实体。覆盖护航任务与过程事件、接单资质、书籍号与代码表、认证考试、工单；这些实体承载状态机与编号规则。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>书籍号。九位：语言类别一位、内容类别二位、连接号、年份二位、流水号三位。</summary>
public class BookNumber
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int LanguageCode { get; set; }
    public int ContentCode { get; set; }
    public int Year { get; set; }
    public int Serial { get; set; }
    public string Title { get; set; } = "";
    public string Language { get; set; } = "";
    public string Category { get; set; } = "";
    public int WordCount { get; set; }
    public int FirstPrintYear { get; set; }
    public int ApplicantOrgUnitId { get; set; }
    public OrgUnit? ApplicantOrgUnit { get; set; }
    public int ApplicantMemberId { get; set; }
    public Member? Applicant { get; set; }
    public BookNumberStatus Status { get; set; } = BookNumberStatus.Allocated;
    public DateTime AllocatedAt { get; set; } = DateTime.UtcNow;
    public DateTime Deadline { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>
/// 业务运行实体。覆盖护航任务与过程事件、接单资质、书籍号与代码表、认证考试、工单；这些实体承载状态机与编号规则。
/// </summary>
public class CodeTableEntry
{
    public int Id { get; set; }
    public CodeTableType TableType { get; set; }
    public int Code { get; set; }
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

/// <summary>接单资质。小单／中单／大单三级；大单须缴押金。</summary>
public class Qualification
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public QualificationLevel Level { get; set; } = QualificationLevel.Small;
    public QualificationStatus Status { get; set; } = QualificationStatus.Pending;
    public decimal DepositAmount { get; set; }
    public string DepositStatus { get; set; } = "";
    public string Experience { get; set; } = "";
    public string Statement { get; set; } = "";
    public int? ReviewerId { get; set; }
    public Member? Reviewer { get; set; }
    public string ReviewNote { get; set; } = "";
    public DateTime? ReviewedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>护航任务。编号 RW-YYYYMMDD-001，接单、派单、中止、验收全程留痕。</summary>
public class EscortTask
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Game { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public string ClientName { get; set; } = "";
    public QualificationLevel RequiredLevel { get; set; } = QualificationLevel.Small;
    public decimal Reward { get; set; }
    public decimal Deposit { get; set; }
    public int? TakerId { get; set; }
    public Member? Taker { get; set; }
    public int? DispatcherId { get; set; }
    public Member? Dispatcher { get; set; }
    public TaskStatus Status { get; set; } = TaskStatus.Open;
    public DateTime Deadline { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string AcceptanceNote { get; set; } = "";
    public int Rating { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<TaskEvent> Events { get; set; } = new();
}

public class TaskEvent
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public EscortTask? Task { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Action { get; set; } = "";
    public string Remark { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class FundingRequest
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public int ApplicantMemberId { get; set; }
    public Member? Applicant { get; set; }
    public int OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    public string Purpose { get; set; } = "";
    public decimal Amount { get; set; }
    public string AmountInWords { get; set; } = "";
    public string ItemsJson { get; set; } = "[]";
    public string Basis { get; set; } = "";
    public FundingStatus Status { get; set; } = FundingStatus.Draft;
    public string OrgOpinion { get; set; } = "";
    public string CommitteeOpinion { get; set; } = "";
    public string BureauOpinion { get; set; } = "";
    public string PaymentMethod { get; set; } = "";
    public DateTime? PaidAt { get; set; }
    public string PaidBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>纪律/司法案件。检举、自诉、公诉三途并列；立案、初查、起诉、调查、告知、听证、审判、上诉、执行、申诉与再审全程留痕。</summary>
public class DisciplineCase
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public DisciplineType Type { get; set; }
    public int SubjectMemberId { get; set; }
    public Member? Subject { get; set; }
    public int? ComplainantId { get; set; }
    public string ComplainantHandle { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Evidence { get; set; } = "";
    public DisciplineStatus Status { get; set; } = DisciplineStatus.Filed;
    public int? InvestigatorId { get; set; }
    public DateTime? HearingAt { get; set; }
    public SanctionType SanctionType { get; set; } = SanctionType.None;
    public string Decision { get; set; } = "";
    public string DecisionBasis { get; set; } = "";
    public DateTime? DecidedAt { get; set; }
    public bool IsAnonymousComplainant { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Appeal> Appeals { get; set; } = new();

    // ── 分级、起诉与审判 ──
    public JudicialProcedureLevel ProcedureLevel { get; set; } = JudicialProcedureLevel.Normal;
    public string OffenseCode { get; set; } = "";
    public string OffenseName { get; set; } = "";
    public string ChargesJson { get; set; } = "[]";
    public SanctionType ProposedSanction { get; set; } = SanctionType.None;
    public decimal FineAmount { get; set; }
    public int SuspensionDays { get; set; }
    public bool Confiscation { get; set; }
    public int UnwelcomeMonths { get; set; }
    public bool GuaranteeRequired { get; set; }
    public int? ProsecutorId { get; set; }
    public Member? Prosecutor { get; set; }
    public ProsecutionStatus ProsecutionStatus { get; set; } = ProsecutionStatus.None;
    public string ProsecutionDecision { get; set; } = "";
    public DateTime? AcceptedAt { get; set; }
    public DateTime? IndictedAt { get; set; }
    public DateTime? IndictmentServedAt { get; set; }
    public DateTime? NoticeServedAt { get; set; }
    public DateTime? TrialStartedAt { get; set; }
    public DateTime? JudgmentAt { get; set; }
    public DateTime? JudgmentPublishedAt { get; set; }
    public DateTime? AppealDeadline { get; set; }
    public bool AppealWaived { get; set; }
    public DateTime? EffectiveAt { get; set; }
    public DateTime? ExecutionStartedAt { get; set; }
    public DateTime? ExecutionCompletedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string JudgmentNo { get; set; } = "";
    public string JudgmentSummary { get; set; } = "";
    public string JudgmentReasoning { get; set; } = "";
    public int? DefenseAgentId { get; set; }
    public Member? DefenseAgent { get; set; }
    public string DefenseStatement { get; set; } = "";
    public int TrialPanelSize { get; set; }
    public bool IsPublished { get; set; }
    public string PublicSummary { get; set; } = "";
    public int? PardonId { get; set; }
    public int? MediationId { get; set; }
    public string ProcedureNote { get; set; } = "";

    public List<JudicialPanelMember> Panel { get; set; } = new();
    public List<JudicialEvidence> EvidenceItems { get; set; } = new();
    public List<JudicialHearing> Hearings { get; set; } = new();
    public List<JudicialServiceRecord> ServiceRecords { get; set; } = new();
    public List<JudicialExecution> Executions { get; set; } = new();
    public List<JudicialParticipant> Participants { get; set; } = new();
    public List<JudicialEvent> Events { get; set; } = new();
}

public class Appeal
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DisciplineCase? Case { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Content { get; set; } = "";
    public AppealStatus Status { get; set; } = AppealStatus.Pending;
    public int? ReviewedByMemberId { get; set; }
    public string Decision { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }

    public AppealKind Kind { get; set; } = AppealKind.Appeal;
    public AppealDecisionType DecisionType { get; set; } = AppealDecisionType.Pending;
    public string Grounds { get; set; } = "";
    public string OriginalDecision { get; set; } = "";
    public DateTime? FiledAt { get; set; }
    public DateTime? Deadline { get; set; }
    public string HearingNote { get; set; } = "";
}


