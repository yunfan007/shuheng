// ─────────────────────────────────────────────────────────────
// 文件：BookNumbersController.cs
// 说明：书籍号编定。按语种、内容分类和年度生成九位书籍号，流水持久化并按既有最大序号校准；截止时间按工作日计算；作废后号码不复用。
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

namespace Shuheng.Api.Controllers;

public sealed record BookNumberAllocateRequest(int LanguageCode, int ContentCode, string Title,
    string? Language, string? Category, int WordCount, int FirstPrintYear, int ApplicantOrgUnitId,
    string? Note);

[Route("api/book-numbers")]
/// <summary>
/// 书籍号编定。按语种、内容分类和年度生成九位书籍号，流水持久化并按既有最大序号校准；截止时间按工作日计算；作废后号码不复用。
/// </summary>
public sealed class BookNumbersController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit,
    SequenceService sequence,
    OrgHierarchyService hierarchy) : ApiControllerBase
{
    /// <summary>
    /// 书籍号：列出代码表，供编号与分类选择。
    /// </summary>
    [HttpGet("codes")]
    public async Task<IActionResult> Codes(CancellationToken ct)
    {
        await context.RequireMemberAsync(ct);
        var items = await db.CodeTableEntries.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.TableType).ThenBy(c => c.Code)
            .Select(c => new { c.Id, c.TableType, c.Code, c.Label, c.Description })
            .ToListAsync(ct);

        return Ok(new
        {
            languages = items.Where(c => c.TableType == CodeTableType.Language),
            contents = items.Where(c => c.TableType == CodeTableType.Content)
        });
    }

    /// <summary>
    /// 书籍号：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] BookNumberStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var query = db.BookNumbers.AsNoTracking()
            .Include(b => b.Applicant).Include(b => b.ApplicantOrgUnit).AsQueryable();

        if (!isAdmin)
        {
            var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
            // 书籍号申请含书名、字数、备注与申请人信息，普通会员不得浏览全库。
            query = query.Where(b => b.ApplicantMemberId == member.Id || managed.Contains(b.ApplicantOrgUnitId));
        }

        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(b => b.Number.Contains(q) || b.Title.Contains(q));
        if (status is not null) query = query.Where(b => b.Status == status);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var items = await query.OrderByDescending(b => b.Id).Skip(skip).Take(take)
            .Select(b => new
            {
                b.Id, b.Number, b.Title, b.Language, b.Category, b.WordCount, b.FirstPrintYear,
                b.Status, b.AllocatedAt, b.Deadline, b.Note,
                applicant = b.Applicant!.DisplayName,
                orgUnit = b.ApplicantOrgUnit!.Name,
                overdue = b.Status == BookNumberStatus.Allocated && b.Deadline < DateTime.UtcNow
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 书籍号：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var item = await db.BookNumbers.AsNoTracking()
            .Include(b => b.Applicant).Include(b => b.ApplicantOrgUnit)
            .FirstOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new KeyNotFoundException("书籍号不存在。");

        if (!await context.IsAdministrativeAsync(member.Id, ct) &&
            item.ApplicantMemberId != member.Id &&
            !await context.CanManageAsync(member.Id, item.ApplicantOrgUnitId, ct))
            throw new UnauthorizedAccessException("无权查看该书籍号申请。");

        return Ok(new
        {
            item.Id, item.Number, item.Title, item.LanguageCode, item.ContentCode, item.Language,
            item.Category, item.WordCount, item.FirstPrintYear, item.Status, item.AllocatedAt,
            item.Deadline, item.Note,
            applicant = item.Applicant?.DisplayName,
            orgUnit = item.ApplicantOrgUnit?.Name,
            composition = $"{item.LanguageCode}｜{item.ContentCode:00}－{item.Year % 100:00}{item.Serial:000}"
        });
    }

    /// <summary>
    /// 书籍号：分配编号，校验年度、代码与流水上限。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Allocate(BookNumberAllocateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!await context.CanManageAsync(member.Id, request.ApplicantOrgUnitId, ct) &&
            !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("仅本机关管理员可申请书籍号。");

        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("书名不可为空。");
        if (request.WordCount <= 0) throw new DomainRuleException("字数必须大于零。");
        var currentYear = DateTime.UtcNow.Year;
        if (request.FirstPrintYear != 0 && (request.FirstPrintYear < 1900 || request.FirstPrintYear > currentYear + 1))
            throw new DomainRuleException("首印年份不合法。");
        var orgUnit = await db.OrgUnits.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == request.ApplicantOrgUnitId, ct)
            ?? throw new DomainRuleException("申请机关不存在。");
        if (!orgUnit.IsActive) throw new DomainRuleException("申请机关已停用。");
        if (orgUnit.Type.IsGovernanceBody())
            throw new DomainRuleException("大会、常委会与审计席不编定书籍号；请选择常设业务机关。");

        var codes = await db.CodeTableEntries.AsNoTracking().Where(c => c.IsActive)
            .Select(c => new { c.Code, c.TableType, c.Label }).ToListAsync(ct);

        var registered = codes.Select(c => (c.Code, c.TableType == CodeTableType.Language));
        var check = BookNumberRules.EnsureCodesRegistered(request.LanguageCode, request.ContentCode, registered);
        if (!check.Ok) throw new DomainRuleException(check.Error!);

        var year = DateTime.UtcNow.Year;
        // 用持久化流水而非「读取现有最大值 +1」，避免并发申请在唯一索引上撞号；
        // 先以现有最大序号校准流水，兼容种子数据与旧库。
        var existingMax = await db.BookNumbers.AsNoTracking()
            .Where(b => b.LanguageCode == request.LanguageCode && b.ContentCode == request.ContentCode &&
                        b.Year == year)
            .Select(b => (int?)b.Serial)
            .MaxAsync(ct) ?? 0;
        await sequence.EnsureAtLeastAsync($"BN-{request.LanguageCode}-{request.ContentCode}", year, existingMax, ct);
        var serialText = await sequence.NextAsync($"BN-{request.LanguageCode}-{request.ContentCode}", year, ct);
        var serial = int.Parse(serialText.Split('-')[^1]);
        if (serial > 999) throw new DomainRuleException("该语种与内容分类本年度的书籍号已经用尽。");
        var formatted = BookNumberRules.Format(request.LanguageCode, request.ContentCode, year, serial);
        if (!formatted.Ok) throw new DomainRuleException(formatted.Error!);

        var language = codes.First(c => c.Code == request.LanguageCode && c.TableType == CodeTableType.Language);
        var content = codes.First(c => c.Code == request.ContentCode && c.TableType == CodeTableType.Content);

        var slaText = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "book.sla_workdays").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var slaDays = int.TryParse(slaText, out var configuredSla) && configuredSla is > 0 and <= 3650
            ? configuredSla
            : GovernanceDefaults.BookNumberSlaWorkdays;

        var bookNumber = new BookNumber
        {
            Number = formatted.Value!,
            LanguageCode = request.LanguageCode,
            ContentCode = request.ContentCode,
            Year = year,
            Serial = serial,
            Title = request.Title,
            Language = request.Language ?? language.Label,
            Category = request.Category ?? content.Label,
            WordCount = request.WordCount,
            FirstPrintYear = request.FirstPrintYear == 0 ? year : request.FirstPrintYear,
            ApplicantOrgUnitId = request.ApplicantOrgUnitId,
            ApplicantMemberId = member.Id,
            Note = request.Note ?? "",
            AllocatedAt = DateTime.UtcNow,
            // 配置项写明是工作日，不能按自然日顺延。
            Deadline = WorkdayCalculator.AddWorkdays(DateTime.UtcNow, slaDays)
        };

        db.BookNumbers.Add(bookNumber);
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "编定书籍号", "admin",
            $"{bookNumber.Number}《{bookNumber.Title}》", ClientIp, ClientAgent, ct);

        return Ok(new
        {
            bookNumber.Id, bookNumber.Number,
            composition = $"{language.Label} · {content.Label}",
            bookNumber.Deadline
        });
    }

    /// <summary>
    /// 书籍号：标记打印，记录时间与操作人。
    /// </summary>
    [HttpPost("{id:int}/print")]
    public async Task<IActionResult> MarkPrinted(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var bookNumber = await db.BookNumbers.FirstOrDefaultAsync(b => b.Id == id, ct)
                         ?? throw new KeyNotFoundException("书籍号不存在。");

        if (!await context.CanManageAsync(member.Id, bookNumber.ApplicantOrgUnitId, ct) &&
            !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("仅申请机关可登记编印。");

        if (bookNumber.Status == BookNumberStatus.Voided) throw new DomainRuleException("已作废之号不得使用。");
        if (bookNumber.Status == BookNumberStatus.Printed) throw new DomainRuleException("该书籍号已登记编印，不能重复登记。");

        bookNumber.Status = BookNumberStatus.Printed;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "登记编印", "admin", bookNumber.Number, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 书籍号：作废，号码保留且不得复用。
    /// </summary>
    [HttpPost("{id:int}/void")]
    public async Task<IActionResult> Void(int id, [FromBody] HolderActionRequest? request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var bookNumber = await db.BookNumbers.FirstOrDefaultAsync(b => b.Id == id, ct)
                         ?? throw new KeyNotFoundException("书籍号不存在。");

        if (bookNumber.Status == BookNumberStatus.Printed)
            throw new DomainRuleException("已编印之号不得作废；如有错误应另行处理并记入档案。");
        if (bookNumber.Status == BookNumberStatus.Voided)
            throw new DomainRuleException("该书籍号已作废，不能重复作废。");
        if (string.IsNullOrWhiteSpace(request?.Reason))
            throw new DomainRuleException("作废书籍号必须填写作废理由。");

        bookNumber.Status = BookNumberStatus.Voided;
        bookNumber.Note = $"{bookNumber.Note} 作废：{request?.Reason}".Trim();
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(actor.Id, "作废书籍号", "admin", bookNumber.Number, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}



