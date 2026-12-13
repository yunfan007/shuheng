// ─────────────────────────────────────────────────────────────
// 文件：Services.cs
// 说明：平台服务实体。包含会员、通知、审计日志、系统设置、GPG 密钥、文件记录等跨模块基础数据。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>
/// 平台服务实体。包含会员、通知、审计日志、系统设置、GPG 密钥、文件记录等跨模块基础数据。
/// </summary>
public class Ticket
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int SubmitterId { get; set; }
    public Member? Submitter { get; set; }
    public int ReceiverOrgUnitId { get; set; }
    public OrgUnit? ReceiverOrgUnit { get; set; }
    public TicketStatus Status { get; set; } = TicketStatus.Submitted;
    public TicketPriority Priority { get; set; } = TicketPriority.Normal;
    public int? HandlerId { get; set; }
    public Member? Handler { get; set; }
    public string Resolution { get; set; } = "";
    public DateTime Deadline { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public List<TicketUpdate> Updates { get; set; } = new();
}

public class TicketUpdate
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public Ticket? Ticket { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Action { get; set; } = "";
    public string Remark { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>文书档案。密级、可见范围、版本与签章，覆盖纲要「印章与文书」「档案与卷宗」两章。</summary>
public class Document
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public Classification Classification { get; set; } = Classification.Internal;
    public int OwnerOrgUnitId { get; set; }
    public OrgUnit? OwnerOrgUnit { get; set; }
    public int UploaderId { get; set; }
    public Member? Uploader { get; set; }
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public string ContentHash { get; set; } = "";
    public string Version { get; set; } = "1.0";
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public Visibility Visibility { get; set; } = Visibility.OrgUnit;
    public string VisibleOrgUnitIds { get; set; } = "";
    public string VisibleMemberIds { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime? EffectiveAt { get; set; }
    public DateTime? RetentionUntil { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public List<DocumentStamp> Stamps { get; set; } = new();
}

public class DocumentStamp
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }
    public string StampName { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public int PosX { get; set; }
    public int PosY { get; set; }
    public int Page { get; set; } = 1;
    public int AppliedByMemberId { get; set; }
    public string Signature { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class DocumentAccessLog
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }
    public int MemberId { get; set; }
    public string Action { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Meeting
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int OrgUnitId { get; set; }
    public OrgUnit? OrgUnit { get; set; }
    public int HostId { get; set; }
    public Member? Host { get; set; }
    public MeetingStatus Status { get; set; } = MeetingStatus.Scheduled;
    public DateTime ScheduledAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string Agenda { get; set; } = "";
    public string Minutes { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<MeetingParticipant> Participants { get; set; } = new();
    public List<MeetingMessage> Messages { get; set; } = new();
}

public class MeetingParticipant
{
    public int Id { get; set; }
    public int MeetingId { get; set; }
    public Meeting? Meeting { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public bool IsHost { get; set; }
    public bool IsMuted { get; set; }
    public DateTime? JoinedAt { get; set; }
    public DateTime? LeftAt { get; set; }
}

public class MeetingMessage
{
    public int Id { get; set; }
    public int MeetingId { get; set; }
    public Meeting? Meeting { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Notification
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public NotificationType Type { get; set; } = NotificationType.System;
    public string RelatedType { get; set; } = "";
    public int? RelatedId { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AuditLog
{
    public long Id { get; set; }
    public int? MemberId { get; set; }
    public Member? Member { get; set; }
    public string Action { get; set; } = "";
    public string Category { get; set; } = "";
    public string Detail { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Setting
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class GpgKey
{
    public int Id { get; set; }
    public KeyOwnerType OwnerType { get; set; }
    public int OwnerId { get; set; }
    public KeyType KeyType { get; set; }
    public string KeyData { get; set; } = "";
    public string EncryptedKeyData { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>质询。用于密钥核验与免密码登录（签名应答）。</summary>
public class Challenge
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public ChallengePurpose Purpose { get; set; }
    public string Value { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime? ConsumedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}


