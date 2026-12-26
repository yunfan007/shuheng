// ─────────────────────────────────────────────────────────────
// 文件：Enums.cs
// 说明：领域枚举集中定义。包含会员状态/类别、机关类型、职务、表决、提案、选举、会议、工单、考试、资金、任务、纪律、事项等状态；JSON 统一序列化为字符串，前端按名称映射。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain;

/// <summary>机关类型。以「机关」取代旧系统的「部门」，使平台可承载任何层级组织。</summary>
public enum OrgUnitType
{
    Assembly = 0,      // 全体会员大会
    Bureau = 1,        // 中央工作局
    Committee = 2,     // 中央工作委员会
    Secretariat = 3,   // 中央秘书处
    Corps = 4,         // 工作团（文艺／科技）
    Agency = 5,        // 特别公署
    Department = 6,    // 一般部门
    Branch = 7,        // 分支机构
    StandingCommittee = 8, // 全体会员大会常务机构（选举产生，非常设行政层级）
    AuditBoard = 9         // 审计席（选举产生，独立查账）
}

/// <summary>机关席位的产生方式。会长、副会长为继承；常委会与审计席为选举；其余为任命。</summary>
public enum SelectionMode
{
    Appointed = 0,
    Elected = 1,
    Succession = 2,
    ExOfficio = 3
}

/// <summary>席位数量规则。Fixed 为不可增减的固定席位；Max 为不得超过的上限。</summary>
public enum SeatPolicy
{
    Unlimited = 0,
    Max = 1,
    Fixed = 2
}

public enum MemberStatus
{
    Pending = 0,   // 待审批
    Active = 1,
    Suspended = 2, // 停权
    Banned = 3,    // 封禁（待除名表决）
    Expelled = 4,  // 除名
    Deleted = 5
}

/// <summary>
/// 会员类别（纲要第三十八条）：仅用于确定会员与俱乐部的具体关系，不减损基本权利。
/// 普通会员与护航人员不要求加入机关；机构成员才在机关、工作团任职。
/// </summary>
public enum MemberCategory
{
    Client = 0,        // 普通会员／委托人
    Escort = 1,        // 护航人员（通常所称「打手」）
    Institutional = 2  // 机构成员
}

public enum ApplicationStatus
{
    Submitted = 0,
    Pending = 1,
    Approved = 2,
    Rejected = 3,
    Cancelled = 4
}

public enum ApprovalDecision
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Skipped = 3
}

/// <summary>文书种类与效力层级。</summary>
public enum LegalDocumentKind
{
    Charter = 0,     // 纲要（根本法）
    Statute = 1,     // 章程
    Order = 2,       // 行政命令／设置令
    Plan = 3,        // 发展计划纲要
    Rule = 4,        // 内部规程、技术标准
    Notice = 5,      // 公告
    Judgment = 6     // 裁决
}

public enum LegalDocumentStatus
{
    Draft = 0,
    Published = 1,
    Repealed = 2,
    Suspended = 3
}

public enum LegalRank
{
    Constitutional = 0, // 纲要
    Statutory = 1,      // 法律、章程
    Administrative = 2, // 行政命令
    Plan = 3,           // 发展计划
    Internal = 4        // 内部规程、技术标准
}

public enum VoteType
{
    Assembly = 0,     // 全体会员大会表决
    OrgUnit = 1,      // 机关表决
    Election = 2,     // 选举
    Recall = 3,       // 罢免
    Assent = 4,       // 协赞
    Confidence = 5,   // 信任表决
    Proposal = 6      // 提案表决（含两阶段除名）
}

public enum VoteStatus
{
    Draft = 0,
    Active = 1,
    Closed = 2,
    Cancelled = 3
}

public enum VoteThreshold
{
    SimpleMajority = 0, // 过半
    TwoThirds = 1,      // 三分之二
    Unanimous = 2       // 全体一致
}

public enum VoteScope
{
    AllMembers = 0,
    OrgUnit = 1,
    RoleCode = 2,
    OrgUnitTree = 3
}

public enum ProposalType
{
    Amendment = 0,      // 修正案
    Initiative = 1,     // 创制
    Rejection = 2,      // 驳回
    Recall = 3,         // 罢免
    Sanction = 4,       // 处罚
    Cooperation = 5,    // 对外合作
    Qualification = 6,  // 资质
    Budget = 7,         // 预算
    Other = 8
}

public enum ProposalStatus
{
    Draft = 0,
    Review = 1,
    Voting = 2,
    Adopted = 3,
    Rejected = 4,
    Withdrawn = 5
}

public enum ElectionStatus
{
    Preparation = 0,
    Candidates = 1,
    Voting = 2,
    Completed = 3,
    Cancelled = 4
}

/// <summary>选举职位。常委会与审计席为多席选举；会长、副会长继承为单席确认。</summary>
public enum ElectionKind
{
    StandingCommittee = 0,
    Auditor = 1,
    PresidentSuccessor = 2,
    ViceSuccessor = 3,
    Other = 4
}

public enum TicketStatus
{
    Submitted = 0,
    Accepted = 1,
    Processing = 2,
    Resolved = 3,
    Closed = 4,
    Rejected = 5,
    Expired = 6,
    /// <summary>提交人主动撤回；终态，保留记录与撤回说明以便追溯。</summary>
    Withdrawn = 7
}

public enum TicketPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Urgent = 3
}

public enum Classification
{
    Public = 0,
    Internal = 1,
    Secret = 2
}

public enum DocumentStatus
{
    Draft = 0,
    Effective = 1,
    Archived = 2,
    Revoked = 3
}

public enum Visibility
{
    All = 0,
    OrgUnit = 1,
    Specific = 2
}

public enum KeyOwnerType
{
    Member = 0,
    OrgUnit = 1
}

public enum KeyType
{
    Public = 0,
    Private = 1
}

public enum ChallengePurpose
{
    KeyVerification = 0,
    Login = 1,
    DocumentSign = 2
}

public enum MeetingStatus
{
    Scheduled = 0,
    Active = 1,
    Ended = 2,
    Cancelled = 3
}

public enum NotificationType
{
    System = 0,
    Vote = 1,
    Ticket = 2,
    Approval = 3,
    Meeting = 4,
    Account = 5,
    Document = 6,
    Exam = 7,
    Task = 8,
    Finance = 9
}

public enum CertificationCategory
{
    Typesetting = 0, // 排版人员认证
    Technology = 1,  // 科技
    Arts = 2,        // 文艺
    General = 3
}

public enum HolderStatus
{
    Valid = 0,
    Suspended = 1,
    Revoked = 2,
    Expired = 3
}

public enum ExamType
{
    TechCorps = 0,          // 科工团考试
    ArtsCorps = 1,          // 文工团考试
    JointA = 2,             // 联合考试·甲卷
    JointB = 3,             // 联合考试·乙卷
    TypesettingBasic = 4,   // 排版认证·DRT 与 Dtex 基础
    TypesettingLatex = 5    // 排版认证·LaTeX 专项
}

public enum ExamPaperStatus
{
    Draft = 0,
    Approved = 1,
    Retired = 2
}

public enum QuestionSection
{
    SingleChoice = 0,   // 单项选择
    MultipleChoice = 1, // 多项选择
    TrueFalse = 2,      // 判断
    Cloze = 3,          // 完形填空
    Essay = 4           // 简答
}

public enum ExamSessionStatus
{
    Scheduled = 0,
    Ongoing = 1,
    Grading = 2,
    Published = 3,
    Cancelled = 4
}

public enum RegistrationStatus
{
    Registered = 0,
    Approved = 1,
    Rejected = 2,
    Admitted = 3,
    NoShow = 4
}

public enum AttemptStatus
{
    InProgress = 0,
    Submitted = 1,
    Graded = 2
}

public enum BookNumberStatus
{
    Allocated = 0,
    Printed = 1,
    Voided = 2
}

public enum CodeTableType
{
    Language = 0,
    Content = 1
}

public enum QualificationLevel
{
    None = 0,
    Small = 1,  // 小单
    Medium = 2, // 中单
    Large = 3   // 大单
}

public enum QualificationStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Suspended = 3,
    Revoked = 4
}

public enum TaskStatus
{
    Open = 0,
    Assigned = 1,
    InProgress = 2,
    Submitted = 3,
    Accepted = 4,
    Disputed = 5,
    Cancelled = 6,
    Expired = 7
}

public enum FundingStatus
{
    Draft = 0,
    Submitted = 1,
    OrgApproved = 2,
    CommitteeApproved = 3,
    Approved = 4,
    Rejected = 5,
    Paid = 6,
    Withdrawn = 7
}

public enum DisciplineType
{
    Report = 0,        // 检举
    SelfComplaint = 1, // 自诉
    Prosecution = 2    // 公诉
}

public enum DisciplineStatus
{
    Filed = 0,
    Investigating = 1,
    Hearing = 2,
    Decided = 3,
    Appealed = 4,
    Closed = 5,
    PreliminaryReview = 6,
    Accepted = 7,
    Indicted = 8,
    Trial = 9,
    Retrial = 10,
    Executing = 11,
    Rejected = 12,
    NoViolation = 13,
    Pardoned = 14
}

public enum SanctionType
{
    None = 0,
    Warning = 1,   // 警告
    Fine = 2,      // 罚金
    Suspension = 3,// 停权
    Expulsion = 4, // 除名
    Confiscation = 5,          // 没收个人所得
    RightsDeprivation = 6,     // 剥夺权利
    Guarantee = 7,             // 出具保证书
    UnwelcomeList = 8,         // 列入不受欢迎名单
    ExpulsionSuspended = 9     // 开除缓期执行
}

public enum AppealStatus
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2,
    Withdrawn = 3
}

/// <summary>通用事项状态。</summary>
public enum MatterStatus
{
    Draft = 0,
    Submitted = 1,
    InReview = 2,
    Approved = 3,
    Rejected = 4,
    Completed = 5,
    Cancelled = 6,
    Archived = 7
}

/// <summary>审批方式。</summary>
public enum MatterApprovalMode
{
    TargetChain = 0, // 目标机关逐级至顶级常设机关（大会不参与）
    RoleCode = 1,    // 指定职务
    Auto = 2         // 受理即办（登记、备案类）
}

public enum MatterFeeStatus
{
    NotRequired = 0,
    Unpaid = 1,
    Paid = 2,
    Waived = 3
}

// ── 司法程序 ────────────────────────────────────────────────────

/// <summary>司法程序分级：简单、一般、复杂。依可能判处之处罚确定。</summary>
public enum JudicialProcedureLevel
{
    Simple = 0,
    Normal = 1,
    Complex = 2
}

/// <summary>公诉处理阶段。</summary>
public enum ProsecutionStatus
{
    None = 0,
    Reviewing = 1,
    Filed = 2,
    Declined = 3,
    Transferred = 4
}

/// <summary>申诉、复核、再审、上诉。</summary>
public enum AppealKind
{
    Appeal = 0,   // 对审判书自动/明示上诉
    Review = 1,   // 对处分、会籍、认证等决定申请复核
    Retrial = 2   // 再审
}

public enum AppealDecisionType
{
    Pending = 0,
    Uphold = 1,   // 维持
    Revoke = 2,   // 撤销
    Modify = 3,   // 变更
    Remand = 4,   // 发回重审
    NoViolation = 5
}

/// <summary>执行状态。</summary>
public enum ExecutionStatus
{
    Pending = 0,
    Serving = 1,
    Suspended = 2,
    Completed = 3,
    Corrected = 4,
    Objected = 5
}

/// <summary>证据种类。</summary>
public enum EvidenceType
{
    Document = 0,
    ElectronicData = 1,
    AudioVideo = 2,
    WitnessStatement = 3,
    PartyStatement = 4,
    ExpertOpinion = 5,
    InspectionRecord = 6,
    MeetingRecord = 7,
    Transcript = 8,
    PlatformRecord = 9,
    Other = 10
}

/// <summary>证据采信状态。</summary>
public enum EvidenceAdmissibility
{
    Pending = 0,
    Admitted = 1,
    Excluded = 2,
    Disputed = 3
}

public enum MediationStatus
{
    Requested = 0,
    Mediating = 1,
    Settled = 2,
    Failed = 3,
    Withdrawn = 4
}

public enum PardonType
{
    Amnesty = 0,  // 大赦
    Special = 1   // 特赦
}

public enum ProtestStatus
{
    Filed = 0,
    Reviewing = 1,
    Upheld = 2,
    Rejected = 3
}

public enum RecusalStatus
{
    Requested = 0,
    Granted = 1,
    Denied = 2
}

/// <summary>司法参与人角色。</summary>
public enum JudicialParticipantRole
{
    Defendant = 0,
    Complainant = 1,
    Prosecutor = 2,
    Defender = 3,
    Victim = 4,
    Witness = 5,
    Mediator = 6,
    Inspector = 7
}


