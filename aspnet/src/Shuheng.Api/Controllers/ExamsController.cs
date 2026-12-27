// ─────────────────────────────────────────────────────────────
// 文件：ExamsController.cs
// 说明：考试全流程。试卷/题库、考场、报名、准考证、在线答题、自动评分、人工评阅与证书核发。重点约束：补考间隔、开考后入场时限、交卷后答案冻结、客观题评分规则和证书流水。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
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

public sealed record PaperCreateRequest(string Title, ExamType Type, int DurationMinutes, int TotalScore,
    int PassScore, int? CertificationId, string? Basis);

public sealed record QuestionCreateRequest(QuestionSection Section, int Number, string Stem,
    IReadOnlyList<QuestionOptionInput>? Options, string Answer, decimal Score, string? ClozeGroup,
    string? Explanation);

public sealed record QuestionOptionInput(string Key, string Text);

public sealed record SessionCreateRequest(int PaperId, string Title, DateTime StartsAt, DateTime EndsAt,
    string? Venue, string? EntryUrl);

public sealed record ExamRegisterRequest(int LevelRank, string? Contact, bool IsRetake);

public sealed record AnswerItem(int QuestionId, string Answer);
public sealed record AnswerSubmitRequest(IReadOnlyList<AnswerItem> Answers);
public sealed record ManualGradeRequest(decimal SubjectiveScore, string? Remark);

[Route("api/exams")]
/// <summary>
/// 考试全流程。试卷/题库、考场、报名、准考证、在线答题、自动评分、人工评阅与证书核发。重点约束：补考间隔、开考后入场时限、交卷后答案冻结、客观题评分规则和证书流水。
/// </summary>
public sealed class ExamsController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit,
    SequenceService sequence,
    NotificationService notifier) : ApiControllerBase
{
    // ── 试卷 ───────────────────────────────────────────────

    /// <summary>
    /// 考试：列出试卷，按管理或应考权限收敛。
    /// </summary>
    [HttpGet("papers")]
    public async Task<IActionResult> Papers(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var query = db.ExamPapers.AsNoTracking().Include(p => p.Certification).AsQueryable();
        if (!isAdmin) query = query.Where(p => p.Status == ExamPaperStatus.Approved);

        var rows = await query.OrderByDescending(p => p.Id)
            .Select(p => new
            {
                p.Id, p.Title, p.Type, p.DurationMinutes, p.TotalScore, p.PassScore, p.Status, p.Basis,
                certification = p.Certification != null ? p.Certification.Name : null,
                p.CertificationId,
                questions = p.Questions.Count
            })
            .ToListAsync(ct);

        var paperIds = rows.Select(r => r.Id).ToList();
        var sectionRows = await db.ExamQuestions.AsNoTracking()
            .Where(q => paperIds.Contains(q.PaperId))
            .GroupBy(q => new { q.PaperId, q.Section })
            .Select(g => new { g.Key.PaperId, section = g.Key.Section, count = g.Count(), score = g.Sum(q => q.Score) })
            .ToListAsync(ct);

        var items = rows.Select(r => new
        {
            r.Id, r.Title, r.Type, r.DurationMinutes, r.TotalScore, r.PassScore, r.Status, r.Basis,
            r.certification, r.CertificationId, r.questions,
            sections = sectionRows.Where(s => s.PaperId == r.Id)
                .Select(s => new { s.section, s.count, s.score }).ToList()
        }).ToList();

        return Ok(items);
    }

    /// <summary>
    /// 考试：读取试卷详情，隐藏未授权的标准答案。
    /// </summary>
    [HttpGet("papers/{id:int}")]
    public async Task<IActionResult> Paper(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var paper = await db.ExamPapers.AsNoTracking().Include(p => p.Questions)
                        .Include(p => p.Certification)
                        .FirstOrDefaultAsync(p => p.Id == id, ct)
                    ?? throw new KeyNotFoundException("试卷不存在。");

        if (!isAdmin && paper.Status != ExamPaperStatus.Approved)
            throw new UnauthorizedAccessException("该试卷尚未公布。");

        var questions = paper.Questions.OrderBy(q => q.Section).ThenBy(q => q.Number)
            .Select(q => new
            {
                q.Id, q.Section, q.Number, q.Stem, q.OptionsJson, q.Score, q.ClozeGroup,
                answer = isAdmin ? q.Answer : null,
                explanation = isAdmin ? q.Explanation : null
            });

        return Ok(new
        {
            paper.Id, paper.Title, paper.Type, paper.DurationMinutes, paper.TotalScore,
            paper.PassScore, paper.Status, paper.Basis,
            certification = paper.Certification?.Name,
            paper.CertificationId,
            questions
        });
    }

    /// <summary>
    /// 考试：创建试卷，校验题目、分值与及格线。
    /// </summary>
    [HttpPost("papers")]
    public async Task<IActionResult> CreatePaper(PaperCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("试卷名称不可为空。");
        if (request.CertificationId is not null &&
            !await db.Certifications.AnyAsync(c => c.Id == request.CertificationId && c.IsActive, ct))
            throw new DomainRuleException("关联认证项目不存在或已停用。");

        var totalScore = request.TotalScore <= 0 ? 160 : request.TotalScore;
        var passScore = request.PassScore <= 0 ? 96 : request.PassScore;
        if (passScore > totalScore) throw new DomainRuleException("及格分不得高于总分。");

        var paper = new ExamPaper
        {
            Title = request.Title.Trim(),
            Type = request.Type,
            DurationMinutes = request.DurationMinutes <= 0 ? 90 : request.DurationMinutes,
            TotalScore = totalScore,
            PassScore = passScore,
            CertificationId = request.CertificationId,
            Basis = request.Basis ?? ""
        };

        db.ExamPapers.Add(paper);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "命题", "admin", paper.Title, ClientIp, ClientAgent, ct);
        return Ok(new { paper.Id });
    }

    /// <summary>
    /// 考试：添加试题，校验题型、答案与分值。
    /// </summary>
    [HttpPost("papers/{id:int}/questions")]
    public async Task<IActionResult> AddQuestion(int id, QuestionCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var paper = await db.ExamPapers.FirstOrDefaultAsync(p => p.Id == id, ct)
                    ?? throw new KeyNotFoundException("试卷不存在。");
        if (paper.Status != ExamPaperStatus.Draft) throw new DomainRuleException("已审定试卷不得增删题目。");
        if (request.Number <= 0) throw new DomainRuleException("题号应为正整数。");
        if (string.IsNullOrWhiteSpace(request.Stem)) throw new DomainRuleException("题干不可为空。");
        if (request.Score <= 0) throw new DomainRuleException("题目分值应大于零。");
        if (await db.ExamQuestions.AnyAsync(q => q.PaperId == id && q.Number == request.Number, ct))
            throw new DomainRuleException("该题号已存在。");
        if (request.Section != QuestionSection.Essay && string.IsNullOrWhiteSpace(request.Answer))
            throw new DomainRuleException("客观题须给出标准答案。");
        var options = request.Options ?? [];
        if (request.Section is QuestionSection.SingleChoice or QuestionSection.MultipleChoice or QuestionSection.TrueFalse)
        {
            if (options.Count < 2) throw new DomainRuleException("选择题至少需要两个选项。");
            if (options.Any(o => string.IsNullOrWhiteSpace(o.Key) || string.IsNullOrWhiteSpace(o.Text)))
                throw new DomainRuleException("选项编号与内容均不可为空。");
            if (options.Select(o => o.Key).Distinct().Count() != options.Count)
                throw new DomainRuleException("选项编号不可重复。");

            var answerKeys = request.Answer
                .Split([',', '，', ';', '；', '、', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct()
                .ToList();
            if (answerKeys.Count == 0)
                throw new DomainRuleException("标准答案不能为空。");
            if (request.Section == QuestionSection.TrueFalse && options.Count != 2)
                throw new DomainRuleException("判断题应恰有两个选项。");
            if (request.Section is QuestionSection.SingleChoice or QuestionSection.TrueFalse &&
                answerKeys.Count != 1)
                throw new DomainRuleException("单选题与判断题只能有一个标准答案。");
            if (answerKeys.Any(key => options.All(o => o.Key != key)))
                throw new DomainRuleException("标准答案须使用选项编号。");
        }

        var optionsJson = JsonSerializer.Serialize(options);
        var question = new ExamQuestion
        {
            PaperId = id,
            Section = request.Section,
            Number = request.Number,
            Stem = request.Stem,
            OptionsJson = optionsJson,
            Answer = request.Answer,
            Score = request.Score,
            ClozeGroup = request.ClozeGroup ?? "",
            Explanation = request.Explanation ?? ""
        };

        db.ExamQuestions.Add(question);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "增题", "admin", $"{paper.Title} 第 {request.Number} 题", ClientIp, ClientAgent, ct);
        return Ok(new { question.Id });
    }

    /// <summary>
    /// 考试：审校试卷，通过后冻结题目。
    /// </summary>
    [HttpPost("papers/{id:int}/approve")]
    public async Task<IActionResult> ApprovePaper(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var paper = await db.ExamPapers.Include(p => p.Questions).FirstOrDefaultAsync(p => p.Id == id, ct)
                    ?? throw new KeyNotFoundException("试卷不存在。");

        if (paper.Status != ExamPaperStatus.Draft)
            throw new DomainRuleException("该试卷已经审定，不能重复审定。");
        if (paper.Questions.Count == 0) throw new DomainRuleException("空白试卷不得审定。");
        var sum = paper.Questions.Sum(q => q.Score);
        if (sum != paper.TotalScore)
            throw new DomainRuleException($"题目分值合计 {sum:0.##} 与卷面总分 {paper.TotalScore} 不符。");

        paper.Status = ExamPaperStatus.Approved;
        paper.ApprovedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "审定试卷", "admin", paper.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    // ── 场次与报名 ─────────────────────────────────────────

    /// <summary>
    /// 考试：列出考场，按时间与状态筛选。
    /// </summary>
    [HttpGet("sessions")]
    public async Task<IActionResult> Sessions(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var items = await db.ExamSessions.AsNoTracking().Include(s => s.Paper)
            .OrderByDescending(s => s.StartsAt)
            .Select(s => new
            {
                s.Id, s.Title, s.StartsAt, s.EndsAt, s.Status, s.Venue,
                // 线上入口属于考务信息，仅管理员可提前查看；考生经准考证/本人报名记录获取。
                EntryUrl = isAdmin ? s.EntryUrl : "",
                paper = s.Paper!.Title, s.PaperId,
                passScore = s.Paper.PassScore, totalScore = s.Paper.TotalScore,
                registered = s.Registrations.Count,
                 // 报名在开考前即可进行；已到开考时间的场次也保留报名入口，后端仍限制结束时间。
                 isOpen = (s.Status == ExamSessionStatus.Scheduled || s.Status == ExamSessionStatus.Ongoing) &&
                          s.EndsAt >= DateTime.UtcNow
            })
            .ToListAsync(ct);

        return Ok(items);
    }

    /// <summary>
    /// 考试：列出考场报名，校验考务权限。
    /// </summary>
    [HttpGet("sessions/{id:int}/registrations")]
    public async Task<IActionResult> SessionRegistrations(int id, CancellationToken ct)
    {
        await context.RequireAdministrativeAsync(ct);
        var session = await db.ExamSessions.FirstOrDefaultAsync(s => s.Id == id, ct)
                      ?? throw new KeyNotFoundException("场次不存在。");
        return Ok(await db.ExamRegistrations.AsNoTracking().Include(r => r.Member)
            .Where(r => r.SessionId == id).OrderBy(r => r.Id)
            .Select(r => new
            {
                r.Id, r.Status, r.TicketNo, r.LevelRank, r.AttemptNo, r.IsRetake, r.Contact, r.Note,
                member = r.Member!.DisplayName, r.Member.Handle
            }).ToListAsync(ct));
    }

    /// <summary>
    /// 考试：结束考场，停止报名与入场并结算。
    /// </summary>
    [HttpPost("sessions/{id:int}/close")]
    public async Task<IActionResult> CloseSession(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var session = await db.ExamSessions.FirstOrDefaultAsync(s => s.Id == id, ct)
                      ?? throw new KeyNotFoundException("场次不存在。");
        if (session.Status == ExamSessionStatus.Cancelled)
            throw new DomainRuleException("已取消的场次不能结束。");
        if (session.Status == ExamSessionStatus.Published)
            throw new DomainRuleException("该场次已经结束并公布。");

        session.Status = ExamSessionStatus.Published;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "结束考场", "admin", session.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 考试：创建考场，校验时间、试卷与考点。
    /// </summary>
    [HttpPost("sessions")]
    public async Task<IActionResult> CreateSession(SessionCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("场次名称不可为空。");
        var paper = await db.ExamPapers.FirstOrDefaultAsync(p => p.Id == request.PaperId, ct)
                    ?? throw new DomainRuleException("试卷不存在。");
        if (paper.Status != ExamPaperStatus.Approved) throw new DomainRuleException("试卷未审定，不得开考。");
        if (request.EndsAt <= request.StartsAt) throw new DomainRuleException("结束时间须晚于开始时间。");
        if (request.EndsAt <= DateTime.UtcNow) throw new DomainRuleException("考试结束时间应晚于当前时间。");

        var session = new ExamSession
        {
            PaperId = request.PaperId,
            Title = request.Title.Trim(),
            StartsAt = request.StartsAt,
            EndsAt = request.EndsAt,
            Venue = request.Venue ?? "线上考场",
            EntryUrl = request.EntryUrl ?? ""
        };

        db.ExamSessions.Add(session);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "设考场", "admin", $"{session.Title}", ClientIp, ClientAgent, ct);

        return Ok(new { session.Id });
    }

    /// <summary>
    /// 考试：报名，校验活动开放状态、资格与重复报名。
    /// </summary>
    [HttpPost("sessions/{id:int}/register")]
    public async Task<IActionResult> Register(int id, ExamRegisterRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("会员资格未生效，不得报考。");

        var session = await db.ExamSessions.Include(s => s.Paper).ThenInclude(p => p!.Certification!)
                        .ThenInclude(c => c.Levels)
                        .FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new KeyNotFoundException("场次不存在。");

        if (session.Paper!.Status != ExamPaperStatus.Approved) throw new DomainRuleException("试卷未审定。");

        if (session.Status is ExamSessionStatus.Published or ExamSessionStatus.Cancelled or ExamSessionStatus.Grading)
            throw new DomainRuleException("场次已结束或取消，不再受理报名。");
        var now = DateTime.UtcNow;
        if (now > session.EndsAt) throw new DomainRuleException("本场考试已结束。");

        var previous = await db.ExamAttempts.AsNoTracking()
            .Where(a => a.Registration!.MemberId == member.Id &&
                        a.Registration.Session!.PaperId == session.PaperId)
            .ToListAsync(ct);

        var gapText = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "exam.retake_gap_days").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var retakeGap = int.TryParse(gapText, out var configuredGap) && configuredGap is > 0 and <= 365
            ? configuredGap : ExamPolicy.RetakeGapDays;
        var window = ExamPolicy.CheckRetakeWindow(previous, DateTime.UtcNow, retakeGap);
        if (!window.Ok) throw new DomainRuleException(window.Error!);

        // 级别前置：高级须先取得中级。
        var level = session.Paper.Certification?.Levels.FirstOrDefault(l => l.Rank == request.LevelRank);
        if (session.Paper.CertificationId is not null && level is null)
            throw new DomainRuleException("该场次不接受此报考级别。");

        if (level is not null && !string.IsNullOrWhiteSpace(level.PrerequisiteLevel))
        {
            var held = await db.CertificationHolders.AnyAsync(h =>
                h.MemberId == member.Id && h.CertificationId == session.Paper.CertificationId &&
                h.Level!.Name == level.PrerequisiteLevel && h.Status == HolderStatus.Valid &&
                h.ExpiresAt > DateTime.UtcNow, ct);

            if (!held)
                throw new DomainRuleException($"报考{level.Name}须先取得{level.PrerequisiteLevel}。");
        }

        var existing = await db.ExamRegistrations.FirstOrDefaultAsync(r =>
            r.SessionId == id && r.MemberId == member.Id, ct);

        if (existing is not null && existing.Status != RegistrationStatus.Rejected)
            throw new DomainRuleException("已报名该场次。");

        var registration = existing ?? new ExamRegistration { SessionId = id, MemberId = member.Id };
        registration.LevelRank = request.LevelRank;
        registration.Contact = request.Contact ?? "";
        registration.IsRetake = request.IsRetake || previous.Count > 0;
        registration.AttemptNo = previous.Count + 1;
        registration.Status = RegistrationStatus.Registered;

        if (existing is null) db.ExamRegistrations.Add(registration);
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "考试报名", "member",
            $"{session.Title}（级别 {request.LevelRank}）", ClientIp, ClientAgent, ct);

        return Ok(new { registration.Id, registration.AttemptNo, registration.IsRetake });
    }

    /// <summary>
    /// 考试：查询本人报名记录。
    /// </summary>
    [HttpGet("registrations/mine")]
    public async Task<IActionResult> MyRegistrations(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var items = await db.ExamRegistrations.AsNoTracking()
            .Include(r => r.Session)
            .Where(r => r.MemberId == member.Id)
            .OrderByDescending(r => r.Id)
            .Select(r => new
            {
                r.Id, r.Status, r.TicketNo, r.IsRetake, r.AttemptNo, r.LevelRank,
                session = r.Session!.Title, r.Session.StartsAt, r.Session.EndsAt,
                sessionStatus = r.Session.Status,
                attemptId = r.Attempt != null ? r.Attempt.Id : (int?)null,
                attemptStatus = r.Attempt != null ? r.Attempt.Status : (AttemptStatus?)null
            })
            .ToListAsync(ct);

        return Ok(items);
    }

    /// <summary>
    /// 考试：读取报名详情，校验本人或考务权限。
    /// </summary>
    [HttpGet("registrations/{id:int}")]
    public async Task<IActionResult> Registration(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var registration = await db.ExamRegistrations.AsNoTracking()
            .Include(r => r.Member).Include(r => r.Session).ThenInclude(s => s!.Paper)
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new KeyNotFoundException("报名记录不存在。");

        if (registration.MemberId != member.Id && !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("无权查看他人报名。");

        return Ok(new
        {
            registration.Id, registration.Status, registration.TicketNo, registration.LevelRank,
            registration.IsRetake, registration.AttemptNo, registration.Contact, registration.Note,
            heldAt = registration.Session!.StartsAt,
            endsAt = registration.Session.EndsAt,
            session = registration.Session.Title,
            venue = registration.Session.Venue,
            paper = registration.Session.Paper!.Title,
            duration = registration.Session.Paper.DurationMinutes,
            passScore = registration.Session.Paper.PassScore,
            totalScore = registration.Session.Paper.TotalScore,
            holder = registration.Member!.DisplayName,
            registration.Member.Handle,
            rules = new[]
            {
                "一、凭本准考证及有效身份证明入场，二者缺一不得应考。",
                "二、闭卷考试，不得携带书籍、笔记、电子设备。",
                "三、开考十五分钟后不得入场；开考三十分钟后方可交卷。",
                "四、卷面总分与及格线以卷首所载为准。",
                "五、违纪者本次成绩无效，并依纲要处罚条款处理。"
            }
        });
    }

    /// <summary>
    /// 考试：准许入场或录取，校验报名记录与资格。
    /// </summary>
    [HttpPost("registrations/{id:int}/admit")]
    public async Task<IActionResult> Admit(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var registration = await db.ExamRegistrations.Include(r => r.Session).ThenInclude(s => s!.Paper)
                               .FirstOrDefaultAsync(r => r.Id == id, ct)
                           ?? throw new KeyNotFoundException("报名记录不存在。");

        if (registration.Status == RegistrationStatus.Rejected)
            throw new DomainRuleException("已驳回之报名不得核发准考证。");
        if (registration.Status == RegistrationStatus.Admitted)
            throw new DomainRuleException("该报名已核发准考证，不能重复核发。");
        if (registration.Session!.Status is ExamSessionStatus.Cancelled or ExamSessionStatus.Published)
            throw new DomainRuleException("场次已取消或结束，不能核发准考证。");

        if (string.IsNullOrWhiteSpace(registration.TicketNo))
        {
            var code = await sequence.NextAsync("ticket", ct);
            var serial = int.TryParse(code.Split('-').Last(), out var value) ? value : 1;
            registration.TicketNo = ExamPolicy.BuildTicketNumber(registration.Session!.StartsAt.Year, serial);
        }

        registration.Status = RegistrationStatus.Admitted;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(registration.MemberId, "准考证已核发",
            $"「{registration.Session!.Title}」准考证号 {registration.TicketNo}，请于 {registration.Session.StartsAt:yyyy-MM-dd HH:mm} 前入场。",
            NotificationType.Exam, "registration", registration.Id, ct);

        await audit.WriteAsync(actor.Id, "核发准考证", "admin", registration.TicketNo, ClientIp, ClientAgent, ct);
        return Ok(new { registration.TicketNo });
    }

    // ── 答卷 ───────────────────────────────────────────────

    /// <summary>
    /// 考试：开始答题，校验准考证、入场时限与是否已开考。
    /// </summary>
    [HttpPost("registrations/{id:int}/attempt")]
    public async Task<IActionResult> StartAttempt(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var registration = await db.ExamRegistrations.Include(r => r.Session).ThenInclude(s => s!.Paper)
                               .ThenInclude(p => p!.Questions)
                               .Include(r => r.Attempt)
                               .FirstOrDefaultAsync(r => r.Id == id, ct)
                           ?? throw new KeyNotFoundException("报名记录不存在。");

        if (registration.MemberId != member.Id) throw new UnauthorizedAccessException("非本人报名。");
        if (registration.Status != RegistrationStatus.Admitted) throw new DomainRuleException("尚未核发准考证。");
        if (registration.Session!.Status is ExamSessionStatus.Cancelled or ExamSessionStatus.Published)
            throw new DomainRuleException("本场考试已结束或取消。");
        var now = DateTime.UtcNow;
        if (now < registration.Session!.StartsAt.AddMinutes(-10))
            throw new DomainRuleException("尚未到入场时间。");
        if (now > registration.Session.EndsAt)
            throw new DomainRuleException("本场考试已结束。");
        if (now > registration.Session.StartsAt.AddMinutes(15))
            throw new DomainRuleException("开考十五分钟后不得入场。");
        if (registration.Attempt is not null) return Ok(new { registration.Attempt.Id, resumed = true });

        var attempt = new ExamAttempt
        {
            RegistrationId = id,
            StartedAt = now,
            Status = AttemptStatus.InProgress,
            AnswersJson = "[]"
        };

        db.ExamAttempts.Add(attempt);
        registration.Session.Status = ExamSessionStatus.Ongoing;
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "开始答卷", "member", registration.Session.Title, ClientIp, ClientAgent, ct);
        return Ok(new { attempt.Id, resumed = false, registration.Session.Paper!.DurationMinutes });
    }

    /// <summary>
    /// 考试：读取答题记录，校验本人或评阅权限。
    /// </summary>
    [HttpGet("attempts/{id:int}")]
    public async Task<IActionResult> Attempt(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var attempt = await db.ExamAttempts.AsNoTracking()
            .Include(a => a.Registration).ThenInclude(r => r!.Session).ThenInclude(s => s!.Paper)
            .ThenInclude(p => p!.Questions)
            .FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new KeyNotFoundException("答卷不存在。");

        if (attempt.Registration!.MemberId != member.Id && !isAdmin)
            throw new UnauthorizedAccessException("无权查看他人答卷。");

        var paper = attempt.Registration.Session!.Paper!;
        var answers = JsonSerializer.Deserialize<List<AnswerItem>>(attempt.AnswersJson) ?? [];
        var graded = attempt.Status == AttemptStatus.Graded;

        var questions = paper.Questions.OrderBy(q => q.Section).ThenBy(q => q.Number)
            .Select(q => new
            {
                q.Id, q.Section, q.Number, q.Stem, q.OptionsJson, q.Score, q.ClozeGroup,
                answer = graded || isAdmin ? q.Answer : null,
                explanation = graded || isAdmin ? q.Explanation : null,
                myAnswer = answers.FirstOrDefault(a => a.QuestionId == q.Id)?.Answer
            });

        return Ok(new
        {
            attempt.Id, attempt.Status, attempt.StartedAt, attempt.SubmittedAt,
            attempt.ObjectiveScore, attempt.SubjectiveScore, attempt.Passed,
            attemptScore = attempt.TotalScore,
            attempt.Remark,
            paper = paper.Title,
            duration = paper.DurationMinutes,
            passScore = paper.PassScore,
            totalScore = paper.TotalScore,
            remainingSeconds = attempt.Status == AttemptStatus.InProgress
                ? Math.Max(0, (int)(MinDeadline(attempt, paper, attempt.Registration.Session) - DateTime.UtcNow).TotalSeconds)
                : 0,
            questions
        });
    }

    /// <summary>
    /// 考试：暂存答案，交卷后答案冻结。
    /// </summary>
    [HttpPut("attempts/{id:int}/answers")]
    public async Task<IActionResult> SaveAnswers(int id, AnswerSubmitRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var attempt = await db.ExamAttempts.Include(a => a.Registration)
                          .ThenInclude(r => r!.Session).ThenInclude(s => s!.Paper).ThenInclude(p => p!.Questions)
                          .FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new KeyNotFoundException("答卷不存在。");

        if (attempt.Registration!.MemberId != member.Id) throw new UnauthorizedAccessException("非本人答卷。");
        if (attempt.Status != AttemptStatus.InProgress) throw new DomainRuleException("答卷已交卷。");

        var paper = attempt.Registration.Session!.Paper!;
        if (DateTime.UtcNow > MinDeadline(attempt, paper, attempt.Registration.Session).AddSeconds(5))
            throw new DomainRuleException("已到交卷时间，不能再修改答案，请立即交卷。");

        var validIds = paper.Questions.Select(q => q.Id).ToHashSet();
        if (request.Answers.Count > 500 || request.Answers.Any(a => (a.Answer?.Length ?? 0) > 20_000))
            throw new DomainRuleException("答案数量或单题长度超出限制。");
        var merged = new Dictionary<int, string>();
        foreach (var item in JsonSerializer.Deserialize<List<AnswerItem>>(attempt.AnswersJson) ?? [])
            merged[item.QuestionId] = item.Answer;

        foreach (var item in request.Answers)
        {
            if (!validIds.Contains(item.QuestionId)) continue;
            merged[item.QuestionId] = item.Answer ?? "";
        }

        attempt.AnswersJson = JsonSerializer.Serialize(merged.Select(kv => new AnswerItem(kv.Key, kv.Value)));
        await db.SaveChangesAsync(ct);
        return Ok(new { saved = merged.Count });
    }

    /// <summary>
    /// 考试：提交，校验当前阶段、材料完整性与重复提交。
    /// </summary>
    [HttpPost("attempts/{id:int}/submit")]
    public async Task<IActionResult> Submit(int id, AnswerSubmitRequest? request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var attempt = await db.ExamAttempts
                          .Include(a => a.Registration).ThenInclude(r => r!.Session).ThenInclude(s => s!.Paper)
                          .ThenInclude(p => p!.Questions)
                          .FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new KeyNotFoundException("答卷不存在。");

        if (attempt.Registration!.MemberId != member.Id) throw new UnauthorizedAccessException("非本人答卷。");
        if (attempt.Status != AttemptStatus.InProgress) throw new DomainRuleException("答卷已交卷。");

        var paper = attempt.Registration.Session!.Paper!;
        var expired = DateTime.UtcNow > MinDeadline(attempt, paper, attempt.Registration.Session).AddSeconds(5);

        if (request?.Answers is { Count: > 0 } && !expired)
        {
            var validIds = paper.Questions.Select(q => q.Id).ToHashSet();
            if (request.Answers.Count > 500 || request.Answers.Any(a => (a.Answer?.Length ?? 0) > 20_000))
                throw new DomainRuleException("答案数量或单题长度超出限制。");
            var merged = new Dictionary<int, string>();
            foreach (var item in JsonSerializer.Deserialize<List<AnswerItem>>(attempt.AnswersJson) ?? [])
                merged[item.QuestionId] = item.Answer;
            foreach (var item in request.Answers)
            {
                if (!validIds.Contains(item.QuestionId)) continue;
                merged[item.QuestionId] = item.Answer ?? "";
            }
            attempt.AnswersJson = JsonSerializer.Serialize(merged.Select(kv => new AnswerItem(kv.Key, kv.Value)));
        }

        var answers = (JsonSerializer.Deserialize<List<AnswerItem>>(attempt.AnswersJson) ?? [])
            .GroupBy(a => a.QuestionId).ToDictionary(g => g.Key, g => g.First().Answer);

        var result = ExamScoring.Grade(paper, answers);
        attempt.ObjectiveScore = result.ObjectiveScore;
        attempt.SubmittedAt = DateTime.UtcNow;
        attempt.Status = result.ManualPending > 0 ? AttemptStatus.Submitted : AttemptStatus.Graded;

        if (result.ManualPending == 0)
        {
            attempt.TotalScore = result.ObjectiveScore;
            attempt.Passed = ExamScoring.Passed(attempt.TotalScore, paper.PassScore);
            attempt.GradedAt = DateTime.UtcNow;
            attempt.Remark = "客观题自动判分";
            await TryIssueCertificateAsync(attempt, paper, ct);
        }
        else
        {
            attempt.Status = AttemptStatus.Submitted;
            var admins = await db.Members.Where(m => m.Status == MemberStatus.Active &&
                                                     m.Appointments.Any(a => a.EndAt == null &&
                                                         (a.Role!.Code == "SECRETARY" || a.Role.Code == "COMMITTEE_MEMBER")))
                .Select(m => m.Id).ToListAsync(ct);

            foreach (var adminId in admins)
                await notifier.SendAsync(adminId, "待评阅答卷",
                    $"「{paper.Title}」有 {result.ManualPending} 道简答题待人工评阅。",
                    NotificationType.Exam, "attempt", attempt.Id, ct);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "交卷", "member", $"{paper.Title}：客观题 {attempt.ObjectiveScore:0.##}",
            ClientIp, ClientAgent, ct);

        return Ok(new
        {
            attempt.Id, attempt.Status, attempt.ObjectiveScore, attempt.SubjectiveScore,
            attempt.TotalScore, pending = result.ManualPending, attempt.Passed,
            details = result.Details
        });
    }

    /// <summary>
    /// 考试：评阅，校验人工评分范围与试卷状态。
    /// </summary>
    [HttpPost("attempts/{id:int}/grade")]
    public async Task<IActionResult> Grade(int id, ManualGradeRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var attempt = await db.ExamAttempts
                          .Include(a => a.Registration).ThenInclude(r => r!.Session).ThenInclude(s => s!.Paper)
                          .ThenInclude(p => p!.Questions)
                          .FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new KeyNotFoundException("答卷不存在。");

        if (attempt.Status == AttemptStatus.InProgress) throw new DomainRuleException("考生尚未交卷。");
        if (attempt.Status == AttemptStatus.Graded) throw new DomainRuleException("该卷已评阅。");

        var paper = attempt.Registration!.Session!.Paper!;
        var essayMax = paper.Questions.Where(q => q.Section == QuestionSection.Essay).Sum(q => q.Score);
        if (request.SubjectiveScore < 0 || request.SubjectiveScore > essayMax)
            throw new DomainRuleException($"简答得分应在 0 至 {essayMax:0.##} 之间。");

        attempt.SubjectiveScore = request.SubjectiveScore;
        attempt.TotalScore = attempt.ObjectiveScore + request.SubjectiveScore;
        attempt.Passed = ExamScoring.Passed(attempt.TotalScore, paper.PassScore);
        attempt.Status = AttemptStatus.Graded;
        attempt.GraderId = actor.Id;
        attempt.GradedAt = DateTime.UtcNow;
        attempt.Remark = request.Remark ?? "";

        await TryIssueCertificateAsync(attempt, paper, ct);
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(attempt.Registration.MemberId, "考试成绩已发布",
            $"「{paper.Title}」总分 {attempt.TotalScore:0.##}（及格 {paper.PassScore}），{(attempt.Passed ? "通过" : "未通过")}。",
            NotificationType.Exam, "attempt", attempt.Id, ct);

        await audit.WriteAsync(actor.Id, "评阅试卷", "admin",
            $"答卷 {attempt.Id}：{attempt.TotalScore:0.##}", ClientIp, ClientAgent, ct);

        return Ok(new { attempt.TotalScore, attempt.Passed, attempt.Status });
    }

    /// <summary>
    /// 考试：列出答题记录，校验评阅权限。
    /// </summary>
    [HttpGet("attempts")]
    public async Task<IActionResult> Attempts([FromQuery] AttemptStatus? status, CancellationToken ct)
    {
        await context.RequireAdministrativeAsync(ct);
        var query = db.ExamAttempts.AsNoTracking()
            .Include(a => a.Registration).ThenInclude(r => r!.Member)
            .Include(a => a.Registration).ThenInclude(r => r!.Session).ThenInclude(s => s!.Paper)
            .AsQueryable();
        if (status is not null) query = query.Where(a => a.Status == status);
        else query = query.Where(a => a.Status != AttemptStatus.InProgress);

        return Ok(await query.OrderByDescending(a => a.Id).Take(300)
            .Select(a => new
            {
                a.Id, a.Status, a.StartedAt, a.SubmittedAt, a.ObjectiveScore, a.SubjectiveScore,
                a.TotalScore, a.Passed, attemptScore = a.TotalScore,
                member = a.Registration!.Member!.DisplayName,
                handle = a.Registration.Member.Handle,
                paper = a.Registration.Session!.Paper!.Title,
                session = a.Registration.Session.Title,
                essayMax = a.Registration.Session.Paper.Questions
                    .Where(q => q.Section == QuestionSection.Essay).Sum(q => q.Score)
            }).ToListAsync(ct));
    }

    /// <summary>
    /// 考试：查询本人答题记录。
    /// </summary>
    [HttpGet("attempts/mine")]
    public async Task<IActionResult> MyAttempts(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var items = await db.ExamAttempts.AsNoTracking()
            .Include(a => a.Registration).ThenInclude(r => r!.Session).ThenInclude(s => s!.Paper)
            .Where(a => a.Registration!.MemberId == member.Id && a.Status != AttemptStatus.InProgress)
            .OrderByDescending(a => a.Id)
            .Select(a => new
            {
                a.Id, a.Status, a.StartedAt, a.SubmittedAt,
                paper = a.Registration!.Session!.Paper!.Title,
                a.ObjectiveScore, a.SubjectiveScore, a.TotalScore, a.Passed,
                a.Registration.LevelRank
            })
            .ToListAsync(ct);

        return Ok(items);
    }

    private static DateTime MinDeadline(ExamAttempt attempt, ExamPaper paper, ExamSession session)
    {
        var byDuration = attempt.StartedAt.AddMinutes(paper.DurationMinutes);
        return byDuration < session.EndsAt ? byDuration : session.EndsAt;
    }

    /// <summary>通过且关联认证项目的，自动核发相应级别证书（同一级别已有有效证书则不重复核发）。</summary>
    private async Task TryIssueCertificateAsync(ExamAttempt attempt, ExamPaper paper, CancellationToken ct)
    {
        if (!attempt.Passed || paper.CertificationId is null) return;
        if (!await db.Members.AnyAsync(m => m.Id == attempt.Registration!.MemberId && m.Status == MemberStatus.Active, ct))
            return;

        var certification = await db.Certifications.Include(c => c.Levels)
            .FirstOrDefaultAsync(c => c.Id == paper.CertificationId, ct);
        if (certification is null) return;

        var level = certification.Levels.FirstOrDefault(l => l.Rank == attempt.Registration!.LevelRank);
        if (level is null) return;

        var exists = await db.CertificationHolders.AnyAsync(h =>
            h.MemberId == attempt.Registration!.MemberId && h.CertificationId == certification.Id &&
            h.LevelId == level.Id && h.Status == HolderStatus.Valid && h.ExpiresAt > DateTime.UtcNow, ct);
        if (exists) return;

        var year = DateTime.UtcNow.Year;
        var certificatePrefix = $"{certification.Code}-L{level.Rank}-{year % 100:00}-";
        var existingSerials = await db.CertificationHolders.AsNoTracking()
            .Where(h => h.CertificateNo.StartsWith(certificatePrefix))
            .Select(h => h.CertificateNo)
            .ToListAsync(ct);
        var existingMax = existingSerials
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync($"CERT-{certification.Code}-{level.Rank}", year, existingMax, ct);
        var serialText = await sequence.NextAsync($"CERT-{certification.Code}-{level.Rank}", year, ct);
        var serial = int.TryParse(serialText[(serialText.LastIndexOf('-') + 1)..], out var parsed) ? parsed : 1;
        var holder = new CertificationHolder
        {
            CertificationId = certification.Id,
            LevelId = level.Id,
            MemberId = attempt.Registration!.MemberId,
            CertificateNo = ExamPolicy.BuildCertificateNumber(certification.Code, level.Rank, year, serial),
            IssuedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMonths(level.ValidMonths),
            Status = HolderStatus.Valid
        };

        db.CertificationHolders.Add(holder);

        await notifier.SendAsync(attempt.Registration.MemberId, "认证已核发",
            $"{certification.Name}·{level.Name}，证书编号 {holder.CertificateNo}。",
            NotificationType.Exam, "certificate", 0, ct);
    }
}

