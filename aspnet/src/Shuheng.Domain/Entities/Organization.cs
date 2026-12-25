// ─────────────────────────────────────────────────────────────
// 文件：Organization.cs
// 说明：组织实体。OrgUnit 表示机关及其席位策略；Role 表示职务；Appointment 表示会员在机关中的任职及任期；机关树通过 ParentId 组织。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>机关。树状结构，可承载大会、工作局、委员会、秘书处、工作团、公署与一般部门。</summary>
public class OrgUnit
{
    public int Id { get; set; }
    public int? ParentId { get; set; }
    public OrgUnit? Parent { get; set; }
    public List<OrgUnit> Children { get; set; } = new();
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string Code { get; set; } = "";
    public OrgUnitType Type { get; set; } = OrgUnitType.Department;
    public string Description { get; set; } = "";
    public int Level { get; set; } = 1;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>席位上限。中央工作局固定 2 席；常委会不超过 5 席；审计席固定 2 席。</summary>
    public int? SeatLimit { get; set; }
    /// <summary>席位规则：Fixed 不可增减；Max 只设上限；Unlimited 不限制。</summary>
    public SeatPolicy SeatPolicy { get; set; } = SeatPolicy.Unlimited;
    /// <summary>席位产生方式。</summary>
    public SelectionMode SelectionMode { get; set; } = SelectionMode.Appointed;
    /// <summary>一届任期月数；空表示终身或未设任期。</summary>
    public int? TermMonths { get; set; }
    /// <summary>最多连续任职届数；空表示不限制。</summary>
    public int? MaxConsecutiveTerms { get; set; }
    /// <summary>可占用本机关席位的职务代码，逗号分隔；空表示不限制职务。</summary>
    public string SeatRoleCodes { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>会员。以「会内称谓」为唯一身份，法定邮箱用于身份核验。</summary>
public class Member
{
    public int Id { get; set; }
    public string Handle { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string DisplayName { get; set; } = "";
    /// <summary>所属机关。普通会员与护航人员可以为空；仅机构成员要求在机关、工作团任职。</summary>
    public int? OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    /// <summary>会员类别。类别只影响与俱乐部的具体关系，不影响基本权利与一人一票。</summary>
    public MemberCategory Category { get; set; } = MemberCategory.Client;
    public MemberStatus Status { get; set; } = MemberStatus.Pending;
    public string TotpSecret { get; set; } = "";
    public bool TotpEnabled { get; set; }
    public bool ForcePasswordChange { get; set; }
    public bool IsFounder { get; set; }
    public string Contact { get; set; } = "";
    public string BackupContact { get; set; } = "";
    public string GameAccount { get; set; } = "";
    public string GameId { get; set; } = "";
    public string Specialties { get; set; } = "";
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public List<Appointment> Appointments { get; set; } = new();
}

/// <summary>职务。会长、副会长、团长、主任、委员、审计员等，均可作为数据配置。</summary>
public class Role
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Rank { get; set; }
    public bool IsAdministrative { get; set; }
}

/// <summary>任职。带机关范围与任期，取代旧系统 admins 表。</summary>
public class Appointment
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public int RoleId { get; set; }
    public Role? Role { get; set; }
    public int? OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    public int? AppointedByMemberId { get; set; }
    public DateTime StartAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndAt { get; set; }
    /// <summary>同一机关同一职务的第几届；用于连续任职限制。</summary>
    public int TermNo { get; set; } = 1;
    public DateTime? RevokedAt { get; set; }
    public string Note { get; set; } = "";
    public bool IsActive => RevokedAt is null && StartAt <= DateTime.UtcNow && (EndAt is null || EndAt > DateTime.UtcNow);
}

/// <summary>
/// 入会申请。会籍由中央工作委员会依纲要第六章办理，不再按机关逐级审批；
/// 目标机关只是机构成员申请人的意向任职机关，普通会员与护航人员可为空。
/// </summary>
public class MembershipApplication
{
    public int Id { get; set; }
    public int ApplicantMemberId { get; set; }
    public Member? Applicant { get; set; }
    public MemberCategory Category { get; set; } = MemberCategory.Client;
    public int? TargetOrgUnitId { get; set; }
    public OrgUnit? TargetOrgUnit { get; set; }
    public string Motto { get; set; } = "";
    public string Intents { get; set; } = "";
    public string Referrer { get; set; } = "";
    public string Source { get; set; } = "";
    public bool HasBeenExpelled { get; set; }
    public string ExpelledDetail { get; set; } = "";
    public bool IdentityVerified { get; set; }
    public string VerifiedBy { get; set; } = "";
    public ApplicationStatus Status { get; set; } = ApplicationStatus.Pending;
    public string DecisionNote { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    public List<ApprovalStep> Steps { get; set; } = new();
}

/// <summary>
/// 组织实体。OrgUnit 表示机关及其席位策略；Role 表示职务；Appointment 表示会员在机关中的任职及任期；机关树通过 ParentId 组织。
/// </summary>
public class ApprovalStep
{
    public int Id { get; set; }
    public int ApplicationId { get; set; }
    public MembershipApplication? Application { get; set; }
    public int OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    public int Order { get; set; }
    public ApprovalDecision Decision { get; set; } = ApprovalDecision.Pending;
    public int? DecidedByMemberId { get; set; }
    public string Remark { get; set; } = "";
    public DateTime? DecidedAt { get; set; }
}

