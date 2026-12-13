// ─────────────────────────────────────────────────────────────
// 文件：Legislation.cs
// 说明：制度库实体。LegalDocument 表示一部制度文书，LegalArticle 表示可检索的条文；状态区分草拟、已公布、暂停施行与已废止。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Entities;

/// <summary>规范性文书：纲要、章程、行政命令、发展计划、规程、公告、裁决。</summary>
public class LegalDocument
{
    public int Id { get; set; }
    public LegalDocumentKind Kind { get; set; }
    public LegalRank Rank { get; set; }
    public string Title { get; set; } = "";
    public string DocNumber { get; set; } = "";
    public int? IssuingOrgUnitId { get; set; }
    public OrgUnit? IssuingOrgUnit { get; set; }
    public string Basis { get; set; } = "";
    public LegalDocumentStatus Status { get; set; } = LegalDocumentStatus.Draft;
    public string Summary { get; set; } = "";
    public string Body { get; set; } = "";
    public string FilePath { get; set; } = "";
    public DateTime? PublishedAt { get; set; }
    public DateTime? EffectiveAt { get; set; }
    public DateTime? RepealedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<LegalArticle> Articles { get; set; } = new();
}

/// <summary>条文。条号以整数保存，便于按条检索与引用。</summary>
public class LegalArticle
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public LegalDocument? Document { get; set; }
    public string Chapter { get; set; } = "";
    public int ChapterOrder { get; set; }
    public int ArticleNumber { get; set; }
    public string Heading { get; set; } = "";
    public string Text { get; set; } = "";
    public int OrderIndex { get; set; }
}


