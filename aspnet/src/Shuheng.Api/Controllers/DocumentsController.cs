// ─────────────────────────────────────────────────────────────
// 文件：DocumentsController.cs
// 说明：文书上传、版本、可见范围、用印、归档与撤销。草稿不能直接生效，生效必须走走用印；已生效文书的实质字段冻结；非管理员只能看到已公布或暂停施行的文书。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

namespace Shuheng.Api.Controllers;

public sealed record DocumentUpdateRequest(string? Title, string? Category, Classification? Classification,
    Visibility? Visibility, string? VisibleOrgUnitIds, string? VisibleMemberIds, string? Description,
    DocumentStatus? Status, DateTime? RetentionUntil, string? Version);

public sealed record StampRequest(string StampName, int PosX, int PosY, int Page, string? Signature);

public sealed record DocumentListItem(
    int Id, string Code, string Title, string Category, Classification Classification,
    DocumentStatus Status, string StatusLabel, string? OwnerOrgUnit, string? Uploader,
    string FileName, long FileSize, string Version, Visibility Visibility,
    DateTime CreatedAt, DateTime? EffectiveAt, int Stamps);

/// <summary>
/// 文书上传、版本、可见范围、用印、归档与撤销。草稿不能直接生效，生效必须走走用印；已生效文书的实质字段冻结；非管理员只能看到已公布或暂停施行的文书。
/// </summary>
public sealed class DocumentsController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    AuditService audit,
    FileStorage storage,
    SequenceService sequence) : ApiControllerBase
{
    // 与 PHP 版 Support::UPLOAD_EXTENSIONS 保持同一白名单，避免通过网页可执行类型上传。
    private static readonly HashSet<string> AllowedUploadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "md",
        "png", "jpg", "jpeg", "gif", "webp", "svg", "zip", "7z", "tex",
        "csv", "json", "html", "htm"
    };

    /// <summary>
    /// 文书：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? category,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);

        var documents = await db.Documents.AsNoTracking()
            .Include(d => d.OwnerOrgUnit).Include(d => d.Uploader)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(q))
            documents = documents.Where(d => d.Title.Contains(q) || d.Code.Contains(q) ||
                                             d.Description.Contains(q)).ToList();
        if (!string.IsNullOrWhiteSpace(category))
            documents = documents.Where(d => d.Category == category).ToList();

        var visible = new List<DocumentListItem>();
        foreach (var document in documents)
        {
            if (!CanRead(document, member.Id, isAdmin, managed, member.OrgUnitId)) continue;

            visible.Add(new DocumentListItem(
                document.Id, document.Code, document.Title, document.Category, document.Classification,
                document.Status,
                document.Status == DocumentStatus.Effective ? "现行"
                    : document.Status == DocumentStatus.Archived ? "归档"
                    : document.Status == DocumentStatus.Revoked ? "已撤销" : "草拟",
                document.OwnerOrgUnit?.Name, document.Uploader?.DisplayName,
                document.FileName, document.FileSize, document.Version, document.Visibility,
                document.CreatedAt, document.EffectiveAt, document.Stamps.Count));
        }

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var ordered = visible.OrderByDescending(v => v.CreatedAt).ToList();

        return Ok(new PagedResult<DocumentListItem>(ordered.Skip(skip).Take(take).ToList(),
            ordered.Count, current, size));
    }

    /// <summary>
    /// 文书：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var document = await db.Documents.AsNoTracking()
            .Include(d => d.OwnerOrgUnit).Include(d => d.Uploader).Include(d => d.Stamps)
            .FirstOrDefaultAsync(d => d.Id == id, ct)
            ?? throw new KeyNotFoundException("文书不存在。");

        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var isStampAuthority = await context.IsBureauAsync(member.Id, ct);
        if (!CanRead(document, member.Id, isAdmin, managed, member.OrgUnitId))
            throw new UnauthorizedAccessException("无权查阅该文书。");

        var canViewSecurity = isAdmin || document.UploaderId == member.Id || managed.Contains(document.OwnerOrgUnitId);

        db.DocumentAccessLogs.Add(new DocumentAccessLog
        {
            DocumentId = id, MemberId = member.Id, Action = "查阅", CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);

        return Ok(new
        {
            document.Id, document.Code, document.Title, document.Category, document.Classification,
            document.Status, document.Visibility,
            // 可见名单、哈希与内部文件信息只向文书管理者返回；普通被授权阅读者不应据此枚举 ACL。
            visibleOrgUnitIds = canViewSecurity ? document.VisibleOrgUnitIds : null,
            visibleMemberIds = canViewSecurity ? document.VisibleMemberIds : null,
            document.FileName, document.FileSize,
            contentHash = canViewSecurity ? document.ContentHash : null,
            document.Version,
            document.Description, document.CreatedAt, document.UpdatedAt, document.EffectiveAt,
            document.RetentionUntil,
            ownerOrgUnit = document.OwnerOrgUnit?.Name,
            document.OwnerOrgUnitId,
            uploader = document.Uploader?.DisplayName,
            canEdit = isAdmin || document.UploaderId == member.Id || managed.Contains(document.OwnerOrgUnitId),
            canStamp = document.Status is not (DocumentStatus.Revoked or DocumentStatus.Archived) &&
                       isStampAuthority,
            stamps = document.Stamps.Select(s => new
            {
                s.Id, s.StampName, s.PosX, s.PosY, s.Page,
                appliedByMemberId = canViewSecurity ? s.AppliedByMemberId : (int?)null,
                // 当前只支持线下用印登记；不返回任何自填签名，也不冒称已完成电子验签。
                signatureVerified = false,
                s.CreatedAt
            })
        });
    }

    /// <summary>
    /// 文书：上传附件，校验文件类型、大小与业务归属。
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(52L * 1024 * 1024)]
    public async Task<IActionResult> Upload([FromForm] IFormFile? file, [FromForm] string title,
        [FromForm] string? category, [FromForm] string? description, [FromForm] string? classification,
        [FromForm] string? visibility, [FromForm] int? ownerOrgUnitId,
        [FromForm] string? visibleOrgUnitIds, [FromForm] string? visibleMemberIds,
        CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active) throw new DomainRuleException("仅现任会员可提交文书。");
        if (file is null || file.Length == 0) throw new DomainRuleException("请选择要上传的文件。");
        if (string.IsNullOrWhiteSpace(title)) throw new DomainRuleException("文书标题不可为空。");
        var extension = Path.GetExtension(file.FileName).TrimStart('.').ToLowerInvariant();
        if (!AllowedUploadExtensions.Contains(extension))
            throw new DomainRuleException("不支持该文件类型。");

        var ownerOrgUnit = ownerOrgUnitId ?? member.OrgUnitId
                           ?? throw new DomainRuleException("请指定文书所属机关。");
        var ownerUnit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == ownerOrgUnit && u.IsActive, ct)
                        ?? throw new DomainRuleException("文书所属机关不存在或已停用。");
        if (ownerUnit.Type.IsGovernanceBody())
            throw new DomainRuleException("大会、常委会与审计席不是日常文书机关；请选择常设业务机关。");
        if (member.OrgUnitId != ownerOrgUnit &&
            !await context.CanManageAsync(member.Id, ownerOrgUnit, ct))
            throw new UnauthorizedAccessException("仅可向本机关或所辖机关提交文书。");

        var classificationValue = ParseEnumOrThrow(classification, Classification.Internal, "密级");
        var visibilityValue = ParseEnumOrThrow(visibility, Visibility.OrgUnit, "可见范围");
        if (classificationValue == Classification.Secret && visibilityValue == Visibility.All)
            throw new DomainRuleException("机密文书不得设为全员可见；请选择本机关或指定人员。");
        var targetError = await ValidateVisibilityTargetsAsync(visibleOrgUnitIds, visibleMemberIds, ct);
        if (targetError is not null) throw new DomainRuleException(targetError);
        if (visibilityValue == Visibility.Specific &&
            string.IsNullOrWhiteSpace(visibleOrgUnitIds) && string.IsNullOrWhiteSpace(visibleMemberIds))
            throw new DomainRuleException("指定人员可见时，须填写可见会员或机关编号。");

        string relative, hash;
        long size;
        await using (var stream = file.OpenReadStream())
        {
            (relative, hash, size) = await storage.SaveAsync(stream, file.FileName, ct);
        }

        var documentYear = DateTime.UtcNow.Year;
        var documentPrefix = $"DOC-{documentYear}-";
        var documentCodes = await db.Documents.AsNoTracking()
            .Where(d => d.Code.StartsWith(documentPrefix)).Select(d => d.Code).ToListAsync(ct);
        var documentSerial = documentCodes
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync("DOC", documentYear, documentSerial, ct);
        var document = new Document
        {
            Code = await sequence.NextAsync("DOC", documentYear, ct),
            Title = title.Trim(),
            Category = category ?? "",
            Description = description ?? "",
            Classification = classificationValue,
            Visibility = visibilityValue,
            VisibleOrgUnitIds = visibleOrgUnitIds ?? "",
            VisibleMemberIds = visibleMemberIds ?? "",
            OwnerOrgUnitId = ownerOrgUnit,
            UploaderId = member.Id,
            FilePath = relative,
            FileName = Path.GetFileName(file.FileName),
            FileSize = size,
            ContentHash = hash,
            Status = DocumentStatus.Draft
        };

        db.Documents.Add(document);
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "上传文书", "document",
            $"{document.Code} {document.Title}（{size} 字节，SHA256 {hash[..16]}…）", ClientIp, ClientAgent, ct);

        return Ok(new { document.Id, document.Code, size, hash });
    }

    /// <summary>
    /// 文书：下载附件，校验当前会员的可见范围。
    /// </summary>
    [HttpGet("{id:int}/download")]
    public async Task<IActionResult> Download(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var document = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        if (!CanRead(document, member.Id, isAdmin, managed, member.OrgUnitId))
            throw new UnauthorizedAccessException("无权下载该文书。");

        var fullPath = storage.Resolve(document.FilePath);
        if (!System.IO.File.Exists(fullPath)) throw new KeyNotFoundException("文件已不在库中，请联系中央秘书处。");

        db.DocumentAccessLogs.Add(new DocumentAccessLog
        {
            DocumentId = id, MemberId = member.Id, Action = "下载", CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);

        var contentType = document.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? "application/pdf"
            : "application/octet-stream";

        return PhysicalFile(fullPath, contentType, document.FileName);
    }

    /// <summary>
    /// 文书：修改记录，受状态机与字段冻结约束。
    /// </summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, DocumentUpdateRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能修改文书。");
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        if (document.UploaderId != member.Id &&
            !await context.CanManageAsync(member.Id, document.OwnerOrgUnitId, ct))
            throw new UnauthorizedAccessException("只有上传人或所属机关管理员可修改。");
        if (document.Status == DocumentStatus.Revoked)
            throw new DomainRuleException("已撤销的文书不得修改或恢复；如需重新发布，应另拟新文书。");
        if (request.Status == DocumentStatus.Revoked)
            throw new DomainRuleException("撤销文书请使用撤销操作，以保留撤销留痕。");

        var willArchive = request.Status == DocumentStatus.Archived && document.Status == DocumentStatus.Effective;
        if (request.Status is not null && request.Status != document.Status && !willArchive)
            throw new DomainRuleException("文书状态不能在此直接修改：生效须用印，撤销须走撤销程序，归档须走归档程序。");

        if (document.Status is DocumentStatus.Effective or DocumentStatus.Archived)
        {
            var substantiveChange =
                request.Title is not null && request.Title.Trim() != document.Title ||
                request.Category is not null && request.Category != document.Category ||
                request.Version is not null && request.Version != document.Version;

            // 密级、可见范围、可见名单是用印后不能改写之安全边界；
            // 否则可先把机密文书改成「内部/全员可见」，再借普通可见性扩散。
            var securityChange =
                request.Classification is not null && request.Classification != document.Classification ||
                request.Visibility is not null && request.Visibility != document.Visibility ||
                request.VisibleOrgUnitIds is not null && request.VisibleOrgUnitIds != document.VisibleOrgUnitIds ||
                request.VisibleMemberIds is not null && request.VisibleMemberIds != document.VisibleMemberIds;

            if (substantiveChange || securityChange)
                throw new DomainRuleException("已生效文书之标题、类别、版本、密级与可见范围不得直接改写；如有变更，应另拟新版本并重新用印。");
        }

        if (request.Classification is not null && !Enum.IsDefined(request.Classification.Value))
            throw new DomainRuleException("密级取值无效。");
        if (request.Visibility is not null && !Enum.IsDefined(request.Visibility.Value))
            throw new DomainRuleException("可见范围取值无效。");

        if (request.Title is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Title)) throw new DomainRuleException("文书标题不可为空。");
            document.Title = request.Title.Trim();
        }
        if (request.Category is not null) document.Category = request.Category;
        if (request.Classification is not null) document.Classification = request.Classification.Value;
        if (request.Visibility is not null) document.Visibility = request.Visibility.Value;
        if (document.Classification == Classification.Secret && document.Visibility == Visibility.All)
            throw new DomainRuleException("机密文书不得设为全员可见；请选择本机关或指定人员。");
        if (document.Visibility != Visibility.Specific)
        {
            // 离开「指定人员可见」后清空旧名单，避免以后重新设为指定可见时意外沿用过期授权对象。
            document.VisibleOrgUnitIds = "";
            document.VisibleMemberIds = "";
        }
        else
        {
            // 只有本次提交了新名单才重新校验；历史名单中若有人注销或机关停用，不应阻断普通字段修改。
            if (request.VisibleOrgUnitIds is not null) document.VisibleOrgUnitIds = request.VisibleOrgUnitIds;
            if (request.VisibleMemberIds is not null) document.VisibleMemberIds = request.VisibleMemberIds;
            if (request.VisibleOrgUnitIds is not null || request.VisibleMemberIds is not null)
            {
                var targetError = await ValidateVisibilityTargetsAsync(document.VisibleOrgUnitIds, document.VisibleMemberIds, ct);
                if (targetError is not null) throw new DomainRuleException(targetError);
            }
            if (string.IsNullOrWhiteSpace(document.VisibleOrgUnitIds) && string.IsNullOrWhiteSpace(document.VisibleMemberIds))
                throw new DomainRuleException("指定人员可见时，须填写可见会员或机关编号。");
        }
        if (request.Description is not null) document.Description = request.Description;
        if (request.RetentionUntil is not null) document.RetentionUntil = request.RetentionUntil;
        if (request.Version is not null) document.Version = request.Version;
        if (willArchive) document.Status = DocumentStatus.Archived;

        document.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "修改文书", "document", document.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 文书：为文书加盖印章，校验用印权限与坐标、页码。
    /// </summary>
    [HttpPost("{id:int}/stamps")]
    public async Task<IActionResult> Stamp(int id, StampRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        // 当前未接入机关电子签章验签流程。为防止任意管理员凭自填文本冒称签章，
        // 仅允许既有中央工作局受控授权（会长/副会长）登记“线下用印”，并明确不代表已验签。
        if (!await context.IsBureauAsync(member.Id, ct))
            throw new UnauthorizedAccessException("用印登记须由会长或副会长等受控授权办理。");
        if (document.Status is DocumentStatus.Revoked or DocumentStatus.Archived)
            throw new DomainRuleException("已撤销或已归档的文书不得用印。");
        if (string.IsNullOrWhiteSpace(request.StampName)) throw new DomainRuleException("印章名称不可为空。");
        if (!string.IsNullOrWhiteSpace(request.Signature))
            throw new DomainRuleException("当前仅支持线下用印登记，不接受自填签名；电子签章验签尚未接入。");

        var stamp = new DocumentStamp
        {
            DocumentId = id,
            StampName = request.StampName,
            PosX = request.PosX,
            PosY = request.PosY,
            Page = request.Page <= 0 ? 1 : request.Page,
            AppliedByMemberId = member.Id,
            // 保留字段以兼容旧库，但线下登记不得写入自填签名。
            Signature = "",
            CreatedAt = DateTime.UtcNow
        };

        db.DocumentStamps.Add(stamp);
        document.Status = DocumentStatus.Effective;
        document.EffectiveAt ??= DateTime.UtcNow;
        document.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(member.Id, "文书线下用印登记", "document",
            $"{document.Code} 加盖「{stamp.StampName}」于第 {stamp.Page} 页（未进行电子签章验签）",
            ClientIp, ClientAgent, ct);

        return Ok(new { stamp.Id, mode = "OfflineStampRegistration", electronicSignatureVerified = false });
    }

    /// <summary>
    /// 文书：撤销，保留记录并说明理由。
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Revoke(int id, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("停权或封禁期间不能撤销文书。");
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct)
                       ?? throw new KeyNotFoundException("文书不存在。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        if (document.UploaderId != member.Id && !managed.Contains(document.OwnerOrgUnitId))
            throw new UnauthorizedAccessException("只有上传人或所属机关管理员可撤销。");
        if (document.Status == DocumentStatus.Revoked)
            throw new DomainRuleException("该文书已撤销，不能重复撤销。");
        if (document.Status == DocumentStatus.Archived)
            throw new DomainRuleException("已归档文书作为历史版本保存，不能再撤销。");

        document.Status = DocumentStatus.Revoked;
        document.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "撤销文书", "document", document.Code, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    private static bool CanRead(Document document, int memberId, bool isAdmin,
        HashSet<int> managed, int? memberOrgUnitId)
    {
        if (document.UploaderId == memberId) return true;
        if (isAdmin) return true;
        if (managed.Contains(document.OwnerOrgUnitId)) return true;
        // 未公布草稿只对上传人、管理员或所属机关管理者可见，不能因 Visibility.All 泄露。
        if (document.Status == DocumentStatus.Draft) return false;

        // 机密文书不进入「全员/本机关」普通可见性判断：
        // 只允许归属机关成员、指定人员/机关与有权管理者阅读。
        if (document.Classification == Classification.Secret)
            return memberOrgUnitId == document.OwnerOrgUnitId ||
                   ContainsId(document.VisibleMemberIds, memberId) ||
                   ContainsId(document.VisibleOrgUnitIds, memberOrgUnitId ?? 0);

        return document.Visibility switch
        {
            Visibility.All => true,
            Visibility.OrgUnit => memberOrgUnitId == document.OwnerOrgUnitId,
            Visibility.Specific => ContainsId(document.VisibleMemberIds, memberId) ||
                                   ContainsId(document.VisibleOrgUnitIds, memberOrgUnitId ?? 0),
            _ => false
        };
    }

    private async Task<string?> ValidateVisibilityTargetsAsync(string? orgCsv, string? memberCsv, CancellationToken ct)
    {
        var orgIds = new List<int>();
        foreach (var token in (orgCsv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(token, out var id) || id <= 0) return "机关编号应为正整数。";
            if (!orgIds.Contains(id)) orgIds.Add(id);
        }

        var memberIds = new List<int>();
        foreach (var token in (memberCsv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(token, out var id) || id <= 0) return "会员编号应为正整数。";
            if (!memberIds.Contains(id)) memberIds.Add(id);
        }

        if (orgIds.Count > 0)
        {
            var found = await db.OrgUnits.CountAsync(u => orgIds.Contains(u.Id) && u.IsActive, ct);
            if (found != orgIds.Count) return "可见机关中有不存在或已停用的机关。";
        }
        if (memberIds.Count > 0)
        {
            var found = await db.Members.CountAsync(m => memberIds.Contains(m.Id) &&
                                                         m.Status != MemberStatus.Deleted, ct);
            if (found != memberIds.Count) return "可见会员中有不存在或已注销的会员。";
        }
        return null;
    }

    private static bool ContainsId(string? csv, int id) =>
        !string.IsNullOrWhiteSpace(csv) &&
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => int.TryParse(x, out var parsed) && parsed == id);

    /// <summary>
    /// 解析密级/可见范围。空值取默认值；传入非法字符串或未定义枚举值时直接拒绝，
    /// 不能静默降级为「内部/本机关」，否则一个拼写错误就可能把机密文书降密。
    /// </summary>
    private static T ParseEnumOrThrow<T>(string? raw, T fallback, string label) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!Enum.TryParse<T>(raw.Trim(), true, out var parsed) || !Enum.IsDefined(parsed))
            throw new DomainRuleException($"{label}取值无效。");
        return parsed;
    }
}

