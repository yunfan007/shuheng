// ─────────────────────────────────────────────────────────────
// 文件：MattersController.cs
// 说明：通用事项引擎。以 MatterType 配置表单、审批链、时限、收费、出证与归档；支持机关审批、职务审批、自动通过、CSV 导出、附件、留言和办结出证。所有详情按申请人、办理机关和管辖范围收敛。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Text;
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

public sealed record MatterTypeRequest(
    string Code, string Name, string Category, string? Description, string? FormSchema,
    string NumberPrefix, int SlaDays, string ApprovalMode, string? ApproverRoleCode,
    decimal FeeAmount, string? FeeNote, string? CertificatePrefix, bool RequiresAttachment,
    bool IsActive, int SortOrder, string? FeeKind = null);

public sealed record SubmitMatterRequest(int TypeId, int OrgUnitId, string? Title, string? FormData, int? NoticeId = null);

public sealed record MatterDecisionRequest(bool Approve, string? Remark);

public sealed record MatterCompleteRequest(string? Result);

// 兼容原有线下登记请求；只有申请人显式选择 wallet 才能扣本人余额。
public sealed record MatterPayRequest(string? ReceiptNo, string? Method = null);

public sealed record MatterCommentRequest(string? Content);

[Route("api/matters")]
/// <summary>
/// 通用事项引擎。以 MatterType 配置表单、审批链、时限、收费、出证与归档；支持机关审批、职务审批、自动通过、CSV 导出、附件、留言和办结出证。所有详情按申请人、办理机关和管辖范围收敛。
/// </summary>
public sealed partial class MattersController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    SequenceService sequence,
    FileStorage storage,
    AuditService audit,
    NotificationService notifier) : ApiControllerBase
{
    /// <summary>
    /// 事项：列出事项类型，包含停用项的管理视图。
    /// </summary>
    [HttpGet("types")]
    public async Task<IActionResult> Types([FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        await context.RequireMemberAsync(ct);
        var query = db.MatterTypes.AsNoTracking();
        if (!includeInactive) query = query.Where(t => t.IsActive);

        var types = await query.OrderBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new
            {
                t.Id, t.Code, t.Name, t.Category, t.Description, t.FormSchema, t.NumberPrefix,
                t.SlaDays, t.ApprovalMode, t.ApproverRoleCode, t.FeeAmount, t.FeeNote,
                t.CertificatePrefix, t.RequiresAttachment, t.IsActive, t.SortOrder,
                matterCount = t.Matters.Count,
                feeNotice = db.FeeNotices.Where(n => n.TypeId == t.Id).OrderByDescending(n => n.Id).FirstOrDefault()
            })
            .ToListAsync(ct);

        return Ok(types);
    }

    /// <summary>
    /// 事项：读取事项类型配置。
    /// </summary>
    [HttpGet("types/{id:int}")]
    public async Task<IActionResult> TypeDetail(int id, CancellationToken ct = default)
    {
        await context.RequireMemberAsync(ct);
        var type = await db.MatterTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        return type is null ? NotFound() : Ok(type);
    }

    /// <summary>
    /// 事项：新建事项类型，校验表单 schema 与审批链。
    /// </summary>
    [HttpPost("types")]
    public async Task<IActionResult> CreateType([FromBody] MatterTypeRequest request, CancellationToken ct = default)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        var invalid = ValidateType(request);
        if (invalid is not null) return BadRequest(invalid);
        if (!await RoleExistsAsync(request, ct)) return BadRequest("指定的审批职务不存在。");
        if (await db.MatterTypes.AnyAsync(t => t.Code == request.Code.Trim(), ct))
            return BadRequest("事项代码已存在。");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var type = new MatterType { CreatedAt = DateTime.UtcNow };
        Apply(type, request);
        db.MatterTypes.Add(type);
        await db.SaveChangesAsync(ct);
        await PublishAsync(type, request.FeeKind, member.Id, false, ct);
        await audit.WriteAsync(member.Id, "matter.type.create", "matter", $"新增事项类型 {type.Code} {type.Name}", ct: ct);
        await tx.CommitAsync(ct);
        return Ok(new { type.Id, type.Code, type.Name });
    }

    /// <summary>
    /// 事项：修改事项类型，历史事项保留原快照。
    /// </summary>
    [HttpPut("types/{id:int}")]
    public async Task<IActionResult> UpdateType(int id, [FromBody] MatterTypeRequest request, CancellationToken ct = default)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.MatterTypes.Where(t => t.Id == id).ExecuteUpdateAsync(u => u.SetProperty(t => t.SortOrder, t => t.SortOrder), ct);
        var type = await db.MatterTypes.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (type is null) return NotFound();

        var invalid = ValidateType(request);
        if (invalid is not null) return BadRequest(invalid);
        if (!await RoleExistsAsync(request, ct)) return BadRequest("指定的审批职务不存在。");
        if (await db.MatterTypes.AnyAsync(t => t.Code == request.Code.Trim() && t.Id != id, ct))
            return BadRequest("事项代码已被其它类型占用。");

        var wasPaidType = type.FeeAmount > 0;
        Apply(type, request);
        await PublishAsync(type, request.FeeKind, member.Id, wasPaidType, ct);
        await audit.WriteAsync(member.Id, "matter.type.update", "matter", $"修改事项类型 {type.Code}", ct: ct);
        await tx.CommitAsync(ct);
        return Ok(new { type.Id, type.Code, type.Name });
    }

    /// <summary>
    /// 事项：停用事项类型，不影响已提交事项。
    /// </summary>
    [HttpDelete("types/{id:int}")]
    public async Task<IActionResult> DeactivateType(int id, CancellationToken ct = default)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        var type = await db.MatterTypes.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (type is null) return NotFound();

        type.IsActive = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "matter.type.deactivate", "matter", $"停用事项类型 {type.Code}", ct: ct);
        return Ok(new { type.Id, type.IsActive });
    }

    /// <summary>复制事项类型，便于在既有表单上派生新事务；副本默认停用，改好再启用。</summary>
    [HttpPost("types/{id:int}/clone")]
    public async Task<IActionResult> CloneType(int id, CancellationToken ct = default)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        var source = await db.MatterTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (source is null) return NotFound();

        var stem = source.Code.Length > 18 ? source.Code[..18] : source.Code;
        var code = $"{stem}-C";
        var suffix = 2;
        while (await db.MatterTypes.AnyAsync(t => t.Code == code, ct))
            code = $"{stem}-C{suffix++}";

        var suffixText = "（副本）";
        var baseName = source.Name.Length + suffixText.Length > 40
            ? source.Name[..(40 - suffixText.Length)]
            : source.Name;

        var clone = new MatterType
        {
            Code = code,
            Name = baseName + suffixText,
            Category = source.Category,
            Description = source.Description,
            FormSchema = source.FormSchema,
            NumberPrefix = source.NumberPrefix,
            SlaDays = source.SlaDays,
            ApprovalMode = source.ApprovalMode,
            ApproverRoleCode = source.ApproverRoleCode,
            FeeAmount = source.FeeAmount,
            FeeNote = source.FeeNote,
            CertificatePrefix = source.CertificatePrefix,
            RequiresAttachment = source.RequiresAttachment,
            IsActive = false,
            SortOrder = source.SortOrder + 1,
            CreatedAt = DateTime.UtcNow
        };
        db.MatterTypes.Add(clone);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "matter.type.clone", "matter", $"复制事项类型 {source.Code} → {clone.Code}", ct: ct);
        return Ok(new { clone.Id, clone.Code, clone.Name, clone.IsActive });
    }

    /// <summary>
    /// 事项：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string scope = "mine", [FromQuery] string? status = null,
        [FromQuery] int? typeId = null, [FromQuery] string? q = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var isFounder = await context.IsFounderAsync(member.Id, ct);
        HashSet<int> managed = isAdmin ? await hierarchy.ManagedScopeAsync(member.Id, ct) : new HashSet<int>();
        var myRoleCodes = await context.ActiveAppointments(member.Id)
            .Select(a => a.Role!.Code)
            .Distinct()
            .ToListAsync(ct);

        var query = db.Matters.AsNoTracking()
            .Include(m => m.Type).Include(m => m.Applicant).Include(m => m.OrgUnit)
            .AsQueryable();

        if (scope.Equals("inbox", StringComparison.OrdinalIgnoreCase))
        {
            if (!isAdmin && myRoleCodes.Count == 0) return Ok(new PagedResult<object>([], 0, page, pageSize));
            query = query.Where(m => m.ApplicantId != member.Id &&
                (((m.Status == MatterStatus.Submitted || m.Status == MatterStatus.InReview) &&
                  m.Steps.Any(s => s.Order == m.CurrentStep && s.Decision == ApprovalDecision.Pending &&
                      (s.RoleCode != null ? myRoleCodes.Contains(s.RoleCode) : isFounder ||
                          (s.OrgUnitId != null && managed.Contains(s.OrgUnitId.Value))))) ||
                 ((isFounder || managed.Contains(m.OrgUnitId)) && (m.Status == MatterStatus.Approved ||
                      db.FeeCases.Any(f => f.MatterId == m.Id && f.Status == "Pending")))));
        }
        else if (scope.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (!isFounder) query = query.Where(m => m.ApplicantId == member.Id || managed.Contains(m.OrgUnitId));
        }
        else
        {
            query = query.Where(m => m.ApplicantId == member.Id);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<MatterStatus>(status, true, out var parsed))
            query = query.Where(m => m.Status == parsed);
        if (typeId is not null) query = query.Where(m => m.MatterTypeId == typeId);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var keyword = q.Trim();
            query = query.Where(m => m.Code.Contains(keyword) || m.Title.Contains(keyword));
        }

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var now = DateTime.UtcNow;
        var items = await query.OrderByDescending(m => m.SubmittedAt).Skip(skip).Take(take)
            .Select(m => new
            {
                m.Id, m.Code, m.Title, m.Status, statusLabel = Labels.Of(m.Status),
                m.MatterTypeId, type = m.Type!.Name, category = m.Type.Category,
                m.ApplicantId, applicant = m.Applicant!.DisplayName,
                m.OrgUnitId, orgUnit = m.OrgUnit!.Name,
                m.SubmittedAt, m.Deadline, m.CompletedAt, m.CurrentStep,
                totalSteps = m.Steps.Count,
                m.FeeAmount, m.FeeStatus, m.CertificateNo, m.ArchivedAt,
                overdue = m.Deadline != null && m.CompletedAt == null && m.Deadline < now
            })
            .ToListAsync(ct);

        return Ok(new PagedResult<object>(items, total, current, size));
    }

    /// <summary>按当前筛选导出 CSV；普通会员只能导出自己的事项。</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string scope = "mine", [FromQuery] string? status = null,
        [FromQuery] int? typeId = null, [FromQuery] string? q = null, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);

        var query = db.Matters.AsNoTracking()
            .Include(m => m.Type).Include(m => m.Applicant).Include(m => m.OrgUnit).Include(m => m.Steps)
            .AsQueryable();

        if (!isAdmin || !scope.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(m => m.ApplicantId == member.Id);
        else if (!await context.IsFounderAsync(member.Id, ct))
        {
            var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
            query = query.Where(m => m.ApplicantId == member.Id || managed.Contains(m.OrgUnitId));
        }
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<MatterStatus>(status, true, out var parsed))
            query = query.Where(m => m.Status == parsed);
        if (typeId is not null) query = query.Where(m => m.MatterTypeId == typeId);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var keyword = q.Trim();
            query = query.Where(m => m.Code.Contains(keyword) || m.Title.Contains(keyword));
        }

        var rows = await query.OrderByDescending(m => m.SubmittedAt).Take(5000).ToListAsync(ct);
        var sb = new StringBuilder();
        sb.AppendLine("编号,标题,类型,分类,申请人,办理机关,状态,当前环节,总环节,收费,缴费,票据号,证书号,提交时间,时限,办结时间,档号");
        foreach (var m in rows)
        {
            sb.AppendLine(string.Join(',', new[]
            {
                Csv(m.Code), Csv(m.Title), Csv(m.Type?.Name), Csv(m.Type?.Category),
                Csv(m.Applicant?.DisplayName), Csv(m.OrgUnit?.Name), Csv(Labels.Of(m.Status)),
                m.CurrentStep.ToString(), m.Steps.Count.ToString(),
                m.FeeAmount.ToString("0.00"), Csv(Labels.Of(m.FeeStatus)),
                Csv(m.ReceiptNo), Csv(m.CertificateNo),
                Csv(m.SubmittedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                Csv(m.Deadline?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                Csv(m.CompletedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                Csv(m.ArchiveRef)
            }));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"matters-{DateTime.Now:yyyyMMdd-HHmm}.csv");
    }

    private static string Csv(string? value)
    {
        var text = value ?? "";
        // 防止表格软件把单元格当公式执行。
        var trimmed = text.TrimStart();
        if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0])) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// 事项：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var isFounder = await context.IsFounderAsync(member.Id, ct);
        HashSet<int> managed = isAdmin ? await hierarchy.ManagedScopeAsync(member.Id, ct) : new HashSet<int>();
        var myRoleCodes = await context.ActiveAppointments(member.Id)
            .Select(a => a.Role!.Code)
            .Distinct()
            .ToListAsync(ct);

        var m = await db.Matters.AsNoTracking()
            .Include(x => x.Type).Include(x => x.Applicant).Include(x => x.OrgUnit)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        var canManage = isFounder || managed.Contains(m.OrgUnitId);
        if (m.ApplicantId != member.Id && !canManage)
        {
            var participates = await ParticipatesAsync(id, managed, myRoleCodes, ct);
            if (!participates)
                return StatusCode(403, new { title = "无权操作", detail = "仅申请人、办理机关与审批人可查看该事项。" });
        }

        var stepRows = await db.MatterSteps.AsNoTracking()
            .Where(s => s.MatterId == id)
            .OrderBy(s => s.Order)
            .Select(s => new
            {
                s.Id, s.Order, s.Decision, s.OrgUnitId,
                orgUnit = s.OrgUnit != null ? s.OrgUnit.Name : null,
                s.RoleCode, s.DecidedById,
                decidedBy = s.DecidedBy != null ? s.DecidedBy.DisplayName : null,
                s.DecidedAt, s.Remark
            })
            .ToListAsync(ct);

        var steps = stepRows.Select(s => new
        {
            s.Id, s.Order, s.Decision, decisionLabel = Labels.Of(s.Decision),
            s.OrgUnitId, s.orgUnit, s.RoleCode, s.DecidedById, s.decidedBy, s.DecidedAt, s.Remark,
            canDecide = s.Decision == ApprovalDecision.Pending && s.Order == m.CurrentStep &&
                        (s.RoleCode != null ? myRoleCodes.Contains(s.RoleCode) :
                         isFounder || (s.OrgUnitId != null && managed.Contains(s.OrgUnitId.Value)))
        }).ToList();

        var attachments = await db.MatterAttachments.AsNoTracking()
            .Where(a => a.MatterId == id)
            .OrderByDescending(a => a.Id)
            .Select(a => new { a.Id, a.FileName, a.Size, a.Sha256, a.CreatedAt })
            .ToListAsync(ct);

        var events = await db.MatterEvents.AsNoTracking()
            .Where(e => e.MatterId == id)
            .OrderBy(e => e.Id)
            .Select(e => new
            {
                e.Id, e.Action, e.Detail, e.CreatedAt,
                by = e.ByMember != null ? e.ByMember.DisplayName : "系统"
            })
            .ToListAsync(ct);

        var current = steps.FirstOrDefault(s => s.Decision == ApprovalDecision.Pending);
        var canApprove = m.Status is MatterStatus.Submitted or MatterStatus.InReview &&
                         (current?.canDecide ?? false) && m.ApplicantId != member.Id;
        var charge = await db.MatterCharges.AsNoTracking().SingleOrDefaultAsync(c => c.MatterId == id, ct);
        var feeCases = m.ApplicantId == member.Id || canManage
            ? await db.FeeCases.AsNoTracking().Where(f => f.MatterId == id).OrderByDescending(f => f.Id).ToListAsync(ct) : [];
        var pending = feeCases.FirstOrDefault(f => f.Status == "Pending");
        var payable = pending == null && m.Status == MatterStatus.Approved && m.FeeAmount is > 0 and <= 50 &&
                      m.FeeStatus == MatterFeeStatus.Unpaid && m.ReceiptNo == null &&
                      !string.IsNullOrWhiteSpace(charge?.Basis);
        var canDecideFee = pending != null && canManage && m.ApplicantId != member.Id &&
            (pending.Kind != "Relief" || await context.IsBureauAsync(member.Id, ct));

        object? schema = null;
        object? form = null;
        try
        {
            schema = JsonSerializer.Deserialize<JsonElement>(m.Type!.FormSchema);
            form = JsonSerializer.Deserialize<JsonElement>(m.FormData);
        }
        catch (JsonException) { /* 历史数据容错：按原文返回 */ }

        return Ok(new
        {
            m.Id, m.Code, m.Title, m.Status, statusLabel = Labels.Of(m.Status),
            m.ApplicantId, applicant = m.Applicant!.DisplayName, applicantHandle = m.Applicant.Handle,
            m.OrgUnitId, orgUnit = m.OrgUnit!.Name,
            m.SubmittedAt, m.Deadline, m.CompletedAt, m.Result,
            overdue = m.Deadline != null && m.CompletedAt == null && m.Deadline < DateTime.UtcNow,
            m.CertificateNo, m.ReceiptNo, m.FeeAmount, m.FeeStatus, charge,
            m.ArchivedAt, m.ArchiveRef, m.CurrentStep,
            type = new
            {
                m.Type!.Id, m.Type.Code, m.Type.Name, m.Type.Category, m.Type.Description,
                m.Type.SlaDays, m.Type.ApprovalMode, feeNote = charge?.Basis ?? m.Type.FeeNote,
                m.Type.CertificatePrefix, m.Type.RequiresAttachment, m.Type.FormSchema
            },
            schema, form, steps, attachments, events,
            canApprove, canManage, feeCases, canDecideFee,
            canRequestFee = pending == null && charge != null && member.Status == MemberStatus.Active &&
                m.ApplicantId == member.Id && m.Status is MatterStatus.Approved or MatterStatus.Completed or MatterStatus.Archived,
            canComment = true, // 详情已通过参与人校验，与留言、附件使用同一边界。
            canComplete = m.Status == MatterStatus.Approved && canManage && m.ApplicantId != member.Id && pending == null &&
                          (m.FeeAmount <= 0 || m.FeeStatus is MatterFeeStatus.Paid or MatterFeeStatus.Waived),
            canPay = payable && canManage && m.ApplicantId != member.Id,
            canPayWithWallet = payable && m.ApplicantId == member.Id && member.Status == MemberStatus.Active,
            canCancel = pending == null && m.ApplicantId == member.Id && m.FeeStatus != MatterFeeStatus.Paid &&
                        m.Status is MatterStatus.Submitted or MatterStatus.InReview or MatterStatus.Approved,
            canArchive = m.Status is MatterStatus.Completed or MatterStatus.Rejected or MatterStatus.Cancelled
                         && m.ArchivedAt == null && canManage
        });
    }

    /// <summary>
    /// 事项：提交，校验当前阶段、材料完整性与重复提交。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Submit([FromBody] SubmitMatterRequest request, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.Status != MemberStatus.Active)
            return BadRequest("会员资格未生效，不能提交事项。");
        var type = await db.MatterTypes.FirstOrDefaultAsync(t => t.Id == request.TypeId && t.IsActive, ct);
        if (type is null) return BadRequest("事项类型不存在或已停用。");

        var orgUnit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.OrgUnitId, ct);
        if (orgUnit is null) return BadRequest("办理机关不存在。");
        if (!orgUnit.IsActive) return BadRequest("办理机关已停用。");
        if (orgUnit.Type.IsGovernanceBody())
            return BadRequest("大会、常委会与审计席不受理具体事项；请选择常设业务机关办理。");

        var charge = type.FeeAmount > 0 ? NewCharge(type, orgUnit, type.FeeAmount) : null;

        var formData = string.IsNullOrWhiteSpace(request.FormData) ? "{}" : request.FormData;
        var valid = MatterRules.ValidateForm(type.FormSchema, formData);
        if (!valid.Ok) return BadRequest(valid.Error);

        var title = string.IsNullOrWhiteSpace(request.Title)
            ? MatterRules.Summarize(type.FormSchema, formData)
            : request.Title.Trim();
        if (string.IsNullOrWhiteSpace(title)) title = type.Name;

        var now = DateTime.UtcNow;
        var matterCodePrefix = $"{type.NumberPrefix}-{now.Year}-";
        var existingCodes = await db.Matters.AsNoTracking()
            .Where(m => m.Code.StartsWith(matterCodePrefix))
            .Select(m => m.Code)
            .ToListAsync(ct);
        var existingSerial = existingCodes
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync(type.NumberPrefix, now.Year, existingSerial, ct);
        var matter = new Matter
        {
            Code = await sequence.NextAsync(type.NumberPrefix, now.Year, ct),
            MatterTypeId = type.Id,
            Title = title.Length > 160 ? title[..160] : title,
            ApplicantId = member.Id,
            OrgUnitId = orgUnit.Id,
            FormData = formData,
            SubmittedAt = now,
            Deadline = type.SlaDays > 0 ? WorkdayCalculator.AddWorkdays(now, type.SlaDays) : null,
            FeeAmount = type.FeeAmount,
            FeeStatus = type.FeeAmount > 0 ? MatterFeeStatus.Unpaid : MatterFeeStatus.NotRequired
        };

        // 流水号由独立连接发放，必须先取号再开写事务；事项、收费公示与审批链一同落库。
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.MatterTypes.AnyAsync(t => t.Id == type.Id && t.IsActive && t.FeeAmount == type.FeeAmount &&
            t.ApprovalMode == type.ApprovalMode && t.FormSchema == type.FormSchema, ct)) return BadRequest("配置已变更，请刷新。");
        if (charge != null) await CheckNoticeAsync(type, charge, formData, request.NoticeId, ct);
        await db.Matters.AddAsync(matter, ct);
        await db.SaveChangesAsync(ct);
        if (charge != null)
        {
            charge.MatterId = matter.Id;
            db.MatterCharges.Add(charge);
        }

        if (type.ApprovalMode == MatterApprovalMode.TargetChain)
        {
            var map = await hierarchy.ParentMapAsync(ct);
            var chain = ApprovalChain.Build(map, orgUnit.Id);
            var order = 1;
            foreach (var unitId in chain)
                db.MatterSteps.Add(new MatterStep { MatterId = matter.Id, Order = order++, OrgUnitId = unitId });
            matter.Status = MatterStatus.Submitted;
        }
        else if (type.ApprovalMode == MatterApprovalMode.RoleCode)
        {
            db.MatterSteps.Add(new MatterStep { MatterId = matter.Id, Order = 1, RoleCode = type.ApproverRoleCode });
            matter.Status = MatterStatus.Submitted;
        }
        else
        {
            matter.Status = MatterStatus.Approved;
            matter.CurrentStep = 0;
        }

        if (matter.Status != MatterStatus.Approved) matter.CurrentStep = 1;
        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = matter.Id, Action = "submitted",
            Detail = $"提交{type.Name}，办理机关 {orgUnit.Name}", ByMemberId = member.Id
        });

        await db.SaveChangesAsync(ct);
        await notifier.NotifyOrgUnitAdminsAsync(orgUnit.Id, $"新事项：{matter.Title}",
            $"{member.DisplayName} 提交{type.Name}（{matter.Code}），请按程序办理。",
            NotificationType.System, "matter", matter.Id, ct);
        if (matter.Status == MatterStatus.Submitted && type.ApprovalMode == MatterApprovalMode.RoleCode)
            await NotifyRoleAsync(type.ApproverRoleCode, $"待审批：{matter.Title}",
                $"{matter.Code} 已提交，请审批。", matter.Id, ct);
        await audit.WriteAsync(member.Id, "matter.submit", "matter", $"提交 {type.Code} {matter.Code}", ct: ct);
        await tx.CommitAsync(ct);

        return Ok(new { matter.Id, matter.Code, matter.Status });
    }

    /// <summary>
    /// 事项：批准，校验当前审批环节、申请人回避与权限。
    /// </summary>
    [HttpPost("{id:int}/approve")]
    public async Task<IActionResult> Approve(int id, [FromBody] MatterDecisionRequest request, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var matter = await db.Matters.Include(m => m.Type).FirstOrDefaultAsync(m => m.Id == id, ct);
        if (matter is null) return NotFound();
        if (matter.Status is not (MatterStatus.Submitted or MatterStatus.InReview))
            return BadRequest("该事项当前不处于审批阶段。");
        if (matter.ApplicantId == member.Id)
            return BadRequest("不得审批本人提交的事项，请由其他有权人员办理。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        var step = await db.MatterSteps.Where(s => s.MatterId == id &&
                                                   s.Decision == ApprovalDecision.Pending)
            .OrderBy(s => s.Order).FirstOrDefaultAsync(ct);
        if (step is null) return BadRequest("没有待审批环节。");

        var isFounder = await context.IsFounderAsync(member.Id, ct);
        if (step.Order != matter.CurrentStep) return BadRequest("审批环节已变更，请刷新。");
        var allowed = step.RoleCode is not null
            ? await context.ActiveAppointments(member.Id).AnyAsync(a => a.Role!.Code == step.RoleCode, ct)
            : isFounder || (step.OrgUnitId is not null && managed.Contains(step.OrgUnitId.Value));
        if (!allowed) return StatusCode(403, new { title = "无权操作", detail = "您不具该环节审批权。" });

        step.Decision = request.Approve ? ApprovalDecision.Approved : ApprovalDecision.Rejected;
        step.DecidedById = member.Id;
        step.DecidedAt = DateTime.UtcNow;
        step.Remark = request.Remark?.Trim();

        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = id, Action = request.Approve ? "approved" : "rejected",
            Detail = request.Remark ?? (request.Approve ? "批准" : "驳回"), ByMemberId = member.Id
        });

        if (!request.Approve)
        {
            matter.Status = MatterStatus.Rejected;
            await db.SaveChangesAsync(ct);
            await notifier.SendAsync(matter.ApplicantId, $"事项被驳回：{matter.Title}",
                $"{matter.Code} 于审批环节被驳回。{request.Remark}",
                NotificationType.System, "matter", id, ct);
            return Ok(new { matter.Status });
        }

        var remaining = await db.MatterSteps.CountAsync(s => s.MatterId == id && s.Id != step.Id &&
                                                              s.Decision == ApprovalDecision.Pending, ct);
        if (remaining == 0)
        {
            matter.Status = MatterStatus.Approved;
            matter.CurrentStep = 0;
        }
        else
        {
            matter.Status = MatterStatus.InReview;
            matter.CurrentStep = step.Order + 1;
        }

        await db.SaveChangesAsync(ct);

        if (matter.Status == MatterStatus.Approved)
        {
            await notifier.SendAsync(matter.ApplicantId, $"事项已批准：{matter.Title}",
                $"{matter.Code} 已完成审批，等待办结。", NotificationType.System, "matter", id, ct);
        }
        else
        {
            var next = await db.MatterSteps.FirstOrDefaultAsync(s => s.MatterId == id &&
                                                                     s.Decision == ApprovalDecision.Pending, ct);
            if (next?.OrgUnitId is not null)
                await notifier.NotifyOrgUnitAdminsAsync(next.OrgUnitId.Value, $"待审批：{matter.Title}",
                    $"{matter.Code} 已呈至本机关，请审批。", NotificationType.System, "matter", id, ct);
            else if (next?.RoleCode is not null)
                await NotifyRoleAsync(next.RoleCode, $"待审批：{matter.Title}",
                    $"{matter.Code} 已呈至「{next.RoleCode}」职务，请审批。", id, ct);
        }

        return Ok(new { matter.Status, matter.CurrentStep });
    }

    /// <summary>
    /// 事项：办结事项，写办理结果并进入可归档状态。
    /// </summary>
    [HttpPost("{id:int}/complete")]
    public async Task<IActionResult> Complete(int id, [FromBody] MatterCompleteRequest request, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var matter = await db.Matters.Include(m => m.Type).FirstOrDefaultAsync(m => m.Id == id, ct);
        if (matter is null) return NotFound();
        if (matter.Status != MatterStatus.Approved) return BadRequest("仅已批准事项可办结。");
        if (matter.ApplicantId == member.Id) return Forbidden("申请人不得办结自己的事项。");
        if (matter.FeeAmount > 0 && matter.FeeStatus is not (MatterFeeStatus.Paid or MatterFeeStatus.Waived))
            return BadRequest("该事项尚欠费，须先登记收费。");
        if (matter.Type!.RequiresAttachment &&
            !await db.MatterAttachments.AnyAsync(a => a.MatterId == id, ct))
            return BadRequest("该事项要求附件，请先上传后再办结。");

        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        if (!await context.IsFounderAsync(member.Id, ct) && !managed.Contains(matter.OrgUnitId))
            return StatusCode(403, new { title = "无权操作", detail = "仅办理机关管理员可办结。" });

        var certificateNo = !string.IsNullOrWhiteSpace(matter.Type!.CertificatePrefix)
            ? await sequence.NextAsync(matter.Type.CertificatePrefix, DateTime.UtcNow.Year, ct)
            : null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockMatterAsync(id, ct);
        if (await HasPendingAsync(id, ct)) return BadRequest("请先处理收费申请。");
        matter.Status = MatterStatus.Completed;
        matter.CompletedAt = DateTime.UtcNow;
        matter.Result = request.Result;
        matter.CertificateNo = certificateNo;

        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = id, Action = "completed",
            Detail = string.IsNullOrWhiteSpace(request.Result) ? "办结" : request.Result,
            ByMemberId = member.Id
        });

        await db.SaveChangesAsync(ct);
        await notifier.SendAsync(matter.ApplicantId, $"事项已办结：{matter.Title}",
            $"{matter.Code} 已办结。{request.Result}", NotificationType.System, "matter", id, ct);
        await audit.WriteAsync(member.Id, "matter.complete", "matter", $"办结 {matter.Code}", ct: ct);
        await tx.CommitAsync(ct);

        return Ok(new { matter.Status, matter.CertificateNo });
    }

    private static MatterCharge NewCharge(MatterType type, OrgUnit orgUnit, decimal amount)
    {
        if (string.IsNullOrWhiteSpace(type.FeeNote))
            throw new DomainRuleException("尚未公示收费依据，请联系办理机关补充后再办理。");
        return new MatterCharge
        {
            Project = type.Name, Basis = type.FeeNote.Trim(), Collector = orgUnit.Name,
            AmountCents = WalletPosting.ToCents(amount)
        };
    }

    /// <summary>申请人自助支付与管理人员确认线下收款互斥，后者无权代扣任何会员余额。</summary>
    [HttpPost("{id:int}/pay")]
    public async Task<IActionResult> Pay(int id, [FromBody] MatterPayRequest request, CancellationToken ct = default)
    {
        var method = request.Method?.Trim().ToLowerInvariant() ?? "manual";
        if (method is not ("manual" or "wallet")) return BadRequest("不支持的缴费方式。");
        var wallet = method == "wallet";
        var member = wallet ? await context.RequireMemberAsync(ct) : await context.RequireAdministrativeAsync(ct);
        if (member.Status != MemberStatus.Active) return Forbidden("仅在册会员可办理缴费。");
        var matter = await db.Matters.AsNoTracking().Include(m => m.Applicant).Include(m => m.Type)
            .Include(m => m.OrgUnit).SingleOrDefaultAsync(m => m.Id == id, ct);
        if (matter is null) return NotFound();
        if (wallet)
        {
            if (matter.ApplicantId != member.Id) return Forbidden("仅申请人本人可使用钱包缴费。");
            if (!string.IsNullOrWhiteSpace(request.ReceiptNo)) return BadRequest("钱包缴费的票据编号由系统生成。");
        }
        else if (matter.ApplicantId == member.Id ||
                 !(await context.IsFounderAsync(member.Id, ct) || await context.CanManageAsync(member.Id, matter.OrgUnitId, ct)))
            return Forbidden("仅办理机关管理员可登记线下收款，申请人须回避。");

        if (matter.Status != MatterStatus.Approved || matter.FeeStatus != MatterFeeStatus.Unpaid || matter.ReceiptNo != null)
            return BadRequest("仅已批准且尚未缴费的事项可收款。");
        var amountCents = WalletPosting.ToCents(matter.FeeAmount);
        // 不得用升级后的新价目冒充历史申请时已经公示的依据。
        var charge = await db.MatterCharges.SingleOrDefaultAsync(c => c.MatterId == id, ct);
        if (charge == null) return BadRequest("缺少原收费快照，请按公示标准重新申请。");
        if (charge.AmountCents != amountCents || charge.PaidAt != null || charge.ReceiptNo != null ||
            string.IsNullOrWhiteSpace(charge.Basis)) return BadRequest("收费记录不一致，请联系办理机关核对。");

        // 独立取号允许失败留空号，但绝不能在 SQLite 写事务中再开启另一条写连接。
        var receiptNo = string.IsNullOrWhiteSpace(request.ReceiptNo)
            ? await sequence.NextAsync("RCPT", DateTime.UtcNow.Year, ct)
            : request.ReceiptNo.Trim();
        if (receiptNo.Length > 40 || receiptNo.Any(char.IsControl)) return BadRequest("票据编号格式错误或超过 40 字符。");
        if (await db.Matters.AnyAsync(m => m.Id != id && m.ReceiptNo == receiptNo, ct))
            throw new DomainRuleException("票据编号已被其他事项使用。");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = DateTime.UtcNow;
        await db.Members.Where(a => a.Id == matter.ApplicantId).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, a => a.Status), ct);
        // 先锁定唯一的未缴事项，防止并发线下登记、自助扣款或撤回。下游任一步失败均回滚。
        var changed = await db.Matters.Where(m => m.Id == id && m.ApplicantId == matter.ApplicantId &&
                m.Status == MatterStatus.Approved && m.FeeStatus == MatterFeeStatus.Unpaid &&
                m.ReceiptNo == null && m.FeeAmount == matter.FeeAmount)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.FeeStatus, MatterFeeStatus.Paid)
                .SetProperty(m => m.ReceiptNo, receiptNo), ct);
        if (changed != 1) throw new DbUpdateConcurrencyException();
        if (await HasPendingAsync(id, ct)) return BadRequest("请先处理收费申请。");
        await CheckYearAsync(matter.ApplicantId, amountCents, now, ct);

        long? balanceCents = null;
        if (wallet)
            balanceCents = await WalletPosting.PostAsync(db, new WalletEntry
            {
                MemberId = member.Id, MatterId = id, AmountCents = -amountCents, ReceiptNo = receiptNo, CreatedAt = now
            }, ct);

        charge.ReceiptNo = receiptNo;
        charge.Method = method;
        charge.Payer = matter.Applicant!.DisplayName;
        charge.Handler = wallet ? "平台自动扣款" : member.DisplayName;
        charge.PaidAt = now;

        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = id, Action = "paid", CreatedAt = now, ByMemberId = member.Id,
            Detail = $"{(wallet ? "钱包缴费" : "线下收款")} {matter.FeeAmount:0.00} 元，票据 {receiptNo}"
        });
        try
        {
            await audit.WriteAsync(member.Id, "matter.pay", "matter",
                $"{matter.Code} {method} 收款 {amountCents} 分，票据 {receiptNo}", ClientIp, ClientAgent, ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (WalletPosting.IsDuplicate(e))
        {
            throw new DomainRuleException("票据或收费流水已存在，请刷新后核对。");
        }
        return Ok(new { feeStatus = MatterFeeStatus.Paid, receiptNo, balanceCents, charge });
    }

    /// <summary>
    /// 事项：撤回或取消，校验当前状态与发起人。
    /// </summary>
    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var matter = await LockMatterAsync(id, ct);
        if (matter.ApplicantId != member.Id && !await context.CanManageAsync(member.Id, matter.OrgUnitId, ct))
            return StatusCode(403, new { title = "无权操作", detail = "仅申请人或管理员可撤销。" });
        if (matter.Status is not (MatterStatus.Submitted or MatterStatus.InReview or MatterStatus.Approved))
            return BadRequest("该状态不可撤销。");
        if (matter.FeeStatus == MatterFeeStatus.Paid)
            return BadRequest("该事项已收费，须先办理退费后方可撤销。");

        if (await HasPendingAsync(id, ct)) return BadRequest("请先处理收费申请。");
        matter.Status = MatterStatus.Cancelled;
        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = id, Action = "cancelled", Detail = "撤销", ByMemberId = member.Id
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "matter.cancel", "matter", $"撤销 {matter.Code}", ct: ct);
        await tx.CommitAsync(ct);
        return Ok(new { matter.Status });
    }

    /// <summary>在事项下留言；申请人、办理机关与审批人可见，写入办理留痕。</summary>
    [HttpPost("{id:int}/comments")]
    public async Task<IActionResult> Comment(int id, [FromBody] MatterCommentRequest request, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var matter = await db.Matters.Include(m => m.Type).FirstOrDefaultAsync(m => m.Id == id, ct);
        if (matter is null) return NotFound();

        var content = request.Content?.Trim();
        if (string.IsNullOrWhiteSpace(content)) return BadRequest("留言不可为空。");
        if (content.Length > 1000) return BadRequest("留言不应超过 1000 字。");

        if (!await CanAccessAsync(matter, member.Id, ct)) return Forbidden("您不参与该事项，不能留言。");

        var evt = new MatterEvent
        {
            MatterId = id, Action = "comment", Detail = content,
            ByMemberId = member.Id, CreatedAt = DateTime.UtcNow
        };
        db.MatterEvents.Add(evt);
        await db.SaveChangesAsync(ct);

        if (matter.ApplicantId != member.Id)
            await notifier.SendAsync(matter.ApplicantId, $"事项有新留言：{matter.Title}",
                $"{matter.Code}：{content}", NotificationType.System, "matter", id, ct);
        else
            await notifier.NotifyOrgUnitAdminsAsync(matter.OrgUnitId, $"事项留言：{matter.Title}",
                $"{member.DisplayName}：{content}", NotificationType.System, "matter", id, ct);

        return Ok(new { evt.Id, evt.Action, evt.Detail, evt.CreatedAt, by = member.DisplayName });
    }

    /// <summary>
    /// 事项：归档，保留历史并停止现行流通。
    /// </summary>
    [HttpPost("{id:int}/archive")]
    public async Task<IActionResult> Archive(int id, CancellationToken ct = default)
    {
        var member = await context.RequireAdministrativeAsync(ct);
        var matter = await db.Matters.FindAsync(new object[] { id }, ct);
        if (matter is null) return NotFound();
        if (matter.ArchivedAt is not null) return BadRequest("该事项已归档。");
        if (matter.Status is not (MatterStatus.Completed or MatterStatus.Rejected or MatterStatus.Cancelled))
            return BadRequest("仅已办结、已驳回或已撤销事项可归档。");
        var managed = await hierarchy.ManagedScopeAsync(member.Id, ct);
        if (!await context.IsFounderAsync(member.Id, ct) && !managed.Contains(matter.OrgUnitId))
            return StatusCode(403, new { title = "无权操作", detail = "仅办理机关管理员可归档。" });

        var archiveRef = await sequence.NextAsync("ARCH", DateTime.UtcNow.Year, ct);
        matter.ArchivedAt = DateTime.UtcNow;
        matter.ArchiveRef = archiveRef;
        matter.Status = MatterStatus.Archived;
        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = id, Action = "archived", Detail = $"归档 {matter.ArchiveRef}", ByMemberId = member.Id
        });

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "matter.archive", "matter", $"归档 {matter.Code} {matter.ArchiveRef}", ct: ct);
        return Ok(new { matter.ArchiveRef, matter.Status });
    }

    /// <summary>
    /// 事项：上传附件，校验文件类型、大小与业务归属。
    /// </summary>
    [HttpPost("{id:int}/attachments")]
    public async Task<IActionResult> Upload(int id, IFormFile file, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var matter = await db.Matters.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (matter is null) return NotFound();
        if (matter.Status is MatterStatus.Cancelled or MatterStatus.Archived)
            return BadRequest("已撤销或已归档事项不能补件。");
        if (!await CanAccessAsync(matter, member.Id, ct)) return Forbidden("无权为该事项上传附件。");
        if (file is null || file.Length == 0) return BadRequest("请选择文件。");

        await using var stream = file.OpenReadStream();
        var saved = await storage.SaveAsync(stream, file.FileName, ct);

        var attachment = new MatterAttachment
        {
            MatterId = id, FileName = Path.GetFileName(file.FileName),
            StoredPath = saved.RelativePath, Size = saved.Size, Sha256 = saved.Hash,
            UploadedById = member.Id
        };
        db.MatterAttachments.Add(attachment);
        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = id, Action = "attachment", Detail = $"补件 {attachment.FileName}", ByMemberId = member.Id
        });
        await db.SaveChangesAsync(ct);

        return Ok(new { attachment.Id, attachment.FileName, attachment.Size });
    }

    /// <summary>
    /// 事项：下载附件，校验当前会员的可见范围。
    /// </summary>
    [HttpGet("{id:int}/attachments/{attachmentId:int}/download")]
    public async Task<IActionResult> Download(int id, int attachmentId, CancellationToken ct = default)
    {
        var member = await context.RequireMemberAsync(ct);
        var matter = await db.Matters.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (matter is null) return NotFound();
        if (!await CanAccessAsync(matter, member.Id, ct)) return Forbidden("无权下载该附件。");

        var attachment = await db.MatterAttachments.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == attachmentId && a.MatterId == id, ct);
        if (attachment is null) return NotFound();

        var path = storage.Resolve(attachment.StoredPath);
        if (!System.IO.File.Exists(path)) return NotFound();
        return PhysicalFile(path, "application/octet-stream", attachment.FileName);
    }

    // 非本机关管理员不因具备任意管理职务就能查阅其他机关的办理材料、票据和附件。
    private async Task<bool> CanAccessAsync(Matter matter, int memberId, CancellationToken ct)
    {
        if (matter.ApplicantId == memberId || await context.IsFounderAsync(memberId, ct)) return true;
        var managed = await hierarchy.ManagedScopeAsync(memberId, ct);
        if (managed.Contains(matter.OrgUnitId)) return true;
        var roles = await context.ActiveAppointments(memberId).Select(a => a.Role!.Code).Distinct().ToListAsync(ct);
        return await ParticipatesAsync(matter.Id, managed, roles, ct);
    }

    private Task<bool> ParticipatesAsync(int id, HashSet<int> managed, List<string> roles, CancellationToken ct) =>
        db.MatterSteps.AnyAsync(s => s.MatterId == id &&
            ((s.OrgUnitId != null && managed.Contains(s.OrgUnitId.Value)) ||
             (s.RoleCode != null && roles.Contains(s.RoleCode))), ct);

    private static string? ValidateType(MatterTypeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Code)) return "事项代码不可为空。";
        if (!System.Text.RegularExpressions.Regex.IsMatch(request.Code.Trim(), "^[A-Z0-9][A-Z0-9-]{1,23}$"))
            return "事项代码应为 2—24 位大写字母、数字或连字符。";
        if (string.IsNullOrWhiteSpace(request.Name)) return "事项名称不可为空。";
        if (string.IsNullOrWhiteSpace(request.NumberPrefix)) return "编号前缀不可为空。";
        if (!System.Text.RegularExpressions.Regex.IsMatch(request.NumberPrefix.Trim(), "^[A-Z0-9]{1,8}$"))
            return "编号前缀应为 1—8 位大写字母或数字。";
        if (string.IsNullOrWhiteSpace(request.Category)) return "事项分类不可为空。";
        if (request.SlaDays is < 0 or > 365) return "办理时限应在 0—365 日。";
        if (!Enum.TryParse<MatterApprovalMode>(request.ApprovalMode, true, out var mode) || !Enum.IsDefined(mode))
            return "审批方式应为 TargetChain、RoleCode 或 Auto。";
        if (mode == MatterApprovalMode.RoleCode && string.IsNullOrWhiteSpace(request.ApproverRoleCode))
            return "按职务审批时须指定职务代码。";
        if (request.FeeAmount < 0) return "收费金额不可为负。";
        if (request.FeeAmount > 50) return "会员单项收费不得超过 50 元。";
        if (request.FeeAmount != decimal.Round(request.FeeAmount, 2)) return "收费金额最多保留两位小数。";
        if (request.FeeAmount > 0 && string.IsNullOrWhiteSpace(request.FeeNote)) return "收费事项须填写并公示收费依据。";
        if (request.FeeNote?.Trim().Length > 120) return "收费说明最多 120 字。";
        if (!string.IsNullOrWhiteSpace(request.CertificatePrefix) &&
            !System.Text.RegularExpressions.Regex.IsMatch(request.CertificatePrefix.Trim(), "^[A-Z0-9]{1,8}$"))
            return "出证前缀应为 1—8 位大写字母或数字。";

        var schema = MatterRules.ValidateSchema(request.FormSchema);
        if (!schema.Ok) return schema.Error;
        return null;
    }

    private async Task<bool> RoleExistsAsync(MatterTypeRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<MatterApprovalMode>(request.ApprovalMode, true, out var mode) ||
            mode != MatterApprovalMode.RoleCode)
            return true;
        var code = request.ApproverRoleCode?.Trim();
        return !string.IsNullOrWhiteSpace(code) &&
               await db.Roles.AnyAsync(r => r.Code == code, ct);
    }

    private async Task NotifyRoleAsync(string? roleCode, string title, string body, int matterId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(roleCode)) return;
        var memberIds = await db.Appointments.AsNoTracking()
            .Where(a => a.RevokedAt == null && (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                        a.Role!.Code == roleCode && a.Member!.Status == MemberStatus.Active)
            .Select(a => a.MemberId)
            .Distinct()
            .ToListAsync(ct);
        foreach (var memberId in memberIds)
            await notifier.SendAsync(memberId, title, body, NotificationType.System, "matter", matterId, ct);
    }

    private static void Apply(MatterType type, MatterTypeRequest request)
    {
        type.Code = request.Code.Trim();
        type.Name = request.Name.Trim();
        type.Category = request.Category?.Trim() ?? "";
        type.Description = request.Description?.Trim() ?? "";
        type.FormSchema = string.IsNullOrWhiteSpace(request.FormSchema) ? "[]" : request.FormSchema;
        type.NumberPrefix = request.NumberPrefix.Trim().ToUpperInvariant();
        type.SlaDays = request.SlaDays;
        type.ApprovalMode = Enum.Parse<MatterApprovalMode>(request.ApprovalMode, true);
        type.ApproverRoleCode = type.ApprovalMode == MatterApprovalMode.RoleCode
            ? request.ApproverRoleCode?.Trim()
            : null;
        type.FeeAmount = request.FeeAmount;
        type.FeeNote = request.FeeNote?.Trim();
        type.CertificatePrefix = string.IsNullOrWhiteSpace(request.CertificatePrefix)
            ? null : request.CertificatePrefix.Trim().ToUpperInvariant();
        type.RequiresAttachment = request.RequiresAttachment;
        type.IsActive = request.IsActive;
        type.SortOrder = request.SortOrder;
    }
}





