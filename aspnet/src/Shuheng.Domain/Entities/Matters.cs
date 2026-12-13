// ─────────────────────────────────────────────────────────────
// 文件：Matters.cs
// 说明：通用事项实体。MatterType 定义表单 schema、审批方式、时限、收费和出证前缀；Matter 保存表单快照、审批步骤、附件、留言、收费、办结结果与归档号。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.ComponentModel.DataAnnotations;

namespace Shuheng.Domain.Entities;

/// <summary>
/// 通用事项类型。平台的「办事能力」由数据定义：表单字段、审批方式、时限、编号、收费、出证，
/// 均可在管理端配置，新增一类事务不需要改代码。
/// </summary>
public class MatterType
{
    public int Id { get; set; }

    [MaxLength(40)]
    public string Code { get; set; } = "";

    [MaxLength(80)]
    public string Name { get; set; } = "";

    /// <summary>分类：会员与证件 / 财务与收费 / 文书与档案 / 对外与出版 / 安全与应急 / 组织与清算 / 平台与数字。</summary>
    [MaxLength(40)]
    public string Category { get; set; } = "";

    [MaxLength(400)]
    public string Description { get; set; } = "";

    /// <summary>表单定义 JSON：[{key,label,type,required,options,placeholder,help}]。</summary>
    public string FormSchema { get; set; } = "[]";

    /// <summary>编号前缀，最终编号为 前缀-年份-四位流水。</summary>
    [MaxLength(12)]
    public string NumberPrefix { get; set; } = "M";

    /// <summary>办理时限（工作日）；0 表示不限。</summary>
    public int SlaDays { get; set; }

    /// <summary>审批方式：TargetChain 目标机关逐级 / RoleCode 指定职务 / Auto 受理即办。</summary>
    public MatterApprovalMode ApprovalMode { get; set; } = MatterApprovalMode.TargetChain;

    /// <summary>ApprovalMode=RoleCode 时使用的职务代码。</summary>
    [MaxLength(40)]
    public string? ApproverRoleCode { get; set; }

    /// <summary>是否收费。</summary>
    public decimal FeeAmount { get; set; }

    [MaxLength(120)]
    public string? FeeNote { get; set; }

    /// <summary>办结后是否出证；非空则按 前缀-年份-四位流水 生成证号。</summary>
    [MaxLength(12)]
    public string? CertificatePrefix { get; set; }

    /// <summary>是否需要附件。</summary>
    public bool RequiresAttachment { get; set; }

    public bool IsActive { get; set; } = true;

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<Matter> Matters { get; set; } = [];
}

/// <summary>事项实例。表单数据以 JSON 保存，字段随类型定义而变，不需要为每类事务建表。</summary>
public class Matter
{
    public int Id { get; set; }

    [MaxLength(40)]
    public string Code { get; set; } = "";

    public int MatterTypeId { get; set; }
    public MatterType? Type { get; set; }

    [MaxLength(160)]
    public string Title { get; set; } = "";

    public int ApplicantId { get; set; }
    public Member? Applicant { get; set; }

    public int OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }

    /// <summary>提交时的表单快照 JSON，含字段 key 与值。</summary>
    public string FormData { get; set; } = "{}";

    public MatterStatus Status { get; set; } = MatterStatus.Draft;

    public int CurrentStep { get; set; }

    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

    public DateTime? Deadline { get; set; }

    public DateTime? CompletedAt { get; set; }

    [MaxLength(500)]
    public string? Result { get; set; }

    [MaxLength(40)]
    public string? CertificateNo { get; set; }

    [MaxLength(40)]
    public string? ReceiptNo { get; set; }

    public decimal FeeAmount { get; set; }

    public MatterFeeStatus FeeStatus { get; set; } = MatterFeeStatus.NotRequired;

    public DateTime? ArchivedAt { get; set; }

    [MaxLength(40)]
    public string? ArchiveRef { get; set; }

    public List<MatterStep> Steps { get; set; } = [];
    public List<MatterAttachment> Attachments { get; set; } = [];
    public List<MatterEvent> Events { get; set; } = [];
}

/// <summary>
/// 通用事项实体。MatterType 定义表单 schema、审批方式、时限、收费和出证前缀；Matter 保存表单快照、审批步骤、附件、留言、收费、办结结果与归档号。
/// </summary>
public class MatterStep
{
    public int Id { get; set; }

    public int MatterId { get; set; }
    public Matter? Matter { get; set; }

    public int Order { get; set; }

    public int? OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }

    [MaxLength(40)]
    public string? RoleCode { get; set; }

    public ApprovalDecision Decision { get; set; } = ApprovalDecision.Pending;

    public int? DecidedById { get; set; }
    public Member? DecidedBy { get; set; }

    public DateTime? DecidedAt { get; set; }

    [MaxLength(400)]
    public string? Remark { get; set; }
}

public class MatterAttachment
{
    public int Id { get; set; }

    public int MatterId { get; set; }
    public Matter? Matter { get; set; }

    [MaxLength(200)]
    public string FileName { get; set; } = "";

    [MaxLength(300)]
    public string StoredPath { get; set; } = "";

    public long Size { get; set; }

    [MaxLength(64)]
    public string Sha256 { get; set; } = "";

    public int UploadedById { get; set; }
    public Member? UploadedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>事项时间线：受理、审批、补件、收费、出证、归档均可留痕，供送达与档案引用。</summary>
public class MatterEvent
{
    public int Id { get; set; }

    public int MatterId { get; set; }
    public Matter? Matter { get; set; }

    [MaxLength(40)]
    public string Action { get; set; } = "";

    [MaxLength(500)]
    public string? Detail { get; set; }

    public int? ByMemberId { get; set; }
    public Member? ByMember { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}


