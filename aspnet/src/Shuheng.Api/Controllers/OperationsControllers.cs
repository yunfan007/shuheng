// ─────────────────────────────────────────────────────────────
// 文件：OperationsControllers.cs
// 说明：护航任务、任务报名/派单、资质申请与审核。小单可直接接单；中单/大单须先报名并由委员会或派单人确认。资质审核按纲要核对入会年限和违规记录，并在接单/派单时再次复核。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;
using TaskStatus = Shuheng.Domain.TaskStatus;

namespace Shuheng.Api.Controllers;

public sealed record QualificationApplyRequest(QualificationLevel Level, string? Experience, string? Statement);

public sealed record QualificationReviewRequest(bool Approve, string? Note, decimal? DepositAmount);

public sealed record TaskCreateRequest(string Title, string Game, string? Category, string? Description,
    string? ClientName, QualificationLevel RequiredLevel, decimal Reward, decimal? Deposit,
    DateTime Deadline);

public sealed record TaskAssignRequest(int MemberId, string? Note);
public sealed record TaskNoteRequest(string? Note);
public sealed record TaskAcceptRequest(int Rating, string? Note);

[Route("api/qualifications")]
/// <summary>
/// 护航任务、任务报名/派单、资质申请与审核。小单可直接接单；中单/大单须先报名并由委员会或派单人确认。资质审核按纲要核对入会年限和违规记录，并在接单/派单时再次复核。
/// </summary>
public sealed class QualificationsController(
    ShuhengDbContext db, MemberContext context, AuditService audit, NotificationService notifier) : ApiControllerBase
{
    /// <summary>
    /// 护航任务或接单资质：查询本人记录，不暴露他人数据。
    /// </summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var item = await db.Qualifications.AsNoTracking().Include(q => q.Reviewer)
            .Where(q => q.MemberId == member.Id)
            .OrderByDescending(q => q.Id)
            .FirstOrDefaultAsync(ct);

        return Ok(item is null ? null : new
        {
            item.Id, item.Level, item.Status, item.DepositAmount, item.DepositStatus,
            item.Experience, item.Statement, item.ReviewNote, item.ReviewedAt,
            reviewer = item.Reviewer?.DisplayName, item.CreatedAt
        });
    }

    /// <summary>
    /// 护航任务或接单资质：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] QualificationStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        await context.RequireAdministrativeAsync(ct);
        var query = db.Qualifications.AsNoTracking().Include(q => q.Member).Include(q => q.Reviewer).AsQueryable();
        if (status is not null) query = query.Where(q => q.Status == status);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(q => q.Id).Skip(skip).Take(take)
            .Select(q => new
            {
                q.Id, member = q.Member!.DisplayName, q.MemberId, q.Level, q.Status,
                q.DepositAmount, q.DepositStatus, q.Experience, q.ReviewNote, q.CreatedAt, q.ReviewedAt,
                reviewer = q.Reviewer != null ? q.Reviewer.DisplayName : null
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 护航任务或接单资质：提交申请或报名，校验资格、会龄与重复申请。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Apply(QualificationApplyRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("会员资格未生效。");

        var pending = await db.Qualifications.AnyAsync(q => q.MemberId == member.Id &&
                                                           q.Status == QualificationStatus.Pending, ct);
        if (pending) throw new DomainRuleException("已有待审之申请，请待审结。");

        var eligibility = await CheckEligibilityAsync(member, request.Level, ct);
        if (eligibility is not null) throw new DomainRuleException(eligibility);

        var qualification = new Qualification
        {
            MemberId = member.Id,
            Level = request.Level,
            Status = QualificationStatus.Pending,
            Experience = request.Experience ?? "",
            Statement = request.Statement ?? ""
        };

        db.Qualifications.Add(qualification);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "申请接单资质", "member", request.Level.ToString(),
            ClientIp, ClientAgent, ct);

        return Ok(new { qualification.Id });
    }

    /// <summary>
    /// 护航任务或接单资质：审核申请，校验管辖范围与准入门槛。
    /// </summary>
    [HttpPost("{id:int}/review")]
    public async Task<IActionResult> Review(int id, QualificationReviewRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var qualification = await db.Qualifications.Include(q => q.Member)
                               .FirstOrDefaultAsync(q => q.Id == id, ct)
                           ?? throw new KeyNotFoundException("资质申请不存在。");

        if (qualification.Status != QualificationStatus.Pending)
            throw new DomainRuleException("该申请已审结。");

        if (request.Approve)
        {
            var eligibility = await CheckEligibilityAsync(qualification.Member!, qualification.Level, ct);
            if (eligibility is not null) throw new DomainRuleException(eligibility);

            qualification.Status = QualificationStatus.Approved;
            if (qualification.Level == QualificationLevel.Large)
            {
                var deposit = request.DepositAmount ?? 500m;
                if (deposit <= 0 || deposit > 10_000_000m)
                    throw new DomainRuleException("大单押金应为正数且不超过一千万元。");
                qualification.DepositAmount = deposit;
                qualification.DepositStatus = "待缴";
            }
        }
        else
        {
            qualification.Status = QualificationStatus.Rejected;
        }

        qualification.ReviewNote = request.Note ?? "";
        qualification.ReviewerId = actor.Id;
        qualification.ReviewedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await notifier.SendAsync(qualification.MemberId, "接单资质审核结果",
            $"您的{qualification.Level}资质申请{(request.Approve ? "已通过" : "未通过")}。{qualification.ReviewNote}",
            NotificationType.Task, "qualification", qualification.Id, ct);

        await audit.WriteAsync(actor.Id, "审核接单资质", "admin",
            $"{qualification.Member?.DisplayName}：{qualification.Status}", ClientIp, ClientAgent, ct);

        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：确认押金，校验金额、缴纳状态与申请人。
    /// </summary>
    [HttpPost("{id:int}/deposit")]
    public async Task<IActionResult> ConfirmDeposit(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var qualification = await db.Qualifications.FirstOrDefaultAsync(q => q.Id == id, ct)
                           ?? throw new KeyNotFoundException("资质申请不存在。");

        if (qualification.Level != QualificationLevel.Large || qualification.Status != QualificationStatus.Approved)
            throw new DomainRuleException("仅大单资质须缴押金且须先通过审核。");
        if (qualification.DepositStatus == "已缴")
            throw new DomainRuleException("该押金已确认缴纳，不能重复确认。");

        qualification.DepositStatus = "已缴";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "确认押金", "finance",
            $"{qualification.Id}：{qualification.DepositAmount:0.00}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>按纲要第八百七十三条核对入会年限与违规记录。</summary>
    private async Task<string?> CheckEligibilityAsync(Member member, QualificationLevel level, CancellationToken ct)
    {
        if (level == QualificationLevel.Small) return null;
        var now = DateTime.UtcNow;
        var hasAnySanction = await db.DisciplineCases.AsNoTracking().AnyAsync(c =>
            c.SubjectMemberId == member.Id && c.SanctionType != SanctionType.None, ct);
        var recentCutoff = now.AddMonths(-2);
        var hasRecentSanction = await db.DisciplineCases.AsNoTracking().AnyAsync(c =>
            c.SubjectMemberId == member.Id && c.SanctionType != SanctionType.None &&
            (c.DecidedAt ?? c.CreatedAt) >= recentCutoff, ct);
        return QualificationRules.EligibilityError(level, member.JoinedAt, now, hasAnySanction, hasRecentSanction);
    }

    /// <summary>申请人撤回尚待审核的资质申请；已审结者只能由管理员另行处理。</summary>
    [HttpPost("{id:int}/withdraw")]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var qualification = await db.Qualifications.FirstOrDefaultAsync(q => q.Id == id, ct)
                           ?? throw new KeyNotFoundException("资质申请不存在。");

        if (qualification.MemberId != member.Id)
            throw new UnauthorizedAccessException("只能撤回本人的资质申请。");
        if (qualification.Status != QualificationStatus.Pending)
            throw new DomainRuleException("该申请已审结，不能撤回。");

        db.Qualifications.Remove(qualification);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "撤回资质申请", "member", qualification.Level.ToString(), ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}

/// <summary>
/// 护航任务。小单可直接接单；中单/大单须先报名，由中央工作委员会或派单人确认后派单；
/// 接单、派单都再次核对入会年限与违规记录，任务过程与争议全部留痕。
/// </summary>
[Route("api/tasks")]
public sealed class TasksController(
    ShuhengDbContext db, MemberContext context, AuditService audit, SequenceService sequence,
    NotificationService notifier) : ApiControllerBase
{
    /// <summary>
    /// 护航任务或接单资质：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? scope, [FromQuery] TaskStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        await ExpireOverdueAsync(ct);
        var member = await context.RequireMemberAsync(ct);
        var managed = await context.IsAdministrativeAsync(member.Id, ct);
        var query = db.EscortTasks.AsNoTracking().Include(t => t.Taker).Include(t => t.Dispatcher).AsQueryable();

        query = scope switch
        {
            "mine" => query.Where(t => t.TakerId == member.Id || t.DispatcherId == member.Id ||
                                       db.TaskEvents.Any(e => e.TaskId == t.Id && e.MemberId == member.Id &&
                                                              (e.Action == "报名接单" || e.Action == "Applied"))),
            "open" => query.Where(t => t.Status == TaskStatus.Open),
            _ => query.Where(t => t.Status == TaskStatus.Open || t.TakerId == member.Id ||
                                  t.DispatcherId == member.Id)
        };

        if (status is not null) query = query.Where(t => t.Status == status);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(t => t.Id).Skip(skip).Take(take)
            .Select(t => new
            {
                t.Id, t.Code, t.Title, t.Game, t.Category, t.RequiredLevel, t.Reward, t.Deposit,
                 t.Status, t.Deadline, t.CreatedAt,
                 taker = t.Taker != null ? t.Taker.DisplayName : null,
                 dispatcher = t.Dispatcher != null ? t.Dispatcher.DisplayName : null,
                 t.TakerId, t.DispatcherId,
                 canTake = member.Status == MemberStatus.Active && t.Status == TaskStatus.Open &&
                           t.TakerId == null && t.DispatcherId != member.Id &&
                           t.RequiredLevel == QualificationLevel.Small,
                 canApply = member.Status == MemberStatus.Active && t.Status == TaskStatus.Open &&
                            t.TakerId == null && t.DispatcherId != member.Id &&
                            t.RequiredLevel != QualificationLevel.Small &&
                            !db.TaskEvents.Any(e => e.TaskId == t.Id && e.MemberId == member.Id &&
                                                    (e.Action == "报名接单" || e.Action == "Applied")),
                 canManage = managed || t.DispatcherId == member.Id
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 护航任务或接单资质：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        await ExpireOverdueAsync(ct);
        var member = await context.RequireMemberAsync(ct);
        var task = await db.EscortTasks.AsNoTracking()
            .Include(t => t.Taker).Include(t => t.Dispatcher)
            .FirstOrDefaultAsync(t => t.Id == id, ct)
            ?? throw new KeyNotFoundException("任务不存在。");

        var events = await db.TaskEvents.AsNoTracking().Include(e => e.Member)
            .Where(e => e.TaskId == id).OrderBy(e => e.Id).ToListAsync(ct);

        var managed = await context.IsAdministrativeAsync(member.Id, ct);
        var isParticipant = task.DispatcherId == member.Id || task.TakerId == member.Id;
        if (!managed && !isParticipant && task.Status != TaskStatus.Open)
            throw new UnauthorizedAccessException("任务已不在公开招募中，仅当事人与管理员可查看。");
        // 旧版字段曾记为 Applied，兼容历史记录，避免同一个人重复报名。
        var alreadyApplied = events.Any(e => e.MemberId == member.Id && (e.Action == "报名接单" || e.Action == "Applied"));
        var qualified = await HasTaskQualificationAsync(member, task.RequiredLevel, ct);
        var beforeDeadline = task.Deadline > DateTime.UtcNow;

        return Ok(new
        {
            task.Id, task.Code, task.Title, task.Game, task.Category, task.Description, task.ClientName,
            task.RequiredLevel, task.Reward, task.Deposit, task.Status, task.Deadline, task.CreatedAt,
            task.StartedAt, task.CompletedAt, task.AcceptanceNote, task.Rating,
            taker = task.Taker?.DisplayName, task.TakerId,
            dispatcher = task.Dispatcher?.DisplayName, task.DispatcherId,
            canTake = qualified && beforeDeadline && task.Status == TaskStatus.Open && task.TakerId is null &&
                      task.DispatcherId != member.Id && task.RequiredLevel == QualificationLevel.Small,
            canApply = qualified && beforeDeadline && task.Status == TaskStatus.Open && task.TakerId is null &&
                       task.DispatcherId != member.Id && task.RequiredLevel != QualificationLevel.Small &&
                       !alreadyApplied,
            canManage = managed || task.DispatcherId == member.Id,
            applicants = events.Where(e => e.Action == "报名接单" || e.Action == "Applied")
                .Select(e => new { e.MemberId, name = e.Member?.DisplayName, e.Remark, e.CreatedAt }),
            events = events.Select(e => new
            {
                e.Id, e.Action, e.Remark, e.CreatedAt, by = e.Member?.DisplayName
            })
        });
    }

    /// <summary>
    /// 护航任务或接单资质：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(TaskCreateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可发布任务。");
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("任务标题不可为空。");
        if (string.IsNullOrWhiteSpace(request.Game)) throw new DomainRuleException("游戏名称不可为空。");
        if (request.Title.Trim().Length > 120) throw new DomainRuleException("任务标题不能超过 120 个字符。");
        if (request.Game.Trim().Length > 80) throw new DomainRuleException("游戏名称不能超过 80 个字符。");
        if (request.Reward < 0) throw new DomainRuleException("酬金不可为负数。");
        if (request.Deposit is not null && request.Deposit < 0) throw new DomainRuleException("押金不可为负数。");
        if (request.Deadline <= DateTime.UtcNow) throw new DomainRuleException("截止时间须晚于当前时间。");
        var expectedLevel = LevelForReward(request.Reward);
        if (request.RequiredLevel != expectedLevel)
            throw new DomainRuleException($"按酬金 {request.Reward:0.##} 元，任务应归类为 {expectedLevel} 级；请同步调整所需资质。");
        var expectedDeposit = DepositFor(request.Reward, request.RequiredLevel);
        if (request.Deposit is not null && Math.Abs(request.Deposit.Value - expectedDeposit) > 0.01m)
            throw new DomainRuleException($"{request.RequiredLevel}任务押金应为 {expectedDeposit:0.00} 元（大单按酬金10%且最高300元）。");

        var now = DateTime.UtcNow;
        var dayPrefix = $"RW-{now:yyyyMMdd}-";
        var existingCodes = await db.EscortTasks.AsNoTracking()
            .Where(t => t.Code.StartsWith(dayPrefix)).Select(t => t.Code).ToListAsync(ct);
        var existingSerial = existingCodes
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureDailyAtLeastAsync("RW", now, existingSerial, ct);
        var seq = await sequence.NextDailyAsync("RW", now, ct);
        var code = TaskCodeRules.Generate(now, seq);
        if (!code.Ok) throw new DomainRuleException(code.Error!);

        var task = new EscortTask
        {
            Code = code.Value!,
            Title = request.Title.Trim(),
            Game = request.Game.Trim(),
            Category = request.Category ?? "",
            Description = request.Description ?? "",
            ClientName = request.ClientName ?? "",
            RequiredLevel = request.RequiredLevel,
            Reward = request.Reward,
            Deposit = expectedDeposit,
            Deadline = request.Deadline.ToUniversalTime(),
            DispatcherId = member.Id,
            Status = TaskStatus.Open
        };

        task.Events.Add(new TaskEvent { MemberId = member.Id, Action = "发布", Remark = "任务发布于平台。" });
        db.EscortTasks.Add(task);
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "发布护航任务", "task", $"{task.Code} {task.Title}",
            ClientIp, ClientAgent, ct);
        return Ok(new { task.Id, task.Code });
    }

    /// <summary>
    /// 护航任务或接单资质：派单，校验承接人资质、席位与任务状态。
    /// </summary>
    [HttpPost("{id:int}/assign")]
    public async Task<IActionResult> Assign(int id, TaskAssignRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可办理任务派单。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.DispatcherId != actor.Id && !await context.IsAdministrativeAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("仅派单人或管理员可派单。");
        if (task.Status != TaskStatus.Open) throw new DomainRuleException("任务不在待接单状态。");
        if (task.Deadline < DateTime.UtcNow) throw new DomainRuleException("任务已过截止时间。");
        if (request.MemberId == task.DispatcherId) throw new DomainRuleException("不得将任务派给自己。");

        var taker = await db.Members.FirstOrDefaultAsync(m => m.Id == request.MemberId, ct)
                    ?? throw new DomainRuleException("会员不存在。");
        if (taker.Status != MemberStatus.Active) throw new DomainRuleException("承接人不是现任会员。");

        var qualification = await db.Qualifications.AsNoTracking()
            .Where(q => q.MemberId == taker.Id && q.Status == QualificationStatus.Approved)
            .OrderByDescending(q => q.Level)
            .FirstOrDefaultAsync(ct);

        if (qualification is null || qualification.Level < task.RequiredLevel)
            throw new DomainRuleException($"该会员资质不足以承接{task.RequiredLevel}级任务。");
        if (qualification.Level == QualificationLevel.Large && qualification.DepositStatus != "已缴" &&
            task.RequiredLevel == QualificationLevel.Large)
            throw new DomainRuleException("该会员大单押金未缴，不能承接大单。");
        await EnsureTaskEligibilityAsync(taker, task.RequiredLevel, ct);
        if (task.RequiredLevel != QualificationLevel.Small &&
            !task.Events.Any(e => e.MemberId == taker.Id && (e.Action == "报名接单" || e.Action == "Applied")))
            throw new DomainRuleException("中单、大单只能从已报名的候选人中派单。");

        task.TakerId = taker.Id;
        task.Status = TaskStatus.Assigned;
        task.Events.Add(new TaskEvent
        {
            MemberId = actor.Id, Action = "派单", Remark = $"派予 {taker.DisplayName}。{request.Note}"
        });

        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(taker.Id, "您有新的护航任务",
            $"{task.Code}「{task.Title}」已派给您，请于 {task.Deadline:yyyy-MM-dd HH:mm} 前完成。",
            NotificationType.Task, "task", task.Id, ct);

        await audit.WriteAsync(actor.Id, "派单", "task", task.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：接单，复核会龄、违规记录与任务等级。
    /// </summary>
    [HttpPost("{id:int}/take")]
    public async Task<IActionResult> Take(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可接单。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.Status != TaskStatus.Open) throw new DomainRuleException("任务已被承接或已关闭。");
        if (task.RequiredLevel != QualificationLevel.Small)
            throw new DomainRuleException("依纲要第八百七十六、八百七十七条，中单与大单应先行报名，由中央工作委员会审核后派单。");
        if (task.Deadline < DateTime.UtcNow) throw new DomainRuleException("任务已过截止时间，不能接单。");
        if (task.DispatcherId == member.Id) throw new DomainRuleException("不得承接自己发布的任务。");

        var qualification = await db.Qualifications.AsNoTracking()
            .Where(q => q.MemberId == member.Id && q.Status == QualificationStatus.Approved)
            .OrderByDescending(q => q.Level)
            .FirstOrDefaultAsync(ct);

        if (qualification is null)
            throw new DomainRuleException("尚未取得接单资质，请先提交资质申请。");
        if (qualification.Level < task.RequiredLevel)
            throw new DomainRuleException($"本任务要求{task.RequiredLevel}级资质，您的资质为{qualification.Level}级。");
        if (qualification.Level == QualificationLevel.Large && qualification.DepositStatus != "已缴" &&
            task.RequiredLevel == QualificationLevel.Large)
            throw new DomainRuleException("大单资质押金未缴，暂不得承接大单。");
        await EnsureTaskEligibilityAsync(member, task.RequiredLevel, ct);

        task.TakerId = member.Id;
        task.Status = TaskStatus.Assigned;
        task.Events.Add(new TaskEvent { MemberId = member.Id, Action = "接单", Remark = "会员自行接单。" });

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "接单", "task", task.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>中单、大单报名：只登记候选意愿，由中央工作委员会或派单人审核后通过派单确认。</summary>
    [HttpPost("{id:int}/apply")]
    public async Task<IActionResult> Apply(int id, TaskNoteRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可报名。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.Status != TaskStatus.Open) throw new DomainRuleException("任务已不在招募中。");
        if (task.RequiredLevel == QualificationLevel.Small)
            throw new DomainRuleException("小单可直接接单，无需报名审核。");
        if (task.Deadline < DateTime.UtcNow) throw new DomainRuleException("任务已过截止时间，不能报名。");
        if (task.DispatcherId == member.Id) throw new DomainRuleException("不得报名自己发布的任务。");
        if (task.Events.Any(e => e.MemberId == member.Id && (e.Action == "报名接单" || e.Action == "Applied")))
            throw new DomainRuleException("您已报名该任务，请等待审核。");

        var qualification = await db.Qualifications.AsNoTracking()
            .Where(q => q.MemberId == member.Id && q.Status == QualificationStatus.Approved)
            .OrderByDescending(q => q.Level).FirstOrDefaultAsync(ct);
        if (qualification is null || qualification.Level < task.RequiredLevel)
            throw new DomainRuleException($"本任务要求{task.RequiredLevel}级资质，请先取得相应资质。");
        await EnsureTaskEligibilityAsync(member, task.RequiredLevel, ct);

        task.Events.Add(new TaskEvent
        {
            MemberId = member.Id, Action = "报名接单",
            Remark = string.IsNullOrWhiteSpace(request.Note) ? "会员报名，等待审核派单。" : request.Note.Trim()
        });
        await db.SaveChangesAsync(ct);

        if (task.DispatcherId is not null)
            await notifier.SendAsync(task.DispatcherId.Value, "有会员报名护航任务",
                $"{task.Code}「{task.Title}」收到 {member.DisplayName} 的报名。",
                NotificationType.Task, "task", task.Id, ct);
        var committeeId = await db.OrgUnits.AsNoTracking()
            .Where(u => u.Code == "COMMITTEE" && u.IsActive).Select(u => (int?)u.Id).FirstOrDefaultAsync(ct);
        if (committeeId is not null)
            await notifier.NotifyOrgUnitAdminsAsync(committeeId.Value, "护航任务待审核派单",
                $"{task.Code}「{task.Title}」收到 {member.DisplayName} 的报名（{task.RequiredLevel}）。",
                NotificationType.Task, "task", task.Id, ct);
        await audit.WriteAsync(member.Id, "报名护航任务", "task", task.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：开始或启动，校验当前状态、主持人权限与前置条件。
    /// </summary>
    [HttpPost("{id:int}/start")]
    public async Task<IActionResult> Start(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可开工。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.TakerId != member.Id) throw new UnauthorizedAccessException("仅承接人可开工。");
        if (task.Status != TaskStatus.Assigned) throw new DomainRuleException("任务不在已派单状态。");
        if (task.Deadline < DateTime.UtcNow) throw new DomainRuleException("任务已过截止时间，不能开工。");

        task.Status = TaskStatus.InProgress;
        task.StartedAt = DateTime.UtcNow;
        task.Events.Add(new TaskEvent { MemberId = member.Id, Action = "开工", Remark = "" });
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：提交，校验当前阶段、材料完整性与重复提交。
    /// </summary>
    [HttpPost("{id:int}/submit")]
    public async Task<IActionResult> Submit(int id, TaskNoteRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可提交验收。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.TakerId != member.Id) throw new UnauthorizedAccessException("仅承接人可提交验收。");
        if (task.Status != TaskStatus.InProgress) throw new DomainRuleException("任务不在进行中。");
        if (task.Deadline < DateTime.UtcNow) throw new DomainRuleException("任务已过截止时间，不能提交验收；请与派单人协商。");
        if (string.IsNullOrWhiteSpace(request.Note)) throw new DomainRuleException("提交验收时请填写完成说明或凭证摘要。");

        task.Status = TaskStatus.Submitted;
        task.Events.Add(new TaskEvent { MemberId = member.Id, Action = "提交验收", Remark = request.Note.Trim() });
        await db.SaveChangesAsync(ct);

        if (task.DispatcherId is not null)
            await notifier.SendAsync(task.DispatcherId.Value, "任务待验收",
                $"{task.Code}「{task.Title}」已提交验收。", NotificationType.Task, "task", task.Id, ct);

        return Ok(new { ok = true });
    }

    /// <summary>兼容旧接口命名：complete 等价于提交验收，与 PHP 版路由保持一致。</summary>
    [HttpPost("{id:int}/complete")]
    public Task<IActionResult> Complete(int id, TaskNoteRequest request, CancellationToken ct) => Submit(id, request, ct);

    /// <summary>
    /// 退回已派单任务：承接人放弃或派单人/管理员调整人选后，任务回到待接单池，并记录退回原因。
    /// </summary>
    [HttpPost("{id:int}/release")]
    public async Task<IActionResult> Release(int id, TaskNoteRequest request, CancellationToken ct)
    {
        await ExpireOverdueAsync(ct);
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可退回任务。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.Status != TaskStatus.Assigned) throw new DomainRuleException("只有已派单任务可以退回。");
        if (task.TakerId != actor.Id && task.DispatcherId != actor.Id &&
            !await context.IsAdministrativeAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("仅承接人、派单人或管理员可退回该任务。");

        task.TakerId = null;
        task.Status = TaskStatus.Open;
        task.Events.Add(new TaskEvent
        {
            MemberId = actor.Id, Action = "退回", Remark = request.Note?.Trim() ?? ""
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "退回任务", "task", task.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：验收，记录评分与验收意见。
    /// </summary>
    [HttpPost("{id:int}/accept")]
    public async Task<IActionResult> Accept(int id, TaskAcceptRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可验收任务。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.DispatcherId != actor.Id && !await context.IsAdministrativeAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("仅派单人或管理员可验收。");
        if (task.Status is not (TaskStatus.Submitted or TaskStatus.Disputed))
            throw new DomainRuleException("任务尚未提交验收或处于争议中，不能直接验收。");
        if (request.Rating is < 0 or > 5) throw new DomainRuleException("评分应为 0 至 5。");
        if (string.IsNullOrWhiteSpace(request.Note)) throw new DomainRuleException("验收时请填写验收意见。");

        task.Status = TaskStatus.Accepted;
        task.CompletedAt = DateTime.UtcNow;
        task.AcceptanceNote = request.Note.Trim();
        task.Rating = request.Rating;
        task.Events.Add(new TaskEvent
        {
            MemberId = actor.Id, Action = "验收", Remark = $"评分 {request.Rating}。{request.Note}"
        });

        await db.SaveChangesAsync(ct);
        if (task.TakerId is not null)
            await notifier.SendAsync(task.TakerId.Value, "任务已验收",
                $"{task.Code}「{task.Title}」已验收，评分 {request.Rating}。", NotificationType.Task, "task", task.Id, ct);

        await audit.WriteAsync(actor.Id, "验收任务", "task", task.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：提出争议，进入争议状态并留痕。
    /// </summary>
    [HttpPost("{id:int}/dispute")]
    public async Task<IActionResult> Dispute(int id, TaskNoteRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可提出任务争议。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.TakerId != actor.Id && task.DispatcherId != actor.Id &&
            !await context.IsAdministrativeAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("仅当事人可提出争议。");
        if (task.Status is not (TaskStatus.Assigned or TaskStatus.InProgress or TaskStatus.Submitted))
            throw new DomainRuleException("仅已派单、进行中或待验收的任务可以提出争议。");
        if (string.IsNullOrWhiteSpace(request.Note)) throw new DomainRuleException("请说明争议事由。");

        task.Status = TaskStatus.Disputed;
        task.Events.Add(new TaskEvent { MemberId = actor.Id, Action = "提出争议", Remark = request.Note ?? "" });
        await db.SaveChangesAsync(ct);
        foreach (var target in new[] { task.DispatcherId, task.TakerId }
                     .Where(x => x is not null && x != actor.Id).Distinct())
            await notifier.SendAsync(target!.Value, "任务进入争议",
                $"{task.Code}「{task.Title}」被提出争议：{request.Note}", NotificationType.Task, "task", task.Id, ct);
        await audit.WriteAsync(actor.Id, "任务争议", "task", $"{task.Code}：{request.Note}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 护航任务或接单资质：撤回或取消，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, TaskNoteRequest request, CancellationToken ct)
    {
        var actor = await context.RequireMemberAsync(ct);
        if (actor.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可中止任务。");
        var task = await db.EscortTasks.Include(t => t.Events).FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new KeyNotFoundException("任务不存在。");

        if (task.DispatcherId != actor.Id && !await context.IsAdministrativeAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("仅派单人或管理员可中止任务。");
        if (task.Status is TaskStatus.Accepted or TaskStatus.Cancelled or TaskStatus.Expired)
            throw new DomainRuleException("已验收、已中止或已过期的任务不能再次中止。");
        if (string.IsNullOrWhiteSpace(request.Note)) throw new DomainRuleException("中止任务必须说明事由。");

        task.Status = TaskStatus.Cancelled;
        task.Events.Add(new TaskEvent { MemberId = actor.Id, Action = "中止", Remark = request.Note.Trim() });
        await db.SaveChangesAsync(ct);
        if (task.TakerId is not null && task.TakerId != actor.Id)
            await notifier.SendAsync(task.TakerId.Value, "任务已中止",
                $"{task.Code}「{task.Title}」已中止。{request.Note}", NotificationType.Task, "task", task.Id, ct);
        await audit.WriteAsync(actor.Id, "中止任务", "task", task.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>接单时再次核对纲要第八百七十三条的年限与违规记录，防止资质取得后出现新违规仍接单。</summary>
    private async Task EnsureTaskEligibilityAsync(Member member, QualificationLevel level, CancellationToken ct)
    {
        if (level == QualificationLevel.Small) return;
        var now = DateTime.UtcNow;
        var hasAnySanction = await db.DisciplineCases.AsNoTracking().AnyAsync(c =>
            c.SubjectMemberId == member.Id && c.SanctionType != SanctionType.None, ct);
        var recentCutoff = now.AddMonths(-2);
        var hasRecentSanction = await db.DisciplineCases.AsNoTracking().AnyAsync(c =>
            c.SubjectMemberId == member.Id && c.SanctionType != SanctionType.None &&
            (c.DecidedAt ?? c.CreatedAt) >= recentCutoff, ct);
        var error = QualificationRules.EligibilityError(level, member.JoinedAt, now, hasAnySanction, hasRecentSanction);
        if (error is not null) throw new DomainRuleException(error);
    }

    /// <summary>
    /// 详情页按钮的服务端投影。列表按钮可以乐观展示，但真正接单/报名仍必须再次走此校验。
    /// </summary>
    private async Task<bool> HasTaskQualificationAsync(Member member, QualificationLevel level, CancellationToken ct)
    {
        if (member.Status != MemberStatus.Active || level == QualificationLevel.None) return false;
        var qualification = await db.Qualifications.AsNoTracking()
            .Where(q => q.MemberId == member.Id && q.Status == QualificationStatus.Approved)
            .OrderByDescending(q => q.Level).ThenByDescending(q => q.Id)
            .FirstOrDefaultAsync(ct);
        if (qualification is null || qualification.Level < level) return false;
        if (level == QualificationLevel.Large && qualification.DepositStatus != "已缴") return false;

        var now = DateTime.UtcNow;
        var hasAnySanction = await db.DisciplineCases.AsNoTracking().AnyAsync(c =>
            c.SubjectMemberId == member.Id && c.SanctionType != SanctionType.None, ct);
        var recentCutoff = now.AddMonths(-2);
        var hasRecentSanction = await db.DisciplineCases.AsNoTracking().AnyAsync(c =>
            c.SubjectMemberId == member.Id && c.SanctionType != SanctionType.None &&
            (c.DecidedAt ?? c.CreatedAt) >= recentCutoff, ct);
        return QualificationRules.EligibilityError(level, member.JoinedAt, now, hasAnySanction, hasRecentSanction) is null;
    }

    /// <summary>纲要按酬金确定小/中/大单；一千元边界按更高等级处理，避免低估押金与审核强度。</summary>
    private static QualificationLevel LevelForReward(decimal reward) =>
        reward < 300m ? QualificationLevel.Small : reward < 1000m ? QualificationLevel.Medium : QualificationLevel.Large;

    /// <summary>大单押金为酬金 10%，最高 300 元；小单/中单为零。</summary>
    private static decimal DepositFor(decimal reward, QualificationLevel level) =>
        level == QualificationLevel.Large ? Math.Round(Math.Min(reward * 0.10m, 300m), 2) : 0m;

    /// <summary>将超过截止时间且仍未完成的任务置为过期，避免长期停留在待接单/已派单/进行中。</summary>
    private async Task ExpireOverdueAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var expired = await db.EscortTasks.Include(t => t.Events)
            .Where(t => t.Deadline < now &&
                        (t.Status == TaskStatus.Open || t.Status == TaskStatus.Assigned ||
                         t.Status == TaskStatus.InProgress))
            .ToListAsync(ct);
        if (expired.Count == 0) return;

        foreach (var task in expired)
        {
            task.Status = TaskStatus.Expired;
            var actorId = task.DispatcherId ?? task.TakerId;
            if (actorId is not null)
            {
                task.Events.Add(new TaskEvent
                {
                    MemberId = actorId.Value,
                    Action = "系统置为过期",
                    Remark = "已过截止时间且未提交验收，系统自动置为过期。"
                });
            }
        }
        await db.SaveChangesAsync(ct);
        foreach (var task in expired)
        {
            foreach (var target in new[] { task.DispatcherId, task.TakerId }
                         .Where(x => x is not null).Distinct())
                await notifier.SendAsync(target!.Value, "任务已过期",
                    $"{task.Code}「{task.Title}」已过截止时间，系统置为过期。",
                    NotificationType.Task, "task", task.Id, ct);
        }
    }
}
