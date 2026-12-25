// ─────────────────────────────────────────────────────────────
// 文件：ShuhengDbContext.cs
// 说明：EF Core 上下文。集中声明 DbSet、关系、索引、唯一约束和值转换；数据库结构由 EnsureCreated 建立，新增实体/列后开发库需重建。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Domain.Entities;

namespace Shuheng.Infrastructure;

/// <summary>
/// 平台数据上下文。同一模型可落 SQLite（默认，便携部署）或 MySQL（沿用旧库环境）。
/// 枚举一律以字符串存储，便于跨库迁移与人工查库。
/// </summary>
public partial class ShuhengDbContext(DbContextOptions<ShuhengDbContext> options) : DbContext(options)
{
    public DbSet<OrgUnit> OrgUnits => Set<OrgUnit>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<MembershipApplication> MembershipApplications => Set<MembershipApplication>();
    public DbSet<ApprovalStep> ApprovalSteps => Set<ApprovalStep>();

    public DbSet<LegalDocument> LegalDocuments => Set<LegalDocument>();
    public DbSet<LegalArticle> LegalArticles => Set<LegalArticle>();

    public DbSet<Vote> Votes => Set<Vote>();
    public DbSet<VoteOption> VoteOptions => Set<VoteOption>();
    public DbSet<VoteBallot> VoteBallots => Set<VoteBallot>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<Election> Elections => Set<Election>();
    public DbSet<ElectionCandidate> ElectionCandidates => Set<ElectionCandidate>();

    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<TicketUpdate> TicketUpdates => Set<TicketUpdate>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<MatterType> MatterTypes => Set<MatterType>();
    public DbSet<Matter> Matters => Set<Matter>();
    public DbSet<MatterStep> MatterSteps => Set<MatterStep>();
    public DbSet<MatterAttachment> MatterAttachments => Set<MatterAttachment>();
    public DbSet<MatterEvent> MatterEvents => Set<MatterEvent>();
    public DbSet<DocumentStamp> DocumentStamps => Set<DocumentStamp>();
    public DbSet<DocumentAccessLog> DocumentAccessLogs => Set<DocumentAccessLog>();
    public DbSet<Meeting> Meetings => Set<Meeting>();
    public DbSet<MeetingParticipant> MeetingParticipants => Set<MeetingParticipant>();
    public DbSet<MeetingMessage> MeetingMessages => Set<MeetingMessage>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<GpgKey> GpgKeys => Set<GpgKey>();
    public DbSet<Challenge> Challenges => Set<Challenge>();

    public DbSet<Certification> Certifications => Set<Certification>();
    public DbSet<CertificationLevel> CertificationLevels => Set<CertificationLevel>();
    public DbSet<CertificationSubject> CertificationSubjects => Set<CertificationSubject>();
    public DbSet<CertificationHolder> CertificationHolders => Set<CertificationHolder>();
    public DbSet<ExamPaper> ExamPapers => Set<ExamPaper>();
    public DbSet<ExamQuestion> ExamQuestions => Set<ExamQuestion>();
    public DbSet<ExamSession> ExamSessions => Set<ExamSession>();
    public DbSet<ExamRegistration> ExamRegistrations => Set<ExamRegistration>();
    public DbSet<ExamAttempt> ExamAttempts => Set<ExamAttempt>();

    public DbSet<BookNumber> BookNumbers => Set<BookNumber>();
    public DbSet<CodeTableEntry> CodeTableEntries => Set<CodeTableEntry>();
    public DbSet<Qualification> Qualifications => Set<Qualification>();
    public DbSet<EscortTask> EscortTasks => Set<EscortTask>();
    public DbSet<TaskEvent> TaskEvents => Set<TaskEvent>();
    public DbSet<FundingRequest> FundingRequests => Set<FundingRequest>();
    public DbSet<DisciplineCase> DisciplineCases => Set<DisciplineCase>();
    public DbSet<Appeal> Appeals => Set<Appeal>();
    public DbSet<JudicialPanelMember> JudicialPanelMembers => Set<JudicialPanelMember>();
    public DbSet<JudicialEvidence> JudicialEvidence => Set<JudicialEvidence>();
    public DbSet<JudicialHearing> JudicialHearings => Set<JudicialHearing>();
    public DbSet<JudicialServiceRecord> JudicialServiceRecords => Set<JudicialServiceRecord>();
    public DbSet<JudicialExecution> JudicialExecutions => Set<JudicialExecution>();
    public DbSet<ExecutionObjection> ExecutionObjections => Set<ExecutionObjection>();
    public DbSet<MediationCase> MediationCases => Set<MediationCase>();
    public DbSet<PardonOrder> PardonOrders => Set<PardonOrder>();
    public DbSet<JudicialProtest> JudicialProtests => Set<JudicialProtest>();
    public DbSet<RecusalRequest> RecusalRequests => Set<RecusalRequest>();
    public DbSet<OffenseDefinition> OffenseDefinitions => Set<OffenseDefinition>();
    public DbSet<UnwelcomeListEntry> UnwelcomeListEntries => Set<UnwelcomeListEntry>();
    public DbSet<JudicialEvent> JudicialEvents => Set<JudicialEvent>();
    public DbSet<JudicialParticipant> JudicialParticipants => Set<JudicialParticipant>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        ConfigureWallet(b);
        ConfigureCharter(b);

        // ---- 机关（自引用树） ----
        b.Entity<OrgUnit>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.ParentId);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.ShortName).HasMaxLength(100);
            e.Property(x => x.Code).HasMaxLength(60).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.SeatRoleCodes).HasMaxLength(300);
            e.HasOne(x => x.Parent).WithMany(x => x.Children)
                .HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        // ---- 会员、职务、任职 ----
        b.Entity<Member>(e =>
        {
            e.HasIndex(x => x.Handle).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Category);
            e.Property(x => x.Handle).HasMaxLength(64).IsRequired();
            e.Property(x => x.Email).HasMaxLength(200).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(400);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Role>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Code).HasMaxLength(64).IsRequired();
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        });

        b.Entity<Appointment>(e =>
        {
            e.HasIndex(x => new { x.MemberId, x.RoleId, x.OrgUnitId });
            e.HasOne(x => x.Member).WithMany(x => x.Appointments).HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MembershipApplication>(e =>
        {
            e.HasIndex(x => x.Status);
            e.Property(x => x.Motto).HasMaxLength(4000);
            e.HasOne(x => x.Applicant).WithMany().HasForeignKey(x => x.ApplicantMemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.TargetOrgUnit).WithMany().HasForeignKey(x => x.TargetOrgUnitId)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ApprovalStep>(e =>
        {
            e.HasIndex(x => new { x.ApplicationId, x.Order });
            e.HasOne(x => x.Application).WithMany(x => x.Steps).HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        // ---- 规范性文书 ----
        b.Entity<LegalDocument>(e =>
        {
            e.HasIndex(x => new { x.Kind, x.Status });
            e.HasIndex(x => x.DocNumber);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.DocNumber).HasMaxLength(100);
            e.Property(x => x.Body).HasColumnType("TEXT");
            e.HasOne(x => x.IssuingOrgUnit).WithMany().HasForeignKey(x => x.IssuingOrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<LegalArticle>(e =>
        {
            e.HasIndex(x => new { x.DocumentId, x.ArticleNumber }).IsUnique();
            e.HasIndex(x => x.Chapter);
            e.Property(x => x.Text).HasColumnType("TEXT");
            e.HasOne(x => x.Document).WithMany(x => x.Articles).HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        // ---- 议事 ----
        b.Entity<Vote>(e =>
        {
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Deadline);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.QuorumRatio).HasPrecision(5, 4);
            e.HasOne(x => x.InitiatedBy).WithMany().HasForeignKey(x => x.InitiatedByMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<VoteOption>(e =>
        {
            e.HasOne(x => x.Vote).WithMany(x => x.Options).HasForeignKey(x => x.VoteId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<VoteBallot>(e =>
        {
            e.HasIndex(x => new { x.VoteId, x.MemberId }).IsUnique();
            e.HasOne(x => x.Vote).WithMany(x => x.Ballots).HasForeignKey(x => x.VoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Option).WithMany().HasForeignKey(x => x.OptionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Proposal>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Status);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.HasOne(x => x.Proposer).WithMany().HasForeignKey(x => x.ProposerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.TargetMember).WithMany().HasForeignKey(x => x.TargetMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vote).WithMany().HasForeignKey(x => x.VoteId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Election>(e =>
        {
            e.HasIndex(x => new { x.Year, x.Title });
            e.HasIndex(x => x.Kind);
            e.HasOne(x => x.Vote).WithMany().HasForeignKey(x => x.VoteId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ElectionCandidate>(e =>
        {
            e.HasIndex(x => new { x.ElectionId, x.MemberId }).IsUnique();
            e.HasOne(x => x.Election).WithMany(x => x.Candidates).HasForeignKey(x => x.ElectionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        // ---- 事务 ----
        b.Entity<Ticket>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Deadline);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.HasOne(x => x.Submitter).WithMany().HasForeignKey(x => x.SubmitterId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ReceiverOrgUnit).WithMany().HasForeignKey(x => x.ReceiverOrgUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Handler).WithMany().HasForeignKey(x => x.HandlerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TicketUpdate>(e =>
        {
            e.HasOne(x => x.Ticket).WithMany(x => x.Updates).HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Document>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => new { x.OwnerOrgUnitId, x.Status });
            e.HasIndex(x => x.Classification);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.FilePath).HasMaxLength(600);
            e.HasOne(x => x.OwnerOrgUnit).WithMany().HasForeignKey(x => x.OwnerOrgUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Uploader).WithMany().HasForeignKey(x => x.UploaderId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DocumentStamp>(e =>
        {
            e.HasOne(x => x.Document).WithMany(x => x.Stamps).HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DocumentAccessLog>(e =>
        {
            e.HasIndex(x => new { x.DocumentId, x.CreatedAt });
            e.HasOne(x => x.Document).WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Meeting>(e =>
        {
            e.HasIndex(x => x.ScheduledAt);
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Host).WithMany().HasForeignKey(x => x.HostId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MeetingParticipant>(e =>
        {
            e.HasIndex(x => new { x.MeetingId, x.MemberId }).IsUnique();
            e.HasOne(x => x.Meeting).WithMany(x => x.Participants).HasForeignKey(x => x.MeetingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MeetingMessage>(e =>
        {
            e.HasIndex(x => new { x.MeetingId, x.CreatedAt });
            e.HasOne(x => x.Meeting).WithMany(x => x.Messages).HasForeignKey(x => x.MeetingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Notification>(e =>
        {
            e.HasIndex(x => new { x.MemberId, x.IsRead });
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => new { x.Category, x.Action });
            e.Property(x => x.Detail).HasColumnType("TEXT");
        });

        b.Entity<Setting>(e =>
        {
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(120).IsRequired();
            e.Property(x => x.Value).HasColumnType("TEXT");
        });

        b.Entity<GpgKey>(e =>
        {
            e.HasIndex(x => new { x.OwnerType, x.OwnerId, x.KeyType }).IsUnique();
            e.HasIndex(x => x.Fingerprint);
            e.Property(x => x.KeyData).HasColumnType("TEXT");
            e.Property(x => x.EncryptedKeyData).HasColumnType("TEXT");
        });

        b.Entity<Challenge>(e =>
        {
            e.HasIndex(x => new { x.MemberId, x.Purpose, x.ConsumedAt });
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        // ---- 认证与考试 ----
        b.Entity<Certification>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        });

        b.Entity<CertificationLevel>(e =>
        {
            e.HasIndex(x => new { x.CertificationId, x.Rank }).IsUnique();
            e.HasOne(x => x.Certification).WithMany(x => x.Levels).HasForeignKey(x => x.CertificationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CertificationSubject>(e =>
        {
            e.HasOne(x => x.Certification).WithMany(x => x.Subjects).HasForeignKey(x => x.CertificationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CertificationHolder>(e =>
        {
            e.HasIndex(x => x.CertificateNo).IsUnique();
            e.HasIndex(x => new { x.MemberId, x.CertificationId, x.Status });
            e.HasOne(x => x.Certification).WithMany().HasForeignKey(x => x.CertificationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Level).WithMany().HasForeignKey(x => x.LevelId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ExamPaper>(e =>
        {
            e.HasIndex(x => new { x.Type, x.Status });
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.HasOne(x => x.Certification).WithMany().HasForeignKey(x => x.CertificationId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ExamQuestion>(e =>
        {
            // 题号按题型分段编号（单选 1-20、多选 1-5……），故唯一约束须含题型。
            e.HasIndex(x => new { x.PaperId, x.Section, x.Number }).IsUnique();
            e.Property(x => x.Stem).HasColumnType("TEXT");
            e.Property(x => x.OptionsJson).HasColumnType("TEXT");
            e.Property(x => x.Score).HasPrecision(6, 2);
            e.HasOne(x => x.Paper).WithMany(x => x.Questions).HasForeignKey(x => x.PaperId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ExamSession>(e =>
        {
            e.HasIndex(x => x.StartsAt);
            e.HasOne(x => x.Paper).WithMany().HasForeignKey(x => x.PaperId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ExamRegistration>(e =>
        {
            e.HasIndex(x => new { x.SessionId, x.MemberId }).IsUnique();
            e.HasIndex(x => x.TicketNo);
            e.HasOne(x => x.Session).WithMany(x => x.Registrations).HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ExamAttempt>(e =>
        {
            e.HasIndex(x => x.RegistrationId).IsUnique();
            e.Property(x => x.AnswersJson).HasColumnType("TEXT");
            e.Property(x => x.ObjectiveScore).HasPrecision(6, 2);
            e.Property(x => x.SubjectiveScore).HasPrecision(6, 2);
            e.Property(x => x.TotalScore).HasPrecision(6, 2);
            e.HasOne(x => x.Registration).WithOne(x => x.Attempt).HasForeignKey<ExamAttempt>(x => x.RegistrationId).OnDelete(DeleteBehavior.Cascade);
        });

        // ---- 书籍号 ----
        b.Entity<BookNumber>(e =>
        {
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => new { x.Year, x.LanguageCode, x.ContentCode, x.Serial }).IsUnique();
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.HasOne(x => x.ApplicantOrgUnit).WithMany().HasForeignKey(x => x.ApplicantOrgUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Applicant).WithMany().HasForeignKey(x => x.ApplicantMemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CodeTableEntry>(e =>
        {
            e.HasIndex(x => new { x.TableType, x.Code }).IsUnique();
            e.Property(x => x.Label).HasMaxLength(100).IsRequired();
        });

        // ---- 资质、任务、资金 ----
        b.Entity<Qualification>(e =>
        {
            e.HasIndex(x => new { x.MemberId, x.Status });
            e.Property(x => x.DepositAmount).HasPrecision(12, 2);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Reviewer).WithMany().HasForeignKey(x => x.ReviewerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<EscortTask>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Deadline);
            e.Property(x => x.Reward).HasPrecision(12, 2);
            e.Property(x => x.Deposit).HasPrecision(12, 2);
            e.HasOne(x => x.Taker).WithMany().HasForeignKey(x => x.TakerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Dispatcher).WithMany().HasForeignKey(x => x.DispatcherId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<TaskEvent>(e =>
        {
            e.HasIndex(x => new { x.TaskId, x.CreatedAt });
            e.HasOne(x => x.Task).WithMany(x => x.Events).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FundingRequest>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Status);
            e.Property(x => x.Amount).HasPrecision(12, 2);
            e.HasOne(x => x.Applicant).WithMany().HasForeignKey(x => x.ApplicantMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DisciplineCase>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasIndex(x => new { x.ProcedureLevel, x.Status });
            e.Property(x => x.FineAmount).HasPrecision(12, 2);
            e.Property(x => x.ChargesJson).HasColumnType("TEXT");
            e.Property(x => x.JudgmentReasoning).HasColumnType("TEXT");
            e.Property(x => x.PublicSummary).HasColumnType("TEXT");
            e.HasOne(x => x.Subject).WithMany().HasForeignKey(x => x.SubjectMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Prosecutor).WithMany().HasForeignKey(x => x.ProsecutorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.DefenseAgent).WithMany().HasForeignKey(x => x.DefenseAgentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Appeal>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.Status });
            e.HasIndex(x => x.Kind);
            e.Property(x => x.Grounds).HasColumnType("TEXT");
            e.HasOne(x => x.Case).WithMany(x => x.Appeals).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialPanelMember>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.MemberId }).IsUnique();
            e.HasOne(x => x.Case).WithMany(x => x.Panel).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialEvidence>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.ExhibitNo });
            e.Property(x => x.Description).HasColumnType("TEXT");
            e.Property(x => x.ExaminationNote).HasColumnType("TEXT");
            e.HasOne(x => x.Case).WithMany(x => x.EvidenceItems).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CollectedBy).WithMany().HasForeignKey(x => x.CollectedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialHearing>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.ScheduledAt });
            e.Property(x => x.Transcript).HasColumnType("TEXT");
            e.Property(x => x.Statements).HasColumnType("TEXT");
            e.HasOne(x => x.Case).WithMany(x => x.Hearings).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.PresidedBy).WithMany().HasForeignKey(x => x.PresidedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialServiceRecord>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.ServedAt });
            e.HasOne(x => x.Case).WithMany(x => x.ServiceRecords).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ServedBy).WithMany().HasForeignKey(x => x.ServedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialExecution>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.Status });
            e.Property(x => x.FineAmount).HasPrecision(12, 2);
            e.Property(x => x.FinePaid).HasPrecision(12, 2);
            e.HasOne(x => x.Case).WithMany(x => x.Executions).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ExecutionObjection>(e =>
        {
            e.HasOne(x => x.Execution).WithMany(x => x.Objections).HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MediationCase>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne(x => x.Applicant).WithMany().HasForeignKey(x => x.ApplicantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Respondent).WithMany().HasForeignKey(x => x.RespondentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Mediator).WithMany().HasForeignKey(x => x.MediatorId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PardonOrder>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne(x => x.TargetMember).WithMany().HasForeignKey(x => x.TargetMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialProtest>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne(x => x.Inspector).WithMany().HasForeignKey(x => x.InspectorId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RecusalRequest>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.Status });
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.TargetMember).WithMany().HasForeignKey(x => x.TargetMemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.RequestedBy).WithMany().HasForeignKey(x => x.RequestedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<OffenseDefinition>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.FineMin).HasPrecision(12, 2);
            e.Property(x => x.FineMax).HasPrecision(12, 2);
        });

        b.Entity<UnwelcomeListEntry>(e =>
        {
            e.HasIndex(x => new { x.MemberId, x.IsActive });
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<JudicialEvent>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.CreatedAt });
            e.Property(x => x.Detail).HasColumnType("TEXT");
            e.HasOne(x => x.Case).WithMany(x => x.Events).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<JudicialParticipant>(e =>
        {
            e.HasIndex(x => new { x.CaseId, x.Role });
            e.HasOne(x => x.Case).WithMany(x => x.Participants).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MatterType>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => new { x.Category, x.SortOrder });
            e.Property(x => x.FeeAmount).HasPrecision(12, 2);
        });

        b.Entity<Matter>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => new { x.Status, x.SubmittedAt });
            e.HasIndex(x => new { x.ApplicantId, x.Status });
            e.HasIndex(x => x.OrgUnitId);
            e.Property(x => x.FeeAmount).HasPrecision(12, 2);
            e.HasOne(x => x.Type).WithMany(x => x.Matters).HasForeignKey(x => x.MatterTypeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Applicant).WithMany().HasForeignKey(x => x.ApplicantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MatterStep>(e =>
        {
            e.HasIndex(x => new { x.MatterId, x.Order });
            e.HasOne(x => x.Matter).WithMany(x => x.Steps).HasForeignKey(x => x.MatterId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.OrgUnit).WithMany().HasForeignKey(x => x.OrgUnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.DecidedBy).WithMany().HasForeignKey(x => x.DecidedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MatterAttachment>(e =>
        {
            e.HasIndex(x => x.MatterId);
            e.HasOne(x => x.Matter).WithMany(x => x.Attachments).HasForeignKey(x => x.MatterId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.UploadedBy).WithMany().HasForeignKey(x => x.UploadedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MatterEvent>(e =>
        {
            e.HasIndex(x => new { x.MatterId, x.CreatedAt });
            e.HasOne(x => x.Matter).WithMany(x => x.Events).HasForeignKey(x => x.MatterId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ByMember).WithMany().HasForeignKey(x => x.ByMemberId).OnDelete(DeleteBehavior.Restrict);
        });

        // 枚举一律存字符串，避免跨库不一致。
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                if (property.ClrType.IsEnum)
                {
                    property.SetProviderClrType(typeof(string));
                }
            }
        }
    }
}

