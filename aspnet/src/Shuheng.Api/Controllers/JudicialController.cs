// ─────────────────────────────────────────────────────────────
// 文件：JudicialController.cs
// 说明：司法程序主控制器。覆盖分级受理、审判组织、起诉与送达、证据与质证、听证、审判、上诉、再审、执行、执行异议、赦免与结案。
// 维护：司法状态迁移必须与 PHP 版 JudicialController 保持一致；新增字段同步数据库升级脚本与前端司法页。
// ─────────────────────────────────────────────────────────────

using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record JudicialCreateRequest(
    int? SubjectMemberId, string? SubjectHandle, DisciplineType Type, string Summary,
    string? Evidence, bool Anonymous, string? OffenseCode, SanctionType ProposedSanction,
    decimal FineAmount, int SuspensionDays, bool Confiscation);

public sealed record JudicialAcceptRequest(
    JudicialProcedureLevel? ProcedureLevel, string? OffenseCode, SanctionType ProposedSanction,
    decimal FineAmount, int SuspensionDays, bool Confiscation, string? Note);

public sealed record JudicialPanelRequest(int[] JudgeIds, int[]? JuryIds);

public sealed record JudicialIndictRequest(
    string? Charges, SanctionType ProposedSanction, decimal FineAmount, int SuspensionDays,
    bool Confiscation, int DefenseDays, int? ProsecutorId);

public sealed record JudicialServiceRequest(
    string DocType, string Method, int DeadlineDays, string? Note);

public sealed record EvidenceCreateRequest(
    EvidenceType Type, string Title, string Source, string? Description, string? FilePath,
    string? Hash, string? ExhibitNo, bool IsSealed);

public sealed record EvidenceExamineRequest(EvidenceAdmissibility Admissibility, string? Note);

public sealed record JudicialHearingRequest(DateTime HearingAt, bool IsPublic, string? Participants);

public sealed record HearingRecordRequest(
    DateTime? HeldAt, int? PresidedById, string? Participants, bool IsPublic,
    string? Transcript, string? Statements, string? EvidenceNote, string? FinalStatement, string? AbsentNote);

public sealed record JudicialVoteInput(int MemberId, string Vote, string? Opinion);

public sealed record JudicialTrialRequest(
    DateTime? StartedAt, string? JudgmentNo, string JudgmentSummary, string JudgmentReasoning,
    string Decision, SanctionType SanctionType, decimal FineAmount, int SuspensionDays,
    bool Confiscation, int UnwelcomeMonths, bool GuaranteeRequired, JudicialVoteInput[]? Votes);

public sealed record JudicialPublishRequest(string? PublicSummary);

public sealed record JudicialAppealRequest(string Content, string? Grounds);

public sealed record JudicialReviewRequest(AppealDecisionType DecisionType, string Decision);

public sealed record JudicialRetrialRequest(string Grounds);

public sealed record JudicialExecuteRequest(
    string Measures, decimal FineAmount, decimal FinePaid, string? Note, DateTime? SuspendedUntil);

public sealed record JudicialObjectionRequest(string Reason);

public sealed record JudicialObjectionDecisionRequest(bool Sustained, string Decision);

public sealed record JudicialPardonRequest(PardonType Type, string Reason, string? Scope, string? OrderText);

/// <summary>司法案件主控制器。</summary>
[Route("api/judicial")]
public sealed class JudicialController(
    ShuhengDbContext db, MemberContext context, AuditService audit,
    NotificationService notifier, SequenceService sequence) : ApiControllerBase
{
    private static readonly SemaphoreSlim DeemedAppealLock = new(1, 1);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? scope, [FromQuery] DisciplineStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        await SweepDeemedAppealsAsync(ct);
        var member = await context.RequireMemberAsync(ct);
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        var query = db.DisciplineCases.AsNoTracking().Include(c => c.Subject).AsQueryable();

        if (scope == "mine" || !judicial)
            query = query.Where(c => c.SubjectMemberId == member.Id || c.ComplainantId == member.Id);
        if (status is not null) query = query.Where(c => c.Status == status);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(c => c.Id).Skip(skip).Take(take)
            .Select(c => new
            {
                c.Id, c.Code, c.Type, c.Status, c.Summary, c.SanctionType, c.ProposedSanction,
                c.ProcedureLevel, c.OffenseName, c.CreatedAt, c.DecidedAt, c.EffectiveAt,
                c.SubjectMemberId, subject = c.Subject!.DisplayName
            }).ToListAsync(ct);

        return Ok(new PagedResult<object>(rows.Cast<object>().ToList(), total, current, size));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        await SweepDeemedAppealsAsync(ct);
        var member = await context.RequireMemberAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        var bureau = await context.IsBureauAsync(member.Id, ct);
        var inspector = await context.IsJudicialInspectorAsync(member.Id, ct);
        var isParty = c.SubjectMemberId == member.Id || c.ComplainantId == member.Id ||
                      c.Panel.Any(p => p.MemberId == member.Id);
        if (!judicial && !bureau && !inspector && !isParty)
            throw new UnauthorizedAccessException("无权查看该司法案件。");

        var pendingAppeal = c.Appeals.Any(a => a.Status == AppealStatus.Pending);
        return Ok(new
        {
            c.Id, c.Code, c.Type, c.Status, c.ProcedureLevel, c.Summary,
            evidenceSummary = c.Evidence,
            c.OffenseCode, c.OffenseName, c.ChargesJson, c.ProposedSanction, c.SanctionType,
            c.FineAmount, c.SuspensionDays, c.Confiscation, c.UnwelcomeMonths, c.GuaranteeRequired,
            c.Decision, c.DecisionBasis, c.JudgmentNo, c.JudgmentSummary, c.JudgmentReasoning,
            c.PublicSummary, c.IsPublished, c.AppealWaived, c.ProsecutionStatus, c.ProsecutionDecision,
            c.CreatedAt, c.AcceptedAt, c.IndictedAt, c.IndictmentServedAt, c.NoticeServedAt,
            c.TrialStartedAt, c.JudgmentAt, c.JudgmentPublishedAt, c.AppealDeadline, c.EffectiveAt,
            c.ExecutionStartedAt, c.ExecutionCompletedAt, c.ClosedAt, c.DecidedAt,
            c.SubjectMemberId, subject = c.Subject?.DisplayName,
            complainant = c.IsAnonymousComplainant ? "匿名" : c.ComplainantHandle,
            prosecutor = c.Prosecutor?.DisplayName,
            defenseAgent = c.DefenseAgent?.DisplayName,
            c.TrialPanelSize, c.ProcedureNote,
            canAdjudicate = judicial && c.SubjectMemberId != member.Id && c.ComplainantId != member.Id,
            canManage = judicial && c.SubjectMemberId != member.Id && c.ComplainantId != member.Id,
            canTry = judicial && c.SubjectMemberId != member.Id && c.ComplainantId != member.Id &&
                     c.Panel.Any(p => p.MemberId == member.Id && p.Role != "Jury" && !p.IsRecused),
            canProsecute = await context.IsProsecutorAsync(member.Id, ct),
            canReviewAppeal = bureau,
            canPardon = bureau,
            canInspect = inspector,
            isSubject = c.SubjectMemberId == member.Id,
            isComplainant = c.ComplainantId == member.Id,
            pendingAppeal,
            panel = c.Panel.Select(p => new
            {
                p.Id, p.MemberId, name = p.Member?.DisplayName, p.Role, p.Vote, p.Opinion, p.IsRecused
            }),
            evidenceItems = c.EvidenceItems.OrderBy(e => e.Id).Select(e => new
            {
                e.Id, e.ExhibitNo, e.Type, e.Title, e.Source, e.Description, e.FilePath, e.Hash,
                e.CollectedAt, e.Admissibility, e.ExaminationNote, e.ExaminedAt, e.IsSealed,
                collectedBy = e.CollectedBy?.DisplayName
            }),
            hearings = c.Hearings.OrderBy(h => h.ScheduledAt).Select(h => new
            {
                h.Id, h.ScheduledAt, h.HeldAt, h.PresidedById, h.Participants, h.IsPublic,
                h.Transcript, h.Statements, h.EvidenceNote, h.FinalStatement, h.AbsentNote, h.SignedAt
            }),
            services = c.ServiceRecords.OrderByDescending(s => s.ServedAt).Select(s => new
            {
                s.Id, s.DocType, s.Method, s.ServedAt, s.Receipt, s.Deadline, s.Note
            }),
            executions = c.Executions.OrderByDescending(x => x.Id).Select(x => new
            {
                x.Id, x.Status, x.Measures, x.FineAmount, x.FinePaid, x.SuspendedUntil,
                x.StartedAt, x.CompletedAt, x.Note, x.PublishedAt,
                objections = x.Objections.Select(o => new
                {
                    o.Id, o.MemberId, o.Reason, o.Status, o.Decision, o.CreatedAt, o.DecidedAt
                })
            }),
            participants = c.Participants.Select(p => new
            {
                p.Id, p.MemberId, p.Role, p.Name, p.Note
            }),
            appeals = c.Appeals.OrderByDescending(a => a.Id).Select(a => new
            {
                a.Id, a.Kind, a.Content, a.Grounds, a.Status, a.DecisionType, a.Decision,
                a.OriginalDecision, a.CreatedAt, a.FiledAt, a.Deadline, a.DecidedAt,
                reviewer = a.ReviewedByMemberId
            }),
            events = c.Events.OrderByDescending(e => e.Id).Take(100).Select(e => new
            {
                e.Id, e.Stage, e.Action, e.Detail, e.CreatedAt, actor = e.Actor?.DisplayName
            })
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create(JudicialCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("仅现任会员可提起司法案件。");
        if (request.Type == DisciplineType.Prosecution)
            await context.RequireProsecutorAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Summary))
            throw new DomainRuleException("请叙明事实与理由。");

        var subjectId = request.SubjectMemberId;
        if (subjectId is null && !string.IsNullOrWhiteSpace(request.SubjectHandle))
        {
            subjectId = await db.Members.Where(m => m.Handle == request.SubjectHandle && m.Status != MemberStatus.Deleted)
                .Select(m => (int?)m.Id).FirstOrDefaultAsync(ct)
                ?? throw new DomainRuleException("被诉人之会内称谓不存在。");
        }
        if (subjectId is null) throw new DomainRuleException("须指明被诉人。");
        var subject = await db.Members.FirstOrDefaultAsync(m => m.Id == subjectId && m.Status != MemberStatus.Deleted, ct)
                      ?? throw new DomainRuleException("被诉人不存在。");
        if (subject.Id == member.Id && request.Type != DisciplineType.SelfComplaint)
            throw new DomainRuleException("对自身之陈述应选择自诉。");
        if (await context.IsFounderAsync(subject.Id, ct) && !await context.IsBureauAsync(member.Id, ct))
            throw new DomainRuleException("会长、副会长依纲要享有豁免，不受一般司法程序；其责任依罢免与批评程序办理。");

        var year = DateTime.UtcNow.Year;
        var code = await sequence.NextAsync("J", year, ct);
        var level = JudicialRules.DetermineLevel(request.ProposedSanction, request.FineAmount,
            request.SuspensionDays, request.Confiscation);
        var c = new DisciplineCase
        {
            // SequenceService 已返回完整的「J-年份-流水号」，不可再次拼接前缀。
            Code = code,
            Type = request.Type,
            SubjectMemberId = subject.Id,
            ComplainantId = member.Id,
            ComplainantHandle = request.Anonymous ? "匿名" : member.Handle,
            IsAnonymousComplainant = request.Anonymous,
            Summary = request.Summary,
            Evidence = request.Evidence ?? "",
            Status = DisciplineStatus.Filed,
            ProcedureLevel = level,
            OffenseCode = request.OffenseCode ?? "",
            ProposedSanction = request.ProposedSanction,
            FineAmount = request.FineAmount,
            SuspensionDays = request.SuspensionDays,
            Confiscation = request.Confiscation,
            ProsecutorId = request.Type == DisciplineType.Prosecution ? member.Id : null,
            ProsecutionStatus = request.Type == DisciplineType.Prosecution
                ? ProsecutionStatus.Filed : ProsecutionStatus.None
        };
        db.DisciplineCases.Add(c);
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "立案", "提起", member.Id, $"{c.Code}（{request.Type}）", ct);
        if (!string.IsNullOrWhiteSpace(request.Evidence))
        {
            db.JudicialEvidence.Add(new JudicialEvidence
            {
                CaseId = c.Id, Type = EvidenceType.PartyStatement, Title = "立案时提交的证据说明",
                Source = "当事人陈述", Description = request.Evidence, CollectedById = member.Id
            });
        }
        await db.SaveChangesAsync(ct);
        await NotifyJudgesAsync(c, "新司法案件", $"{c.Code}：{request.Summary}", ct);
        await audit.WriteAsync(member.Id, "提起司法案件", "judicial", $"{c.Code}（{request.Type}）",
            ClientIp, ClientAgent, ct);
        return Ok(new { c.Id, c.Code, c.Status, c.ProcedureLevel });
    }

    /// <summary>初步审查与受理。确定程序级别、拟处处罚与审结期限。</summary>
    [HttpPost("{id:int}/accept")]
    public async Task<IActionResult> Accept(int id, JudicialAcceptRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status is not (DisciplineStatus.Filed or DisciplineStatus.PreliminaryReview))
            throw new DomainRuleException("仅已立案或初步审查中的案件可以受理。");

        var proposed = request.ProposedSanction == SanctionType.None ? c.ProposedSanction : request.ProposedSanction;
        var fine = request.FineAmount > 0 ? request.FineAmount : c.FineAmount;
        var days = request.SuspensionDays > 0 ? request.SuspensionDays : c.SuspensionDays;
        var confiscation = request.Confiscation || c.Confiscation;
        var level = request.ProcedureLevel ?? JudicialRules.DetermineLevel(proposed, fine, days, confiscation);
        var required = JudicialRules.DetermineLevel(proposed, fine, days, confiscation);
        if ((int)level < (int)required)
            throw new DomainRuleException("拟处处罚已达到更高程序级别，不得降级适用。");

        OffenseDefinition? offense = null;
        var offenseCode = request.OffenseCode ?? c.OffenseCode;
        if (!string.IsNullOrWhiteSpace(offenseCode))
        {
            offense = await db.OffenseDefinitions.FirstOrDefaultAsync(o => o.Code == offenseCode && o.IsActive, ct)
                      ?? throw new DomainRuleException("罪名代码不存在或已停用。");
            if (!JudicialRules.IsWithinOffense(offense, proposed, fine, days))
                throw new DomainRuleException("拟处处罚超出该罪名目录所定幅度。");
        }

        c.ProcedureLevel = level;
        c.OffenseCode = offenseCode;
        c.OffenseName = offense?.Name ?? c.OffenseName;
        c.ProposedSanction = proposed;
        c.FineAmount = fine;
        c.SuspensionDays = days;
        c.Confiscation = confiscation;
        c.ProcedureNote = request.Note ?? "";
        c.AcceptedAt = DateTime.UtcNow;
        c.Status = DisciplineStatus.Accepted;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "受理", "初步审查", actor.Id,
            $"程序级别：{level}；拟处：{proposed}；期限：{JudicialRules.TrialDeadline(level, c.AcceptedAt.Value):yyyy-MM-dd HH:mm}", ct);
        await audit.WriteAsync(actor.Id, "受理司法案件", "judicial", c.Code, ClientIp, ClientAgent, ct);
        return Ok(new { c.Status, c.ProcedureLevel, c.AcceptedAt });
    }

    /// <summary>组成审判小组；复杂程序另设会员裁决团。</summary>
    [HttpPost("{id:int}/panel")]
    public async Task<IActionResult> Panel(int id, JudicialPanelRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status is DisciplineStatus.Closed or DisciplineStatus.Pardoned or DisciplineStatus.Rejected)
            throw new DomainRuleException("案件已终结，不能组成审判组织。");
        if (c.TrialStartedAt is not null)
            throw new DomainRuleException("审判已开始，不能更换审判组织。");

        var judgeIds = (request.JudgeIds ?? []).Distinct().ToArray();
        int[] juryIds = [];
        if (!JudicialRules.IsPanelSizeValid(c.ProcedureLevel, judgeIds.Length))
            throw new DomainRuleException("审判小组人数与程序级别不符：简单程序一人或三人，一般程序一至三人，复杂程序三人。");
        if (c.ProcedureLevel == JudicialProcedureLevel.Complex)
        {
            juryIds = (request.JuryIds ?? []).Distinct().ToArray();
            if (!JudicialRules.IsJurySizeValid(juryIds.Length))
                throw new DomainRuleException("复杂程序须设五人或者七人会员裁决团。");
            if (judgeIds.Intersect(juryIds).Any())
                throw new DomainRuleException("审判小组成员与会员裁决团成员不得重合。");
        }

        // 注意：不要把 int[] 直接放进 EF 的 Contains，.NET 9 的编译器会优先绑定到
        // MemoryExtensions.Contains(ReadOnlySpan<int>, int)，EF Core 无法翻译该重载。
        // 先物化为 List<int>，让表达式树使用 List<int>.Contains，SQLite 与 MySQL 均可翻译。
        var orderedIds = judgeIds.Concat(juryIds).ToList();
        var members = await db.Members.Where(m => orderedIds.Contains(m.Id) && m.Status == MemberStatus.Active).ToListAsync(ct);
        if (members.Count != orderedIds.Count) throw new DomainRuleException("审判组织成员须为在册会员。");
        // 数据库返回顺序不保证与请求顺序一致，必须按“审判小组在前、裁决团在后”重排，
        // 否则复杂程序可能把审判员误标成裁决团成员，进而破坏表决门槛。
        var orderedMembers = orderedIds.Select(id => members.First(m => m.Id == id)).ToList();
        if (orderedMembers.Any(m => m.Id == c.SubjectMemberId || m.Id == c.ComplainantId || m.Id == c.InvestigatorId))
            throw new DomainRuleException("当事人、举报人与调查人不得参加审判组织。");

        db.JudicialPanelMembers.RemoveRange(c.Panel);
        var index = 0;
        foreach (var judge in orderedMembers)
        {
            db.JudicialPanelMembers.Add(new JudicialPanelMember
            {
                CaseId = c.Id, MemberId = judge.Id,
                Role = c.ProcedureLevel == JudicialProcedureLevel.Complex && index >= judgeIds.Length
                    ? "Jury" : (index == 0 ? "Presiding" : "Judge")
            });
            index++;
        }
        c.TrialPanelSize = judgeIds.Length;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "审判组织", "组成", actor.Id, string.Join("、", members.Select(m => m.DisplayName)), ct);
        return Ok(new { ok = true, panelSize = c.TrialPanelSize });
    }

    /// <summary>提起公诉并送达起诉书。起诉书应载明事实、证据清单、拟适用条文与申辩期限。</summary>
    [HttpPost("{id:int}/indict")]
    public async Task<IActionResult> Indict(int id, JudicialIndictRequest request, CancellationToken ct)
    {
        var actor = await context.RequireProsecutorAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        // 起诉书是受理后的独立阶段：不能从已立案状态直接跳过受理，也不能重复覆盖既有起诉书。
        if (c.Status != DisciplineStatus.Accepted)
            throw new DomainRuleException("仅已受理案件可以提起公诉。");
        if (c.SubjectMemberId == actor.Id || c.ComplainantId == actor.Id || c.InvestigatorId == actor.Id)
            throw new UnauthorizedAccessException("被诉人、举报人与调查人不得担任本案公诉人。");
        if (request.ProsecutorId is not null && request.ProsecutorId != actor.Id)
            throw new UnauthorizedAccessException("起诉书公诉人必须是当前登录的公诉人。");
        if (string.IsNullOrWhiteSpace(request.Charges))
            throw new DomainRuleException("起诉书须载明指控事实。");
        if (c.Panel.Count == 0)
            throw new DomainRuleException("须先组成审判组织。");

        c.ProsecutorId = request.ProsecutorId ?? actor.Id;
        c.ProsecutionStatus = ProsecutionStatus.Filed;
        c.ProsecutionDecision = request.Charges;
        c.ChargesJson = JsonSerializer.Serialize(new { charges = request.Charges });
        c.ProposedSanction = request.ProposedSanction;
        c.FineAmount = request.FineAmount;
        c.SuspensionDays = request.SuspensionDays;
        c.Confiscation = request.Confiscation;
        c.IndictedAt = DateTime.UtcNow;
        c.IndictmentServedAt = DateTime.UtcNow;
        c.Status = DisciplineStatus.Indicted;
        db.JudicialServiceRecords.Add(new JudicialServiceRecord
        {
            CaseId = c.Id, DocType = "起诉书", Method = "Platform", ServedAt = DateTime.UtcNow,
            Deadline = DateTime.UtcNow.AddDays(Math.Clamp(request.DefenseDays <= 0 ? 3 : request.DefenseDays, 1, 15)),
            Note = "起诉书公示并送达；受审会员自送达之日起享有陈述、申辩、质证与委托辩护之权。",
            ServedById = actor.Id
        });
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "公诉", "起诉书送达", actor.Id, request.Charges, ct);
        await notifier.SendAsync(c.SubjectMemberId, "起诉书已送达",
            $"{c.Code} 已提起公诉。您有权陈述、申辩、质证并委托一名会员辩护。", NotificationType.System,
            "judicial", c.Id, ct);
        return Ok(new { c.Status, c.IndictedAt });
    }

    [HttpPost("{id:int}/service")]
    public async Task<IActionResult> Service(int id, JudicialServiceRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status is DisciplineStatus.Closed or DisciplineStatus.Pardoned or DisciplineStatus.Rejected)
            throw new DomainRuleException("案件已终结，不能追加送达记录。");
        if (c.SubjectMemberId == actor.Id || c.ComplainantId == actor.Id || c.InvestigatorId == actor.Id)
            throw new UnauthorizedAccessException("案件当事人、举报人与调查人不得办理本案送达。");
        if (string.IsNullOrWhiteSpace(request.DocType)) throw new DomainRuleException("须载明送达文书种类。");
        var record = new JudicialServiceRecord
        {
            CaseId = c.Id, DocType = request.DocType, Method = request.Method,
            ServedAt = DateTime.UtcNow, Deadline = DateTime.UtcNow.AddDays(Math.Max(0, request.DeadlineDays)),
            Note = request.Note ?? "", ServedById = actor.Id
        };
        db.JudicialServiceRecords.Add(record);
        if (request.DocType.Contains("告知") || request.DocType.Contains("通知"))
            c.NoticeServedAt = record.ServedAt;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "送达", request.DocType, actor.Id, request.Note ?? "", ct);
        return Ok(new { record.Id, record.ServedAt, record.Deadline });
    }

    [HttpPost("{id:int}/evidence")]
    public async Task<IActionResult> AddEvidence(int id, EvidenceCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        var judicial = await context.IsJudicialAsync(member.Id, ct);
        if (!judicial && member.Id != c.SubjectMemberId && member.Id != c.ComplainantId)
            throw new UnauthorizedAccessException("仅当事人、举报人或司法人员可以提交证据。");
        if (c.Status is DisciplineStatus.Closed or DisciplineStatus.Pardoned or DisciplineStatus.Rejected or DisciplineStatus.Executing)
            throw new DomainRuleException("当前案件阶段不能再提交证据。");
        // 判决后仅再审卷宗可补充证据；执行、上诉与结案阶段不得悄然改写原审事实基础。
        if (c.JudgmentAt is not null && c.Status != DisciplineStatus.Retrial)
            throw new DomainRuleException("判决已经作成；如发现新证据，请先依再审程序启动后再提交。");
        if (c.Panel.Any(p => p.MemberId == member.Id && p.IsRecused))
            throw new UnauthorizedAccessException("已回避的审判人员不得接收或补充本案证据。");
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("须载明证据名称。");

        var no = request.ExhibitNo;
        if (string.IsNullOrWhiteSpace(no))
        {
            var count = await db.JudicialEvidence.CountAsync(e => e.CaseId == c.Id, ct);
            no = $"E-{count + 1:000}";
        }
        var evidence = new JudicialEvidence
        {
            CaseId = c.Id, ExhibitNo = no, Type = request.Type, Title = request.Title,
            Source = request.Source ?? "", Description = request.Description ?? "",
            FilePath = request.FilePath ?? "", Hash = request.Hash ?? "", IsSealed = request.IsSealed,
            CollectedById = member.Id, CollectedAt = DateTime.UtcNow,
            Admissibility = EvidenceAdmissibility.Pending
        };
        db.JudicialEvidence.Add(evidence);
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "证据", "提交", member.Id, $"{no} {request.Title}", ct);
        return Ok(new { evidence.Id, evidence.ExhibitNo });
    }

    [HttpPost("{id:int}/evidence/{evidenceId:int}/examine")]
    public async Task<IActionResult> ExamineEvidence(int id, int evidenceId, EvidenceExamineRequest request,
        CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status is DisciplineStatus.Closed or DisciplineStatus.Pardoned or DisciplineStatus.Rejected or DisciplineStatus.Executing)
            throw new DomainRuleException("当前案件阶段不能修改证据采信状态。");
        if (c.JudgmentAt is not null && c.Status != DisciplineStatus.Retrial)
            throw new DomainRuleException("判决已经作成；原审证据不得再修改。");
        if (c.SubjectMemberId == actor.Id || c.ComplainantId == actor.Id || c.InvestigatorId == actor.Id ||
            c.Panel.Any(p => p.MemberId == actor.Id && p.IsRecused))
            throw new UnauthorizedAccessException("案件当事人、举报人、调查人或已回避人员不得质证本案证据。");
        var evidence = c.EvidenceItems.FirstOrDefault(e => e.Id == evidenceId)
                       ?? throw new KeyNotFoundException("证据不存在。");
        if (c.Status == DisciplineStatus.Retrial)
        {
            var retrialStartedAt = LatestRetrialStart(c)
                                   ?? throw new DomainRuleException("再审卷宗尚未登记，不能修改证据。");
            if (WasInLatestRetrialSnapshot(c, "evidence", evidence.Id) || evidence.CollectedAt < retrialStartedAt)
                throw new DomainRuleException("原审证据已经封存；再审如有新证据，请另行提交后质证。");
        }
        evidence.Admissibility = request.Admissibility;
        evidence.ExaminationNote = request.Note ?? "";
        evidence.ExaminedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await LogAsync(id, "证据", "质证", actor.Id, $"{evidence.ExhibitNo}：{request.Admissibility}", ct);
        return Ok(new { evidence.Admissibility, evidence.ExaminedAt });
    }

    [HttpPost("{id:int}/hearing")]
    public async Task<IActionResult> ScheduleHearing(int id, JudicialHearingRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status is DisciplineStatus.Closed or DisciplineStatus.Pardoned or DisciplineStatus.Rejected or DisciplineStatus.Decided or DisciplineStatus.NoViolation or DisciplineStatus.Appealed or DisciplineStatus.Executing)
            throw new DomainRuleException("案件已终结，不能安排听证。");
        if (c.SubjectMemberId == actor.Id || c.ComplainantId == actor.Id || c.InvestigatorId == actor.Id)
            throw new UnauthorizedAccessException("案件当事人、举报人与调查人不得主持本案听证。");
        if (c.JudgmentAt is not null)
            throw new DomainRuleException("判决已经作成，不能追加原审听证。");
        if (request.HearingAt <= DateTime.UtcNow)
            throw new DomainRuleException("听证时间应晚于当前时间。");

        var hearing = new JudicialHearing
        {
            CaseId = c.Id, ScheduledAt = request.HearingAt,
            // 涉及匿名举报时强制闭门；前端默认也是闭门，公开必须是有意识的例外。
            IsPublic = request.IsPublic && !c.IsAnonymousComplainant,
            Participants = request.Participants ?? "", PresidedById = actor.Id
        };
        db.JudicialHearings.Add(hearing);
        c.HearingAt = request.HearingAt;
        if (c.Status is DisciplineStatus.Filed or DisciplineStatus.PreliminaryReview or DisciplineStatus.Accepted)
            c.Status = DisciplineStatus.Hearing;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "听证", "排期", actor.Id, $"{request.HearingAt:yyyy-MM-dd HH:mm}", ct);
        await notifier.SendAsync(c.SubjectMemberId, "听证通知",
            $"{c.Code} 定于 {request.HearingAt:yyyy-MM-dd HH:mm} 听证。您可亲自参加并委托一名会员代理。",
            NotificationType.System, "judicial", c.Id, ct);
        return Ok(new { hearing.Id, hearing.ScheduledAt });
    }

    [HttpPost("hearings/{hearingId:int}/record")]
    public async Task<IActionResult> RecordHearing(int hearingId, HearingRecordRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var hearing = await db.JudicialHearings
                          .FirstOrDefaultAsync(h => h.Id == hearingId, ct)
                      ?? throw new KeyNotFoundException("听证不存在。");
        // 必须从完整案卷加载 Events；仅 Include(h => h.Case) 会漏掉再审启动事件，导致新再审听证也被误判为未登记。
        var hearingCase = await LoadCaseAsync(hearing.CaseId, ct);
        hearing = hearingCase.Hearings.FirstOrDefault(h => h.Id == hearingId)
                  ?? throw new KeyNotFoundException("听证不属于该案件。");
        if (hearingCase.Status is DisciplineStatus.Closed or DisciplineStatus.Pardoned or DisciplineStatus.Rejected or DisciplineStatus.Decided or DisciplineStatus.NoViolation or DisciplineStatus.Appealed or DisciplineStatus.Executing)
            throw new DomainRuleException("当前案件阶段不能补录听证笔录。");
        if (hearingCase.SubjectMemberId == actor.Id || hearingCase.ComplainantId == actor.Id || hearingCase.InvestigatorId == actor.Id)
            throw new UnauthorizedAccessException("案件当事人、举报人与调查人不得主持本案听证。");
        if (hearingCase.Status == DisciplineStatus.Retrial)
        {
            var retrialStartedAt = LatestRetrialStart(hearingCase)
                                   ?? throw new DomainRuleException("再审卷宗尚未登记，不能补录听证。");
            if (WasInLatestRetrialSnapshot(hearingCase, "hearings", hearing.Id) || hearing.ScheduledAt < retrialStartedAt)
                throw new DomainRuleException("原审听证笔录已经封存；再审请新建听证记录。");
        }
        if (hearing.SignedAt is not null)
            throw new DomainRuleException("听证笔录已经签署，不能覆盖；如需更正请另行留痕。");
        if (request.PresidedById is not null && request.PresidedById != actor.Id)
            throw new UnauthorizedAccessException("听证主持人必须是当前登录人员。");
        hearing.HeldAt = request.HeldAt ?? DateTime.UtcNow;
        // 不接受客户端代填主持人，避免伪造签署人；匿名举报案件不得公开笔录。
        hearing.PresidedById = actor.Id;
        hearing.Participants = request.Participants ?? hearing.Participants;
        hearing.IsPublic = request.IsPublic && !hearingCase.IsAnonymousComplainant;
        hearing.Transcript = request.Transcript ?? "";
        hearing.Statements = request.Statements ?? "";
        hearing.EvidenceNote = request.EvidenceNote ?? "";
        hearing.FinalStatement = request.FinalStatement ?? "";
        hearing.AbsentNote = request.AbsentNote ?? "";
        hearing.SignedById = actor.Id;
        hearing.SignedAt = DateTime.UtcNow;
        hearingCase.HearingAt = hearing.ScheduledAt;
        await db.SaveChangesAsync(ct);
        await LogAsync(hearing.CaseId, "听证", "笔录", actor.Id, $"听证 {hearing.Id}", ct);
        return Ok(new { hearing.Id, hearing.HeldAt });
    }

    /// <summary>审判并作成审判书。审判组织按一人独任、二人全票、三人三分之二表决。</summary>
    [HttpPost("{id:int}/trial")]
    public async Task<IActionResult> Trial(int id, JudicialTrialRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        var isRetrial = c.Status == DisciplineStatus.Retrial;
        var retrialAppeal = isRetrial
            ? c.Appeals.Where(a => a.Kind == AppealKind.Retrial && a.Status == AppealStatus.Pending)
                .OrderByDescending(a => a.Id).FirstOrDefault()
            : null;
        if (c.JudgmentAt is not null && !isRetrial)
            throw new DomainRuleException("本案已经作成审判书，不得重复审判。");
        if (isRetrial && retrialAppeal is null)
            throw new DomainRuleException("再审尚未依法启动，不能直接重作审判书。");
        if (c.Status is not (DisciplineStatus.Indicted or DisciplineStatus.Hearing or DisciplineStatus.Trial or DisciplineStatus.Retrial))
            throw new DomainRuleException("须先完成受理、起诉书送达后，方可进入审判阶段。");
        if (c.IndictmentServedAt is null)
            throw new DomainRuleException("起诉书尚未送达，不能开始审判。");
        if (c.EvidenceItems.Any(e => e.Admissibility == EvidenceAdmissibility.Pending))
            throw new DomainRuleException("仍有证据未完成质证，不能开始审判。");
        if (c.Panel.Count == 0) throw new DomainRuleException("须先组成审判组织。");
        if (c.Panel.Any(p => p.IsRecused))
            throw new DomainRuleException("审判组织成员已回避，须重新组成审判组织。");
        if (c.ProcedureLevel == JudicialProcedureLevel.Complex && c.Panel.Count(p => p.Role == "Jury") is not (5 or 7))
            throw new DomainRuleException("复杂程序须有五人或者七人会员裁决团。");
        if (c.SubjectMemberId == actor.Id || c.ComplainantId == actor.Id || c.InvestigatorId == actor.Id)
            throw new UnauthorizedAccessException("当事人、举报人与调查人不得审判本案。");
        if (c.Panel.All(p => p.MemberId != actor.Id || p.Role == "Jury"))
            throw new UnauthorizedAccessException("仅本案审判长或者审判员可以宣判并作成审判书，裁决团成员只参与表决。");
        if (string.IsNullOrWhiteSpace(request.JudgmentSummary) || string.IsNullOrWhiteSpace(request.Decision))
            throw new DomainRuleException("审判书须载明事实认定与决定。");
        if ((request.SanctionType is SanctionType.Expulsion or SanctionType.Confiscation || request.Confiscation)
            && c.ProcedureLevel != JudicialProcedureLevel.Complex)
            throw new DomainRuleException("开除或者没收个人所得须适用复杂程序。");

        var judgeCount = c.Panel.Count(p => p.Role is "Presiding" or "Judge");
        var juryCount = c.Panel.Count(p => p.Role == "Jury");
        var votes = request.Votes ?? [];
        if (votes.Length > 0)
        {
            foreach (var vote in votes)
            {
                var panel = c.Panel.FirstOrDefault(p => p.MemberId == vote.MemberId)
                            ?? throw new DomainRuleException("表决人不在本案审判组织中。");
                panel.Vote = vote.Vote;
                panel.Opinion = vote.Opinion ?? "";
            }
        }
        var judgeGuilty = c.Panel.Count(p => p.Role is "Presiding" or "Judge" && p.Vote == "Guilty");
        var judgeNotGuilty = c.Panel.Count(p => p.Role is "Presiding" or "Judge" && p.Vote == "NotGuilty");
        var juryGuilty = c.Panel.Count(p => p.Role == "Jury" && p.Vote == "Guilty");
        var juryNotGuilty = c.Panel.Count(p => p.Role == "Jury" && p.Vote == "NotGuilty");
        if (judgeCount > 1 && judgeGuilty + judgeNotGuilty < judgeCount)
            throw new DomainRuleException("审判小组成员均须表决。");
        if (juryCount > 0 && juryGuilty + juryNotGuilty < juryCount)
            throw new DomainRuleException("会员裁决团成员均须表决。");
        // 复杂程序实行双层表决：审判小组按三人三分之二通过，会员裁决团按过半数通过；
        // 两层都通过才认定违规。简单、一般程序没有裁决团，第二层自动视为通过。
        var judgePassed = JudicialRules.PanelPassed(judgeCount, judgeGuilty);
        var juryPassed = juryCount == 0 || juryGuilty * 2 > juryCount;
        var passed = judgePassed && juryPassed && c.EvidenceItems.Any(e => e.Admissibility == EvidenceAdmissibility.Admitted);
        var finalSanction = passed ? request.SanctionType : SanctionType.None;
        var finalDecision = passed ? request.Decision : "证据不足、未完成质证或者表决未达法定多数，认定无违规。";

        c.TrialStartedAt = request.StartedAt ?? DateTime.UtcNow;
        c.JudgmentAt = DateTime.UtcNow;
        c.JudgmentNo = string.IsNullOrWhiteSpace(request.JudgmentNo)
            ? $"S-{DateTime.UtcNow.Year}-{c.Id:0000}" : request.JudgmentNo;
        c.JudgmentSummary = request.JudgmentSummary;
        c.JudgmentReasoning = request.JudgmentReasoning ?? "";
        c.Decision = finalDecision;
        c.DecisionBasis = request.JudgmentReasoning ?? "";
        c.SanctionType = finalSanction;
        c.FineAmount = passed ? request.FineAmount : 0;
        c.SuspensionDays = passed ? request.SuspensionDays : 0;
        c.Confiscation = passed && request.Confiscation;
        c.UnwelcomeMonths = passed ? request.UnwelcomeMonths : 0;
        c.GuaranteeRequired = passed && request.GuaranteeRequired;
        c.Status = passed ? DisciplineStatus.Decided : DisciplineStatus.NoViolation;
        c.DecidedAt = DateTime.UtcNow;
        if (isRetrial)
        {
            retrialAppeal!.Status = AppealStatus.Accepted;
            retrialAppeal.DecisionType = passed ? AppealDecisionType.Modify : AppealDecisionType.NoViolation;
            retrialAppeal.Decision = "再审审判书已作成";
            retrialAppeal.ReviewedByMemberId = actor.Id;
            retrialAppeal.DecidedAt = c.DecidedAt;
            c.IsPublished = false;
            c.PublicSummary = "";
            c.JudgmentPublishedAt = null;
            c.AppealDeadline = null;
            c.AppealWaived = false;
            c.EffectiveAt = null;
        }
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "审判", "审判书", actor.Id,
            $"{c.JudgmentNo}；审判小组 {judgeGuilty}/{judgeCount}，裁决团 {juryGuilty}/{juryCount}；结论 {finalSanction}", ct);
        await notifier.SendAsync(c.SubjectMemberId, "审判书已作成",
            $"{c.Code} 已作成审判书。上诉期内未明确拒绝上诉者，视为提起上诉。", NotificationType.System,
            "judicial", c.Id, ct);
        return Ok(new { c.Status, c.JudgmentNo, c.SanctionType, judgeGuilty, judgeCount, juryGuilty, juryCount });
    }

    [HttpPost("{id:int}/publish")]
    public async Task<IActionResult> Publish(int id, JudicialPublishRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.JudgmentAt is null) throw new DomainRuleException("尚未作成审判书。");
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.NoViolation))
            throw new DomainRuleException("仅已作成且未进入后续程序的审判书可以公示。");
        if (c.IsPublished)
            throw new DomainRuleException("审判书已经公示，不能重复覆盖公示版本。");
        c.IsPublished = true;
        c.JudgmentPublishedAt = DateTime.UtcNow;
        c.AppealDeadline = JudicialRules.AppealDeadline(c.JudgmentPublishedAt.Value);
        c.PublicSummary = request.PublicSummary ?? c.JudgmentSummary;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "审判", "公示", actor.Id, c.PublicSummary, ct);
        return Ok(new { c.JudgmentPublishedAt, c.AppealDeadline });
    }

    [HttpPost("{id:int}/waive-appeal")]
    public async Task<IActionResult> WaiveAppeal(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.SubjectMemberId != member.Id) throw new UnauthorizedAccessException("仅受审会员可拒绝上诉。");
        if (c.JudgmentPublishedAt is null) throw new DomainRuleException("审判书尚未公示。");
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.NoViolation))
            throw new DomainRuleException("当前状态不能拒绝上诉。");
        if (c.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("已有待处理之上诉或者申诉。");
        if (DateTime.UtcNow > c.JudgmentPublishedAt.Value.AddHours(24))
            throw new DomainRuleException("上诉期已届满，系统将依法视为上诉，不能再拒绝上诉。");
        c.AppealWaived = true;
        c.EffectiveAt = DateTime.UtcNow;
        c.Status = DisciplineStatus.Decided;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "上诉", "拒绝上诉", member.Id, "审判书生效", ct);
        return Ok(new { c.EffectiveAt });
    }

    [HttpPost("{id:int}/appeal")]
    public async Task<IActionResult> Appeal(int id, JudicialAppealRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.SubjectMemberId != member.Id) throw new UnauthorizedAccessException("仅受审会员可提起上诉。");
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.NoViolation))
            throw new DomainRuleException("当前状态不能上诉。");
        if (c.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("已有待处理之上诉或者申诉。");
        if (c.AppealWaived) throw new DomainRuleException("已明确拒绝上诉，不得再提起上诉。");
        if (c.JudgmentPublishedAt is not null && !c.AppealWaived &&
            DateTime.UtcNow > c.JudgmentPublishedAt.Value.AddHours(24) &&
            c.EffectiveAt is null)
            throw new DomainRuleException("上诉期已届满。");
        var appeal = new Appeal
        {
            CaseId = c.Id, MemberId = member.Id, Kind = AppealKind.Appeal,
            Content = request.Content, Grounds = request.Grounds ?? request.Content,
            OriginalDecision = c.Decision, Status = AppealStatus.Pending,
            FiledAt = DateTime.UtcNow, Deadline = DateTime.UtcNow.AddDays(15)
        };
        db.Appeals.Add(appeal);
        c.Status = DisciplineStatus.Appealed;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "上诉", "提起", member.Id, request.Grounds ?? request.Content, ct);
        return Ok(new { appeal.Id, appeal.Status });
    }

    [HttpPost("appeals/{appealId:int}/review")]
    public async Task<IActionResult> ReviewAppeal(int appealId, JudicialReviewRequest request, CancellationToken ct)
    {
        var actor = await context.RequireBureauAsync(ct);
        var appeal = await db.Appeals.Include(a => a.Case).FirstOrDefaultAsync(a => a.Id == appealId, ct)
                     ?? throw new KeyNotFoundException("上诉或者申诉不存在。");
        if (appeal.Status != AppealStatus.Pending)
            throw new DomainRuleException("该上诉或者申诉已处理。");
        if (string.IsNullOrWhiteSpace(request.Decision)) throw new DomainRuleException("须载明裁决理由。");
        if (appeal.Case is null) throw new KeyNotFoundException("案件不存在。");
        var c = appeal.Case;
        if (c.SubjectMemberId == actor.Id || c.ComplainantId == actor.Id || c.InvestigatorId == actor.Id ||
            c.ProsecutorId == actor.Id || c.Panel.Any(p => p.MemberId == actor.Id))
            throw new UnauthorizedAccessException("原案当事人、调查人、公诉人或审判组织成员不得复核本案。");

        appeal.Status = request.DecisionType is AppealDecisionType.Uphold or AppealDecisionType.Modify
            ? AppealStatus.Accepted : AppealStatus.Rejected;
        appeal.DecisionType = request.DecisionType;
        appeal.Decision = request.Decision;
        appeal.ReviewedByMemberId = actor.Id;
        appeal.DecidedAt = DateTime.UtcNow;

        switch (request.DecisionType)
        {
            case AppealDecisionType.Uphold:
                c.Status = DisciplineStatus.Decided;
                c.EffectiveAt = DateTime.UtcNow;
                break;
            case AppealDecisionType.Revoke:
            case AppealDecisionType.NoViolation:
                c.Status = DisciplineStatus.Closed;
                c.SanctionType = SanctionType.None;
                c.Decision = request.Decision;
                c.ClosedAt = DateTime.UtcNow;
                await RestoreMemberAsync(c, ct);
                break;
            case AppealDecisionType.Modify:
                c.Status = DisciplineStatus.Decided;
                c.Decision = request.Decision;
                c.EffectiveAt = DateTime.UtcNow;
                break;
            case AppealDecisionType.Remand:
                c.Status = DisciplineStatus.Trial;
                c.TrialStartedAt = null;
                c.JudgmentAt = null;
                c.JudgmentPublishedAt = null;
                c.AppealDeadline = null;
                c.EffectiveAt = null;
                break;
            default:
                throw new DomainRuleException("未知的裁决类型。");
        }
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "上诉/再审", request.DecisionType.ToString(), actor.Id, request.Decision, ct);
        await notifier.SendAsync(appeal.MemberId, "上诉裁决",
            $"{c.Code} 裁决：{request.DecisionType}。{request.Decision}", NotificationType.System,
            "judicial", c.Id, ct);
        return Ok(new { appeal.Status, appeal.DecisionType });
    }

    [HttpPost("{id:int}/retrial")]
    public async Task<IActionResult> Retrial(int id, JudicialRetrialRequest request, CancellationToken ct)
    {
        var actor = await context.RequireBureauAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (string.IsNullOrWhiteSpace(request.Grounds)) throw new DomainRuleException("须载明再审事由。");
        if (c.JudgmentAt is null)
            throw new DomainRuleException("尚无生效审判书，不能启动再审。");
        if (c.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("已有待处理的上诉或再审，不得重复启动。");
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.NoViolation or DisciplineStatus.Appealed))
            throw new DomainRuleException("仅已作成且尚未进入执行或结案的审判可以启动再审。");
        if (c.Executions.Any(x => x.Status is ExecutionStatus.Pending or ExecutionStatus.Serving or ExecutionStatus.Objected))
            throw new DomainRuleException("执行程序进行中，不能启动再审；应先依法处理执行异议。");

        var snapshotAt = DateTime.UtcNow;
        var originalSnapshot = JsonSerializer.Serialize(new
        {
            c.Status, c.JudgmentNo, c.JudgmentSummary, c.JudgmentReasoning, c.Decision, c.DecisionBasis,
            c.SanctionType, c.FineAmount, c.SuspensionDays, c.Confiscation, c.UnwelcomeMonths,
            c.GuaranteeRequired, c.TrialStartedAt, c.JudgmentAt, c.DecidedAt, c.IsPublished,
            c.PublicSummary, c.JudgmentPublishedAt, c.AppealDeadline, c.AppealWaived, c.EffectiveAt,
            panel = c.Panel.Select(p => new { p.Id, p.MemberId, p.Role, p.Vote, p.Opinion, p.IsRecused }),
            evidence = c.EvidenceItems.Select(e => new
            {
                e.Id, e.ExhibitNo, e.Type, e.Title, e.Source, e.Description, e.FilePath, e.Hash,
                e.CollectedById, e.CollectedAt, e.Admissibility, e.ExaminationNote, e.ExaminedAt, e.IsSealed
            }),
            hearings = c.Hearings.Select(h => new
            {
                h.Id, h.ScheduledAt, h.HeldAt, h.PresidedById, h.Participants, h.IsPublic,
                h.Transcript, h.Statements, h.EvidenceNote, h.FinalStatement, h.AbsentNote,
                h.SignedById, h.SignedAt
            })
        });
        db.JudicialEvents.Add(new JudicialEvent
        {
            CaseId = c.Id, Stage = "再审", Action = "原审记录快照", ActorId = actor.Id,
            Detail = originalSnapshot, CreatedAt = snapshotAt
        });
        db.Appeals.Add(new Appeal
        {
            CaseId = c.Id, MemberId = c.SubjectMemberId, Kind = AppealKind.Retrial,
            Content = request.Grounds, Grounds = request.Grounds, OriginalDecision = c.Decision,
            Status = AppealStatus.Pending, FiledAt = snapshotAt, Deadline = snapshotAt.AddDays(15)
        });
        // 清空当前审判版本，避免再审期间继续暴露或沿用旧判决的生效/公示状态；原审内容已在上方快照中封存。
        c.TrialStartedAt = null;
        c.JudgmentAt = null;
        c.DecidedAt = null;
        c.JudgmentNo = "";
        c.JudgmentSummary = "";
        c.JudgmentReasoning = "";
        c.Decision = "";
        c.DecisionBasis = "";
        c.SanctionType = SanctionType.None;
        c.FineAmount = 0;
        c.SuspensionDays = 0;
        c.Confiscation = false;
        c.UnwelcomeMonths = 0;
        c.GuaranteeRequired = false;
        c.IsPublished = false;
        c.PublicSummary = "";
        c.JudgmentPublishedAt = null;
        c.AppealDeadline = null;
        c.AppealWaived = false;
        c.EffectiveAt = null;
        c.ExecutionStartedAt = null;
        c.ExecutionCompletedAt = null;
        c.ClosedAt = null;
        foreach (var panel in c.Panel)
        {
            // 原审表决已在快照封存；新审不得沿用旧票。
            panel.Vote = "";
            panel.Opinion = "";
        }
        c.Status = DisciplineStatus.Retrial;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "再审", "启动", actor.Id, request.Grounds, ct);
        return Ok(new { c.Status });
    }

    [HttpPost("{id:int}/execute")]
    public async Task<IActionResult> Execute(int id, JudicialExecuteRequest request, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.SanctionType == SanctionType.None || c.Status == DisciplineStatus.NoViolation)
            throw new DomainRuleException("无处罚内容，无需执行。");
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.Executing))
            throw new DomainRuleException("仅已决且生效之案件可以执行。");
        if (c.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("上诉或者申诉未决，不得执行。");
        if (c.EffectiveAt is null && !c.AppealWaived &&
            (c.AppealDeadline is null || c.AppealDeadline > DateTime.UtcNow))
            throw new DomainRuleException("上诉期未满且未放弃上诉，不得执行。");

        var execution = c.Executions.FirstOrDefault(x => x.Status is ExecutionStatus.Pending or ExecutionStatus.Serving);
        if (execution is null)
        {
            execution = new JudicialExecution { CaseId = c.Id, CreatedById = actor.Id };
            db.JudicialExecutions.Add(execution);
        }
        execution.Status = ExecutionStatus.Serving;
        execution.Measures = request.Measures;
        execution.FineAmount = request.FineAmount > 0 ? request.FineAmount : c.FineAmount;
        execution.FinePaid = request.FinePaid;
        execution.SuspendedUntil = request.SuspendedUntil;
        execution.Note = request.Note ?? "";
        execution.StartedAt = DateTime.UtcNow;
        c.Status = DisciplineStatus.Executing;
        c.ExecutionStartedAt = DateTime.UtcNow;
        c.EffectiveAt ??= DateTime.UtcNow;

        var subject = await db.Members.FirstAsync(m => m.Id == c.SubjectMemberId, ct);
        switch (c.SanctionType)
        {
            case SanctionType.Suspension:
            case SanctionType.ExpulsionSuspended:
                subject.Status = MemberStatus.Suspended;
                break;
            case SanctionType.Expulsion:
                subject.Status = MemberStatus.Banned;
                await OpenExpulsionVoteAsync(c, actor.Id, ct);
                break;
        }
        if (c.UnwelcomeMonths > 0)
        {
            db.UnwelcomeListEntries.Add(new UnwelcomeListEntry
            {
                MemberId = c.SubjectMemberId, CaseId = c.Id, Reason = c.Decision,
                StartAt = DateTime.UtcNow, EndAt = DateTime.UtcNow.AddMonths(Math.Clamp(c.UnwelcomeMonths, 1, 60))
            });
        }
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "执行", "启动", actor.Id, request.Measures, ct);
        await notifier.SendAsync(c.SubjectMemberId, "执行通知",
            $"{c.Code} 已进入执行程序：{request.Measures}", NotificationType.System, "judicial", c.Id, ct);
        return Ok(new { execution.Id, execution.Status });
    }

    [HttpPost("executions/{executionId:int}/complete")]
    public async Task<IActionResult> CompleteExecution(int executionId, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var execution = await db.JudicialExecutions.Include(x => x.Case).FirstOrDefaultAsync(x => x.Id == executionId, ct)
                        ?? throw new KeyNotFoundException("执行记录不存在。");
        if (execution.Status is ExecutionStatus.Completed or ExecutionStatus.Corrected)
            throw new DomainRuleException("执行已终结。");
        var c = execution.Case ?? throw new KeyNotFoundException("案件不存在。");
        if (c.SanctionType == SanctionType.Expulsion &&
            await db.Proposals.AnyAsync(p => p.Type == ProposalType.Sanction &&
                                             p.TargetMemberId == c.SubjectMemberId &&
                                             p.Status == ProposalStatus.Voting, ct))
            throw new DomainRuleException("除名表决尚未结束，不能终结执行。");

        execution.Status = ExecutionStatus.Completed;
        execution.CompletedAt = DateTime.UtcNow;
        c.ExecutionCompletedAt = execution.CompletedAt;
        c.Status = DisciplineStatus.Closed;
        c.ClosedAt = DateTime.UtcNow;
        if (c.SanctionType is SanctionType.Suspension or SanctionType.ExpulsionSuspended)
            await RestoreMemberAsync(c, ct);
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "执行", "终结", actor.Id, execution.Measures, ct);
        return Ok(new { executionStatus = execution.Status, caseStatus = c.Status });
    }

    [HttpPost("executions/{executionId:int}/objections")]
    public async Task<IActionResult> Objection(int executionId, JudicialObjectionRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var execution = await db.JudicialExecutions.Include(x => x.Case).FirstOrDefaultAsync(x => x.Id == executionId, ct)
                        ?? throw new KeyNotFoundException("执行记录不存在。");
        var c = execution.Case ?? throw new KeyNotFoundException("案件不存在。");
        if (member.Id != c.SubjectMemberId && member.Id != c.ComplainantId)
            throw new UnauthorizedAccessException("仅当事人或者利害关系人可以提出执行异议。");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainRuleException("须载明异议理由。");
        var objection = new ExecutionObjection
        {
            ExecutionId = executionId, MemberId = member.Id, Reason = request.Reason
        };
        db.ExecutionObjections.Add(objection);
        execution.Status = ExecutionStatus.Objected;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "执行", "异议", member.Id, request.Reason, ct);
        return Ok(new { objection.Id });
    }

    [HttpPost("objections/{objectionId:int}/decide")]
    public async Task<IActionResult> DecideObjection(int objectionId, JudicialObjectionDecisionRequest request,
        CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var objection = await db.ExecutionObjections.Include(o => o.Execution).ThenInclude(x => x!.Case)
                            .FirstOrDefaultAsync(o => o.Id == objectionId, ct)
                        ?? throw new KeyNotFoundException("执行异议不存在。");
        if (objection.Status != "Pending") throw new DomainRuleException("异议已处理。");
        if (string.IsNullOrWhiteSpace(request.Decision)) throw new DomainRuleException("须载明异议裁决。");
        objection.Status = request.Sustained ? "Sustained" : "Dismissed";
        objection.Decision = request.Decision;
        objection.DecidedById = actor.Id;
        objection.DecidedAt = DateTime.UtcNow;
        var execution = objection.Execution;
        if (execution?.Case is not null && (execution.Case.SubjectMemberId == actor.Id ||
            execution.Case.ComplainantId == actor.Id || execution.Case.InvestigatorId == actor.Id))
            throw new UnauthorizedAccessException("案件当事人、举报人与调查人不得裁决执行异议。");
        if (execution is not null)
        {
            execution.Status = request.Sustained ? ExecutionStatus.Corrected : ExecutionStatus.Serving;
            if (request.Sustained && execution.Case is not null)
            {
                execution.CompletedAt = DateTime.UtcNow;
                execution.Case.Status = DisciplineStatus.Closed;
                execution.Case.ExecutionCompletedAt = execution.CompletedAt;
                execution.Case.ClosedAt = DateTime.UtcNow;
                await RestoreMemberAsync(execution.Case, ct);
            }
        }
        await db.SaveChangesAsync(ct);
        if (execution?.Case is not null)
            await LogAsync(execution.CaseId, "执行", "异议裁决", actor.Id,
                $"{objection.Status}：{request.Decision}", ct);
        return Ok(new { objection.Status });
    }

    [HttpPost("{id:int}/pardon")]
    public async Task<IActionResult> Pardon(int id, JudicialPardonRequest request, CancellationToken ct)
    {
        var actor = await context.RequireBureauAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.Executing) || c.SanctionType == SanctionType.None)
            throw new DomainRuleException("仅有处罚内容且已经作成决定的案件可以赦免。");
        if (c.SubjectMemberId == actor.Id)
            throw new DomainRuleException("不得赦免自身案件。");
        if (c.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("上诉或者申诉未决，不得赦免。");
        if (await context.IsFounderAsync(c.SubjectMemberId, ct))
            throw new DomainRuleException("赦免不适用于会长与副会长。");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainRuleException("须载明赦免理由。");
        var pardon = new PardonOrder
        {
            Code = $"PA-{DateTime.UtcNow.Year}-{c.Id:0000}", Type = request.Type,
            TargetMemberId = c.SubjectMemberId, Scope = request.Scope ?? c.OffenseName,
            Reason = request.Reason, EffectiveAt = DateTime.UtcNow,
            OrderText = request.OrderText ?? request.Reason, CaseId = c.Id, CreatedById = actor.Id
        };
        db.PardonOrders.Add(pardon);
        await db.SaveChangesAsync(ct);
        c.PardonId = pardon.Id;
        c.Status = DisciplineStatus.Pardoned;
        c.SanctionType = SanctionType.None;
        await RestoreMemberAsync(c, ct);
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "赦免", request.Type.ToString(), actor.Id, request.Reason, ct);
        await notifier.SendAsync(c.SubjectMemberId, "赦免令",
            $"{pardon.Code}：{request.Reason}", NotificationType.System, "judicial", c.Id, ct);
        return Ok(new { pardon.Id, pardon.Code });
    }

    [HttpPost("{id:int}/close")]
    public async Task<IActionResult> Close(int id, CancellationToken ct)
    {
        var actor = await context.RequireJudicialAsync(ct);
        var c = await LoadCaseAsync(id, ct);
        if (c.Status == DisciplineStatus.Closed) throw new DomainRuleException("案件已结案。");
        if (c.Status is not (DisciplineStatus.Decided or DisciplineStatus.NoViolation or DisciplineStatus.Pardoned))
            throw new DomainRuleException("仅已决、无违规或者已赦免之案件可以结案。");
        if (c.Appeals.Any(a => a.Status == AppealStatus.Pending))
            throw new DomainRuleException("上诉或者申诉未决，不得结案。");
        if (c.SanctionType != SanctionType.None && c.Status is not (DisciplineStatus.Closed or DisciplineStatus.NoViolation))
            throw new DomainRuleException("有处罚内容之案件须完成执行或者赦免后方可结案。");
        c.Status = DisciplineStatus.Closed;
        c.ClosedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await LogAsync(c.Id, "结案", "终结", actor.Id, "", ct);
        return Ok(new { c.Status });
    }

    // ── 内部工具 ──────────────────────────────────────────────

    private static DateTime? LatestRetrialStart(DisciplineCase c) =>
        c.Events.Where(e => e.Stage == "再审" && e.Action == "启动")
            .OrderByDescending(e => e.CreatedAt)
            .Select(e => (DateTime?)e.CreatedAt)
            .FirstOrDefault();

    private static bool WasInLatestRetrialSnapshot(DisciplineCase c, string collectionName, int recordId)
    {
        var detail = c.Events.Where(e => e.Stage == "再审" && e.Action == "原审记录快照")
            .OrderByDescending(e => e.CreatedAt)
            .Select(e => e.Detail)
            .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(detail)) return false;
        try
        {
            using var document = JsonDocument.Parse(detail);
            if (!document.RootElement.TryGetProperty(collectionName, out var collection) ||
                collection.ValueKind != JsonValueKind.Array)
                return false;
            return collection.EnumerateArray().Any(item =>
                item.TryGetProperty("Id", out var id) && id.TryGetInt32(out var value) && value == recordId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 公示后二十四小时内未明确拒绝上诉的，视为提起上诉。
    /// 这里采用“读取时补扫”的方式，不额外引入后台轮询；列表与详情入口都会先补扫一次。
    /// </summary>
    private async Task SweepDeemedAppealsAsync(CancellationToken ct)
    {
        await DeemedAppealLock.WaitAsync(ct);
        try
        {
            var cutoff = DateTime.UtcNow.AddHours(-24);
            var cases = await db.DisciplineCases
                .Include(c => c.Appeals)
                .Where(c => c.JudgmentPublishedAt != null &&
                            c.JudgmentPublishedAt < cutoff &&
                            !c.AppealWaived &&
                            c.EffectiveAt == null &&
                            (c.Status == DisciplineStatus.Decided || c.Status == DisciplineStatus.NoViolation) &&
                            !c.Appeals.Any(a => a.Kind == AppealKind.Appeal))
                .Take(200)
                .ToListAsync(ct);
            if (cases.Count == 0) return;

            foreach (var c in cases)
            {
                db.Appeals.Add(new Appeal
                {
                    CaseId = c.Id,
                    MemberId = c.SubjectMemberId,
                    Kind = AppealKind.Appeal,
                    Content = "审判书公示后二十四小时内未明确拒绝上诉，依法视为提起上诉。",
                    Grounds = "纲要第三十五章：公示后二十四小时内未明确拒绝上诉者，视为上诉。",
                    OriginalDecision = c.Decision,
                    Status = AppealStatus.Pending,
                    FiledAt = DateTime.UtcNow,
                    Deadline = DateTime.UtcNow.AddDays(15)
                });
                c.Status = DisciplineStatus.Appealed;
                await LogAsync(c.Id, "上诉", "视为上诉", c.SubjectMemberId,
                    "公示期满未明确拒绝，系统自动登记上诉。", ct);
            }
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            DeemedAppealLock.Release();
        }
    }

    private async Task<DisciplineCase> LoadCaseAsync(int id, CancellationToken ct) =>
        await db.DisciplineCases
            .Include(c => c.Subject).Include(c => c.Prosecutor).Include(c => c.DefenseAgent)
            .Include(c => c.Panel).ThenInclude(p => p.Member)
            .Include(c => c.EvidenceItems).ThenInclude(e => e.CollectedBy)
            .Include(c => c.Hearings)
            .Include(c => c.ServiceRecords)
            .Include(c => c.Executions).ThenInclude(x => x.Objections)
            .Include(c => c.Participants)
            .Include(c => c.Events).ThenInclude(e => e.Actor)
            .Include(c => c.Appeals)
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new KeyNotFoundException("司法案件不存在。");

    private async Task LogAsync(int caseId, string stage, string action, int actorId, string detail,
        CancellationToken ct)
    {
        db.JudicialEvents.Add(new JudicialEvent
        {
            CaseId = caseId, Stage = stage, Action = action, ActorId = actorId,
            Detail = detail, CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task NotifyJudgesAsync(DisciplineCase c, string title, string body, CancellationToken ct)
    {
        var judges = await db.Members.Where(m => m.Status == MemberStatus.Active &&
                                                 m.Appointments.Any(a => a.RevokedAt == null &&
                                                     (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                                                     (a.Role!.Code == "COMMITTEE_MEMBER" || a.Role.Code == "SECRETARY")))
            .Select(m => m.Id).ToListAsync(ct);
        foreach (var judgeId in judges)
            await notifier.SendAsync(judgeId, title, body, NotificationType.System, "judicial", c.Id, ct);
    }

    private async Task RestoreMemberAsync(DisciplineCase c, CancellationToken ct)
    {
        var subject = await db.Members.FirstOrDefaultAsync(m => m.Id == c.SubjectMemberId, ct);
        if (subject is null || subject.Status is not (MemberStatus.Suspended or MemberStatus.Banned or MemberStatus.Expelled))
            return;
        var otherActive = await db.DisciplineCases.AnyAsync(x =>
            x.Id != c.Id && x.SubjectMemberId == c.SubjectMemberId &&
            (x.Status == DisciplineStatus.Decided || x.Status == DisciplineStatus.Executing ||
             x.Status == DisciplineStatus.Appealed) &&
            (x.SanctionType == SanctionType.Suspension || x.SanctionType == SanctionType.Expulsion ||
             x.SanctionType == SanctionType.ExpulsionSuspended), ct);
        var pendingVote = await db.Proposals.AnyAsync(p => p.Type == ProposalType.Sanction &&
                                                           p.TargetMemberId == c.SubjectMemberId &&
                                                           p.Status == ProposalStatus.Voting, ct);
        if (!otherActive && !pendingVote) subject.Status = MemberStatus.Active;
    }

    private async Task OpenExpulsionVoteAsync(DisciplineCase c, int actorId, CancellationToken ct)
    {
        if (await db.Proposals.AnyAsync(p => p.Type == ProposalType.Sanction &&
                                             p.TargetMemberId == c.SubjectMemberId &&
                                             p.Status == ProposalStatus.Voting, ct))
            return;
        var year = DateTime.UtcNow.Year;
        var proposalPrefix = $"P-{year}-";
        var codes = await db.Proposals.AsNoTracking().Where(p => p.Code.StartsWith(proposalPrefix))
            .Select(p => p.Code).ToListAsync(ct);
        var max = codes.Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync("P", year, max, ct);
        var proposal = new Proposal
        {
            Code = await sequence.NextAsync("P", year, ct),
            Title = $"除名表决：{c.Subject?.DisplayName ?? c.Code}",
            Body = $"司法案件 {c.Code} 已决，依纲要提交全体会员表决。\n\n决定：{c.Decision}",
            Type = ProposalType.Sanction, Status = ProposalStatus.Voting,
            ProposerId = actorId, TargetMemberId = c.SubjectMemberId,
            TargetSanction = SanctionType.Expulsion, RequiresAssent = false,
            DecisionNote = c.DecisionBasis
        };
        db.Proposals.Add(proposal);
        await db.SaveChangesAsync(ct);
        var hoursText = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "vote.removal_hours").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var hours = int.TryParse(hoursText, out var configured) && configured is > 0 and <= 720 ? configured : 72;
        var vote = new Vote
        {
            Title = proposal.Title, Description = proposal.Body, Type = VoteType.Proposal,
            Threshold = VoteThreshold.SimpleMajority, Scope = VoteScope.AllMembers,
            QuorumRatio = 0.5m, Deadline = DateTime.UtcNow.AddHours(hours),
            InitiatedByMemberId = actorId, IsAnonymous = true,
            RelatedType = "proposal", RelatedId = proposal.Id,
            TotalEligible = await db.Members.CountAsync(m => m.Status == MemberStatus.Active, ct)
        };
        vote.Options.Add(new VoteOption { Text = "赞成除名", Value = "yes", SortOrder = 1 });
        vote.Options.Add(new VoteOption { Text = "反对除名", Value = "no", SortOrder = 2 });
        vote.Options.Add(new VoteOption { Text = "弃权", Value = "abstain", SortOrder = 3 });
        db.Votes.Add(vote);
        await db.SaveChangesAsync(ct);
        proposal.VoteId = vote.Id;
        await db.SaveChangesAsync(ct);
    }
}
