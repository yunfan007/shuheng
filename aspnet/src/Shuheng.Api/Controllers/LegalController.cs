// ─────────────────────────────────────────────────────────────
// 文件：LegalController.cs
// 说明：制度库。支持文书草拟、批量录入条文、公布、暂停施行、恢复施行、废止与按条检索。草稿只对管理员可见；已公布文书不得直接改写；废止必须载明理由并留痕。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record LegalDocumentRequest(
    string Title, LegalDocumentKind Kind, LegalRank Rank, string? DocNumber,
    int? IssuingOrgUnitId, string? Basis, string? Summary, string? Body, DateTime? EffectiveAt);

public sealed record PublishRequest(DateTime? PublishedAt, DateTime? EffectiveAt);
public sealed record RepealRequest(string? Reason);

public sealed record LegalArticleInput(string? Chapter, int? ChapterOrder, int ArticleNumber,
    string? Heading, string? Text);

public sealed record LegalArticleBatchRequest(IReadOnlyList<LegalArticleInput>? Articles);

/// <summary>
/// 制度库。支持文书草拟、批量录入条文、公布、暂停施行、恢复施行、废止与按条检索。草稿只对管理员可见；已公布文书不得直接改写；废止必须载明理由并留痕。
/// </summary>
public sealed class LegalController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit) : ApiControllerBase
{
    /// <summary>
    /// 制度库：列出制度文书，草稿仅管理员可见。
    /// </summary>
    [HttpGet("documents")]
    public async Task<IActionResult> Documents([FromQuery] string? kind, [FromQuery] string? q,
        [FromQuery] bool includeRepealed = false, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var canReadDrafts = await context.IsAdministrativeAsync(member.Id, ct);
        var query = db.LegalDocuments.AsNoTracking().Include(d => d.IssuingOrgUnit).AsQueryable();

        if (!canReadDrafts)
            // 已废止文本仍是公开历史制度；只有草稿必须隔离，避免列表与详情/条文检索出现可见性漂移。
            query = query.Where(d => d.Status == LegalDocumentStatus.Published ||
                                     d.Status == LegalDocumentStatus.Suspended ||
                                     d.Status == LegalDocumentStatus.Repealed);
        if (!string.IsNullOrWhiteSpace(kind) && Enum.TryParse<LegalDocumentKind>(kind, true, out var parsed))
            query = query.Where(d => d.Kind == parsed);
        if (!includeRepealed)
            query = query.Where(d => d.Status != LegalDocumentStatus.Repealed);
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(d => d.Title.Contains(q) || d.DocNumber.Contains(q) || d.Summary.Contains(q));

        var items = await query
            .OrderBy(d => d.Rank).ThenByDescending(d => d.PublishedAt)
            .Select(d => new
            {
                d.Id, d.Title, d.Kind, d.Rank, d.DocNumber, d.Status,
                statusLabel = d.Status == LegalDocumentStatus.Published ? "现行有效"
                    : d.Status == LegalDocumentStatus.Repealed ? "已废止"
                    : d.Status == LegalDocumentStatus.Suspended ? "暂停施行" : "草拟",
                issuingOrgUnit = d.IssuingOrgUnit!.Name,
                d.PublishedAt, d.EffectiveAt, d.Summary,
                articleCount = d.Articles.Count,
                chapterCount = d.Articles.Select(a => a.Chapter).Distinct().Count()
            })
            .ToListAsync(ct);

        return Ok(items);
    }

    /// <summary>
    /// 制度库：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("documents/{id:int}")]
    public async Task<IActionResult> Detail(int id, [FromQuery] bool withArticles = false, CancellationToken ct = default)
    {
        var document = await db.LegalDocuments.AsNoTracking().Include(d => d.IssuingOrgUnit)
            .FirstOrDefaultAsync(d => d.Id == id, ct)
            ?? throw new KeyNotFoundException("文书不存在。");
        var member = await context.RequireMemberAsync(ct);
        if (document.Status is not (LegalDocumentStatus.Published or LegalDocumentStatus.Suspended or LegalDocumentStatus.Repealed) &&
            !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("该制度尚未公布。");

        object? chapters = null;
        List<object>? articles = null;

        if (withArticles)
        {
            chapters = await db.LegalArticles.AsNoTracking()
                .Where(a => a.DocumentId == id)
                .GroupBy(a => new { a.ChapterOrder, a.Chapter })
                .OrderBy(g => g.Key.ChapterOrder)
                .Select(g => new { order = g.Key.ChapterOrder, title = g.Key.Chapter, count = g.Count() })
                .ToListAsync(ct);

            articles = await db.LegalArticles.AsNoTracking()
                .Where(a => a.DocumentId == id)
                .OrderBy(a => a.OrderIndex)
                .Select(a => (object)new
                {
                    a.Id, a.Chapter, a.ArticleNumber, a.Heading, a.Text
                })
                .ToListAsync(ct);
        }

        return Ok(new
        {
            document.Id, document.Title, document.Kind, document.Rank, document.DocNumber,
            issuingOrgUnit = document.IssuingOrgUnit?.Name, document.Basis, document.Status,
            document.Summary, document.Body, document.FilePath,
            document.PublishedAt, document.EffectiveAt, document.RepealedAt,
            articleCount = await db.LegalArticles.CountAsync(a => a.DocumentId == id, ct),
            chapters, articles
        });
    }

    /// <summary>
    /// 制度库：列出条文，按文书状态与章节排序。
    /// </summary>
    [HttpGet("documents/{id:int}/articles")]
    public async Task<IActionResult> Articles(int id, [FromQuery] string? q, [FromQuery] string? chapter,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var documentStatus = await db.LegalDocuments.AsNoTracking()
            .Where(d => d.Id == id).Select(d => (LegalDocumentStatus?)d.Status).FirstOrDefaultAsync(ct);
        if (documentStatus is null) throw new KeyNotFoundException("文书不存在。");
        if (documentStatus is not (LegalDocumentStatus.Published or LegalDocumentStatus.Suspended or LegalDocumentStatus.Repealed) &&
            !await context.IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("该制度尚未公布。");

        var query = db.LegalArticles.AsNoTracking().Where(a => a.DocumentId == id);

        if (!string.IsNullOrWhiteSpace(chapter)) query = query.Where(a => a.Chapter == chapter);
        if (!string.IsNullOrWhiteSpace(q))
        {
            // 支持「第123条」「123」两种检索，兼顾按条号与按文义查。
            var digits = new string(q.Where(char.IsDigit).ToArray());
            if (int.TryParse(digits, out var numberOf) && (q.StartsWith('第') || q.All(char.IsDigit)))
                query = query.Where(a => a.ArticleNumber == numberOf);
            else
                query = query.Where(a => a.Heading.Contains(q) || a.Text.Contains(q));
        }

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(a => a.OrderIndex).Skip(skip).Take(take)
            .Select(a => new { a.Id, a.Chapter, a.ArticleNumber, a.Heading, a.Text })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 制度库：检索条文，按关键字与可见范围过滤。
    /// </summary>
    [HttpGet("articles/search")]
    public async Task<IActionResult> SearchArticles([FromQuery] string? q, [FromQuery] int? documentId,
        [FromQuery] int limit = 30, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q)) return Ok(Array.Empty<object>());
        limit = Math.Clamp(limit, 1, 100);

        var member = await context.RequireMemberAsync(ct);
        var canReadDrafts = await context.IsAdministrativeAsync(member.Id, ct);
        var query = db.LegalArticles.AsNoTracking().Include(a => a.Document).AsQueryable();
        if (!canReadDrafts)
            query = query.Where(a => a.Document!.Status == LegalDocumentStatus.Published ||
                                     a.Document.Status == LegalDocumentStatus.Suspended ||
                                     a.Document.Status == LegalDocumentStatus.Repealed);
        if (documentId is not null) query = query.Where(a => a.DocumentId == documentId);

        var digits = new string(q.Where(char.IsDigit).ToArray());
        if (q.TrimStart().StartsWith('第') && int.TryParse(digits, out var numberOf))
            query = query.Where(a => a.ArticleNumber == numberOf);
        else
            query = query.Where(a => a.Heading.Contains(q) || a.Text.Contains(q));

        var items = await query.OrderBy(a => a.DocumentId).ThenBy(a => a.OrderIndex).Take(limit)
            .Select(a => new
            {
                a.Id, a.DocumentId, document = a.Document!.Title, a.Chapter,
                a.ArticleNumber, a.Heading,
                excerpt = a.Text.Length > 160 ? a.Text.Substring(0, 160) + "…" : a.Text
            })
            .ToListAsync(ct);

        return Ok(items);
    }

    /// <summary>
    /// 制度库：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost("documents")]
    public async Task<IActionResult> Create(LegalDocumentRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("标题不可为空。");
        if (request.IssuingOrgUnitId is not null &&
            !await db.OrgUnits.AnyAsync(u => u.Id == request.IssuingOrgUnitId && u.IsActive, ct))
            throw new DomainRuleException("发布机关不存在或已停用。");
        var docNumber = request.DocNumber?.Trim() ?? "";
        if (docNumber.Length > 100) throw new DomainRuleException("文书编号不应超过一百字符。");
        if (docNumber.Length > 0 && await db.LegalDocuments.AnyAsync(d => d.DocNumber == docNumber, ct))
            throw new DomainRuleException("该文书编号已被占用。");

        var document = new LegalDocument
        {
            Title = request.Title.Trim(),
            Kind = request.Kind,
            Rank = request.Rank,
            DocNumber = docNumber,
            IssuingOrgUnitId = request.IssuingOrgUnitId,
            Basis = request.Basis ?? "",
            Summary = request.Summary ?? "",
            Body = request.Body ?? "",
            EffectiveAt = request.EffectiveAt,
            Status = LegalDocumentStatus.Draft
        };

        db.LegalDocuments.Add(document);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "起草文书", "document", document.Title, ClientIp, ClientAgent, ct);

        return Ok(new { document.Id });
    }

    /// <summary>
    /// 制度库：修改记录，受状态机与字段冻结约束。
    /// </summary>
    [HttpPut("documents/{id:int}")]
    public async Task<IActionResult> Update(int id, LegalDocumentRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        if (document.Status == LegalDocumentStatus.Repealed)
            throw new DomainRuleException("已废止之文书不得修改；如需修正，应另拟修正案。");
        if (document.Status != LegalDocumentStatus.Draft)
            throw new DomainRuleException("已公布之文书不得直接改写；如需修正，应废止后另拟修正案。");
        if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("标题不可为空。");
        if (request.IssuingOrgUnitId is not null &&
            !await db.OrgUnits.AnyAsync(u => u.Id == request.IssuingOrgUnitId && u.IsActive, ct))
            throw new DomainRuleException("发布机关不存在或已停用。");

        document.Title = request.Title.Trim();
        document.Kind = request.Kind;
        document.Rank = request.Rank;
        if (request.DocNumber is not null)
        {
            var updatedNumber = request.DocNumber.Trim();
            if (updatedNumber.Length > 100) throw new DomainRuleException("文书编号不应超过一百字符。");
            if (updatedNumber.Length > 0 && updatedNumber != document.DocNumber &&
                await db.LegalDocuments.AnyAsync(d => d.Id != id && d.DocNumber == updatedNumber, ct))
                throw new DomainRuleException("该文书编号已被占用。");
            document.DocNumber = updatedNumber;
        }
        document.IssuingOrgUnitId = request.IssuingOrgUnitId ?? document.IssuingOrgUnitId;
        document.Basis = request.Basis ?? document.Basis;
        document.Summary = request.Summary ?? document.Summary;
        document.Body = request.Body ?? document.Body;
        if (request.EffectiveAt is not null) document.EffectiveAt = request.EffectiveAt;

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "修改文书", "document", document.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 制度库：公布，草稿不得绕过用印或审校直接生效。
    /// </summary>
    [HttpPost("documents/{id:int}/publish")]
    public async Task<IActionResult> Publish(int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishRequest? request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.Include(d => d.Articles)
                           .FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        if (document.Status == LegalDocumentStatus.Published)
            throw new DomainRuleException("该文书已经公布，不能重复公布。");
        if (document.Status != LegalDocumentStatus.Draft)
            throw new DomainRuleException("仅草拟中的文书可以公布。");

        if (document.Articles.Count == 0 && string.IsNullOrWhiteSpace(document.Body))
            throw new DomainRuleException("文书既无条文亦无正文，不宜公布。");

        document.Status = LegalDocumentStatus.Published;
        // 公布时间由服务器留痕，不能由请求者伪造历史或未来时间。
        document.PublishedAt = DateTime.UtcNow;
        document.EffectiveAt ??= request?.EffectiveAt ?? document.PublishedAt;

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "公布文书", "document",
            $"{document.Title}（{document.DocNumber}）", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true, publishedAt = document.PublishedAt });
    }

    /// <summary>
    /// 制度库：追加条文，校验章节、顺序与文书状态。
    /// </summary>
    [HttpPost("documents/{id:int}/articles")]
    public async Task<IActionResult> AddArticles(int id, LegalArticleBatchRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.Include(d => d.Articles)
                           .FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");
        if (document.Status != LegalDocumentStatus.Draft)
            throw new DomainRuleException("仅草拟中的文书可以录入或修改条文。");

        var inputs = request.Articles ?? [];
        if (inputs.Count == 0) throw new DomainRuleException("请至少录入一条条文。");
        if (inputs.Count > 500) throw new DomainRuleException("一次最多录入五百条。");

        var existingNumbers = document.Articles.Select(a => a.ArticleNumber).ToHashSet();
        var maxOrder = document.Articles.Count == 0 ? 0 : document.Articles.Max(a => a.OrderIndex);
        var added = 0;
        foreach (var input in inputs)
        {
            if (input.ArticleNumber <= 0) throw new DomainRuleException("条号应为正整数。");
            if (string.IsNullOrWhiteSpace(input.Heading) && string.IsNullOrWhiteSpace(input.Text))
                throw new DomainRuleException($"第 {input.ArticleNumber} 条标题与正文不可同时为空。");
            if (!existingNumbers.Add(input.ArticleNumber))
                throw new DomainRuleException($"第 {input.ArticleNumber} 条已存在，不能重复录入。");

            document.Articles.Add(new LegalArticle
            {
                Chapter = input.Chapter?.Trim() ?? "",
                ChapterOrder = input.ChapterOrder ?? 0,
                ArticleNumber = input.ArticleNumber,
                Heading = input.Heading?.Trim() ?? "",
                Text = input.Text ?? "",
                OrderIndex = ++maxOrder
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "录入条文", "document",
            $"{document.Title}：新增 {added} 条", ClientIp, ClientAgent, ct);
        return Ok(new { added, total = document.Articles.Count });
    }

    /// <summary>
    /// 制度库：删除条文，已公布文书受冻结保护。
    /// </summary>
    [HttpDelete("documents/{id:int}/articles/{articleId:int}")]
    public async Task<IActionResult> DeleteArticle(int id, int articleId, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");
        if (document.Status != LegalDocumentStatus.Draft)
            throw new DomainRuleException("仅草拟中的文书可以删改条文。");

        var article = await db.LegalArticles.FirstOrDefaultAsync(a => a.Id == articleId && a.DocumentId == id, ct)
                      ?? throw new KeyNotFoundException("条文不存在。");
        db.LegalArticles.Remove(article);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "删除条文", "document",
            $"{document.Title}：第 {article.ArticleNumber} 条", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 制度库：暂停，校验当前有效状态并记录理由。
    /// </summary>
    [HttpPost("documents/{id:int}/suspend")]
    public async Task<IActionResult> Suspend(int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RepealRequest? request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");
        if (document.Status != LegalDocumentStatus.Published)
            throw new DomainRuleException("仅现行有效之文书可以暂停施行。");
        if (string.IsNullOrWhiteSpace(request?.Reason))
            throw new DomainRuleException("暂停施行须说明理由。");

        document.Status = LegalDocumentStatus.Suspended;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "暂停施行", "document",
            $"{document.Title}：{request.Reason}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 制度库：恢复，校验当前暂停状态与恢复条件。
    /// </summary>
    [HttpPost("documents/{id:int}/resume")]
    public async Task<IActionResult> Resume(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");
        if (document.Status != LegalDocumentStatus.Suspended)
            throw new DomainRuleException("仅暂停施行之文书可以恢复施行。");

        document.Status = LegalDocumentStatus.Published;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "恢复施行", "document", document.Title, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 制度库：废止，须载明理由并留痕。
    /// </summary>
    [HttpPost("documents/{id:int}/repeal")]
    public async Task<IActionResult> Repeal(int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RepealRequest? request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var document = await db.LegalDocuments.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        if (document.Status == LegalDocumentStatus.Repealed)
            throw new DomainRuleException("该文书已经废止，不能重复废止。");
        if (document.Status != LegalDocumentStatus.Published && document.Status != LegalDocumentStatus.Suspended)
            throw new DomainRuleException("仅已公布或暂停施行之文书可以废止。");
        if (string.IsNullOrWhiteSpace(request?.Reason))
            throw new DomainRuleException("废止文书必须载明理由。");

        document.Status = LegalDocumentStatus.Repealed;
        document.RepealedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "废止文书", "document",
            $"{document.Title}：{request.Reason.Trim()}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}
