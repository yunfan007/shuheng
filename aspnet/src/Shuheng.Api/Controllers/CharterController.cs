using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

/// <summary>办理的是每个环节的凭证，不以台账替代投票、司法裁决或资金划付。</summary>
public sealed class CharterController(ShuhengDbContext db, MemberContext current, AuditService audit,
    TimeProvider clock) : ApiControllerBase
{
    public sealed record Chapter(int Id, string Title, int First, string[] Articles, string View,
        string[] Roles, string[] Fields, string[] Stages);
    public sealed record Register(int Chapter, int Article, string Subject, string[] Fields, int Severity, long? Known);
    public sealed record Decision(int Revision, string Action, string Note);
    private static readonly Chapter[] Chapters = Load();
    private static Chapter[] Load()
    {
        using var stream = typeof(CharterController).Assembly.GetManifestResourceStream("charter.json")!;
        return JsonSerializer.Deserialize<Chapter[]>(stream, JsonSerializerOptions.Web)!;
    }

    private async Task<(int Me, int[] Queue)> Access(CancellationToken ct)
    {
        var me = await current.RequireMemberAsync(ct);
        if (me.Status != MemberStatus.Active) throw new UnauthorizedAccessException("仅限在册会员办理。");
        var roles = await current.ActiveAppointments(me.Id).Select(a => a.Role!.Code).ToListAsync(ct);
        var bureau = roles.Contains("FOUNDER") || roles.Contains("VICE_FOUNDER");
        return (me.Id, Chapters.Where(c => bureau || c.Roles.Any(roles.Contains)).Select(c => c.Id).ToArray());
    }

    [HttpGet]
    public async Task<IActionResult> Catalog(CancellationToken ct)
    {
        var (_, queue) = await Access(ct);
        return Ok(new { chapters = Chapters, queue });
    }

    [HttpGet("records")]
    public async Task<IActionResult> List(int page = 1, string scope = "mine", int chapter = 0, CancellationToken ct = default)
    {
        var (me, queue) = await Access(ct);
        var q = db.CharterRecords.AsNoTracking();
        if (scope == "mine") q = q.Where(r => r.ApplicantId == me);
        else
        {
            q = q.Where(r => r.ApplicantId != me && queue.Contains(r.Chapter));
            if (scope != "handled") q = q.Where(r => r.State == "Open");
        }
        if (chapter > 0) q = q.Where(r => r.Chapter == chapter);
        var total = await q.CountAsync(ct);
        var (skip, take, number, _) = Paging.Normalize(page, 15);
        var items = await q.OrderByDescending(r => r.Id).Skip(skip).Take(take)
            .Select(r => new { r.Id, r.Chapter, r.Article, r.Subject, r.Stage, r.State, r.Created, r.Due }).ToListAsync(ct);
        return Ok(new { items, total, page = number, pages = (total + 14) / 15 });
    }

    [HttpGet("records/{id:int}")]
    public async Task<IActionResult> Show(int id, CancellationToken ct)
    {
        var (me, queue) = await Access(ct);
        var r = await db.CharterRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id &&
            (r.ApplicantId == me || queue.Contains(r.Chapter)), ct) ?? throw new KeyNotFoundException("记录不存在。");
        var events = await db.CharterEvents.AsNoTracking().Where(e => e.RecordId == id).OrderBy(e => e.Id).ToListAsync(ct);
        return Ok(new { r.Id, r.Chapter, r.Article, r.Subject, fields = JsonSerializer.Deserialize<string[]>(r.FieldsJson) ?? [],
            r.Stage, r.State, r.Revision, r.Created, r.Due, r.Severity, r.Known, r.Extended, r.ApplicantId,
            mine = r.ApplicantId == me, events });
    }

    // Unix 秒用于跨端交换。工作日以北京时间计，周末顺延，不臆测节假日及调休。
    private static long Workdays(long start, int days)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(start).ToOffset(TimeSpan.FromHours(8));
        while (days > 0)
        {
            at = at.AddDays(1);
            if (at.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days--;
        }
        return at.ToUnixTimeSeconds();
    }

    [HttpPost("records")]
    public async Task<IActionResult> Store(Register input, CancellationToken ct)
    {
        var (me, _) = await Access(ct);
        var c = Chapters.SingleOrDefault(x => x.Id == input.Chapter);
        if (c == null || input.Article < c.First || input.Article >= c.First + c.Articles.Length)
            throw new DomainRuleException("请选择本章的有效条款。");
        // 请求体缺字段时模型绑定可能给出 null；必须先判空再读长度，避免把格式错误变成 500。
        var fields = input.Fields ?? [];
        if (string.IsNullOrWhiteSpace(input.Subject) || input.Subject.Length > 120 || fields.Length != c.Fields.Length ||
            fields.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 1000))
            throw new DomainRuleException("请填写主题和本章全部字段，每项不超过 1000 字。");
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var r = new CharterRecord { ApplicantId = me, Chapter = c.Id, Article = input.Article, Subject = input.Subject.Trim(),
            FieldsJson = JsonSerializer.Serialize(fields.Select(f => f.Trim())), Created = now };
        var label = "登记";
        if (c.Id == 71)
        {
            if (input.Severity is < 1 or > 3 || input.Known is not long known || known <= 0 || known > now)
                throw new DomainRuleException("请选择事故等级并填写不晚于当前的知悉时间。");
            // 1292 条：迟报仍须受理，不能因为超时而阻止首报。
            r.Known = known;
            r.Severity = input.Severity;
            r.Due = Workdays(now, r.Severity == 1 ? 5 : 10);
            label = r.Severity == 3 ? "即时首报（核对时差）" : now > known + (r.Severity == 1 ? 86400 : 7200) ? "首报超时" : "首报";
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.CharterRecords.Add(r);
        await db.SaveChangesAsync(ct);
        await Record(r, me, label, "", now, ct);
        await tx.CommitAsync(ct);
        return Ok(new { r.Id });
    }

    [HttpPost("records/{id:int}/actions")]
    public async Task<IActionResult> Act(int id, Decision input, CancellationToken ct)
    {
        var (me, queue) = await Access(ct);
        var r = await db.CharterRecords.SingleOrDefaultAsync(r => r.Id == id &&
            (r.ApplicantId == me || queue.Contains(r.Chapter)), ct) ?? throw new KeyNotFoundException("记录不存在。");
        if (r.Revision != input.Revision) throw new DbUpdateConcurrencyException();
        if (r.State != "Open" || string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 2000)
            throw new DomainRuleException("仅能操作在办记录，请填写凭证或理由（最多 2000 字）。");
        var mine = r.ApplicantId == me;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var c = Chapters[r.Chapter - 1];
        string label;
        switch (input.Action)
        {
            case "supplement": label = "补充材料"; break;
            case "withdraw" when mine && r.Stage == 0 && r.Chapter != 71:
                label = "撤回"; r.State = "Withdrawn"; break;
            case "reject" when !mine && r.Chapter != 71:
                label = "退结"; r.State = "Rejected"; break;
            case "extend" when !mine && r.Chapter == 71 && r.Stage < 2 && !r.Extended && r.Due >= now:
                label = "调查延期十日"; r.Due += 864000; r.Extended = true; break;
            case "advance" when !mine:
                label = c.Stages[r.Stage++];
                if (r.Stage == c.Stages.Length) r.State = "Closed";
                // 1296、1297 条：报告送达后才重新起算整改计划期限。
                if (r.Chapter == 71 && r.Stage >= 2) r.Due = r.Stage == 2 ? Workdays(now, 3) : null;
                break;
            default: throw new UnauthorizedAccessException("本人须回避，或此环节不允许该操作。");
        }
        r.Revision++;
        await Record(r, me, label, input.Note.Trim(), now, ct);
        return Ok(new { r.Id, r.Revision });
    }

    private async Task Record(CharterRecord r, int me, string label, string note, long at, CancellationToken ct)
    {
        db.CharterEvents.Add(new CharterEvent { RecordId = r.Id, ActorId = me, Label = label, Note = note, At = at });
        if (me != r.ApplicantId)
            db.Notifications.Add(new Notification { MemberId = r.ApplicantId, Type = NotificationType.System,
                Title = "纲要履办进度", Content = $"登记 #{r.Id}：{label}", RelatedType = "Charter", RelatedId = r.Id });
        // AuditService 的一次 SaveChanges 将并发令牌、通知、事件一同提交，不把材料写入通用日志。
        await audit.WriteAsync(me, "charter.record", "Charter", $"#{r.Id} 第{r.Article}条 {label}", ClientIp, ClientAgent, ct);
    }
}
