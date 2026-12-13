// ─────────────────────────────────────────────────────────────
// 文件：Certification.cs
// 说明：认证领域实体。描述认证项目、级别、前置级别、考试科目、证书持有人及其有效期；证书编号与状态由认证/考试服务维护。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>认证项目。如「排版人员认证」，其科目与级别由行政命令设定。</summary>
public class Certification
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public CertificationCategory Category { get; set; }
    public string Basis { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<CertificationLevel> Levels { get; set; } = new();
    public List<CertificationSubject> Subjects { get; set; } = new();
}

/// <summary>
/// 认证领域实体。描述认证项目、级别、前置级别、考试科目、证书持有人及其有效期；证书编号与状态由认证/考试服务维护。
/// </summary>
public class CertificationLevel
{
    public int Id { get; set; }
    public int CertificationId { get; set; }
    public Certification? Certification { get; set; }
    public string Name { get; set; } = "";   // 初级／中级／高级
    public int Rank { get; set; }            // 1..3
    public string PrerequisiteLevel { get; set; } = "";
    public int ValidMonths { get; set; } = 36;
    public int PassScore { get; set; } = 96;
}

public class CertificationSubject
{
    public int Id { get; set; }
    public int CertificationId { get; set; }
    public Certification? Certification { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

/// <summary>持证人。有效期、换发、暂停、撤销均可追溯。</summary>
public class CertificationHolder
{
    public int Id { get; set; }
    public int CertificationId { get; set; }
    public Certification? Certification { get; set; }
    public int LevelId { get; set; }
    public CertificationLevel? Level { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public string CertificateNo { get; set; } = "";
    public DateTime IssuedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public HolderStatus Status { get; set; } = HolderStatus.Valid;
    public string StatusReason { get; set; } = "";
    public DateTime? RevokedAt { get; set; }
}

/// <summary>试卷。题型、分值、及格线均随卷保存；命题须经审议（Approved）方可开考。</summary>
public class ExamPaper
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public ExamType Type { get; set; }
    public int? CertificationId { get; set; }
    public Certification? Certification { get; set; }
    public int DurationMinutes { get; set; } = 90;
    public int TotalScore { get; set; } = 160;
    public int PassScore { get; set; } = 96;
    public ExamPaperStatus Status { get; set; } = ExamPaperStatus.Draft;
    public string Basis { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ApprovedAt { get; set; }
    public List<ExamQuestion> Questions { get; set; } = new();
}

public class ExamQuestion
{
    public int Id { get; set; }
    public int PaperId { get; set; }
    public ExamPaper? Paper { get; set; }
    public QuestionSection Section { get; set; }
    public int Number { get; set; }
    public string Stem { get; set; } = "";
    /// <summary>选项。JSON 数组：[{"key":"A","text":"..."}]</summary>
    public string OptionsJson { get; set; } = "";
    /// <summary>标准答案。客观题如 "C"、"ABD"、"√"；简答题为评分要点。</summary>
    public string Answer { get; set; } = "";
    public decimal Score { get; set; }
    public string ClozeGroup { get; set; } = "";
    public string Explanation { get; set; } = "";
}

public class ExamSession
{
    public int Id { get; set; }
    public int PaperId { get; set; }
    public ExamPaper? Paper { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public ExamSessionStatus Status { get; set; } = ExamSessionStatus.Scheduled;
    public string EntryUrl { get; set; } = "";
    public string Venue { get; set; } = "线上考场";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<ExamRegistration> Registrations { get; set; } = new();
}

public class ExamRegistration
{
    public int Id { get; set; }
    public int SessionId { get; set; }
    public ExamSession? Session { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }
    public bool IsRetake { get; set; }
    public int AttemptNo { get; set; } = 1;
    /// <summary>报考级别（Rank）。初级认证为 1，中级为 2，高级为 3。</summary>
    public int LevelRank { get; set; } = 1;
    public RegistrationStatus Status { get; set; } = RegistrationStatus.Registered;
    public string TicketNo { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public ExamAttempt? Attempt { get; set; }
}

public class ExamAttempt
{
    public int Id { get; set; }
    public int RegistrationId { get; set; }
    public ExamRegistration? Registration { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public decimal ObjectiveScore { get; set; }
    public decimal SubjectiveScore { get; set; }
    public decimal TotalScore { get; set; }
    public bool Passed { get; set; }
    public int? GraderId { get; set; }
    public DateTime? GradedAt { get; set; }
    /// <summary>答卷。JSON：[{"questionId":1,"answer":"C"}]</summary>
    public string AnswersJson { get; set; } = "[]";
    public AttemptStatus Status { get; set; } = AttemptStatus.InProgress;
    public string Remark { get; set; } = "";
}


