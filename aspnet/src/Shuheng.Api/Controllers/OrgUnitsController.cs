// ─────────────────────────────────────────────────────────────
// 文件：OrgUnitsController.cs
// 说明：机关树与席位模型。维护机关层级、类型、代码、上级与启停；大会、常委会、审计席、中央工作局为纲要特设机构，不能任意新建、改性质或停用；席位字段不由普通编辑接口修改。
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

public sealed record OrgUnitRequest(string Name, string? ShortName, string Code, string? Description,
    OrgUnitType Type, int? ParentId, int SortOrder);

[Route("api/org-units")]
/// <summary>
/// 机关树与席位模型。维护机关层级、类型、代码、上级与启停；大会、常委会、审计席、中央工作局为纲要特设机构，不能任意新建、改性质或停用；席位字段不由普通编辑接口修改。
/// </summary>
public sealed class OrgUnitsController(
    ShuhengDbContext db,
    MemberContext context,
    OrgHierarchyService hierarchy,
    AuditService audit) : ApiControllerBase
{
    /// <summary>
    /// 机关：读取机关树，按管辖范围收敛节点。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Tree([FromQuery] bool operational = false, CancellationToken ct = default)
    {
        await context.RequireMemberAsync(ct);
        var query = db.OrgUnits.AsNoTracking().AsQueryable();
        if (operational)
            query = query.Where(u => u.Type != OrgUnitType.Assembly && u.Type != OrgUnitType.StandingCommittee && u.Type != OrgUnitType.AuditBoard);

        var units = await query
            .Select(u => new
            {
                u.Id, u.Name, u.ShortName, u.Code, u.Type, u.ParentId, u.Level, u.SortOrder,
                u.Description, u.IsActive,
                isAssembly = u.Type == OrgUnitType.Assembly,
                isGovernanceBody = u.Type == OrgUnitType.Assembly ||
                                   u.Type == OrgUnitType.StandingCommittee ||
                                   u.Type == OrgUnitType.AuditBoard,
                u.SeatLimit, u.SeatPolicy, u.SelectionMode, u.TermMonths, u.MaxConsecutiveTerms, u.SeatRoleCodes,
                seatsFilled = db.Appointments.Count(a => a.OrgUnitId == u.Id && a.RevokedAt == null &&
                                                         (a.EndAt == null || a.EndAt > DateTime.UtcNow)),
                memberCount = db.Members.Count(m => m.OrgUnitId == u.Id && m.Status == MemberStatus.Active),
                adminCount = db.Appointments.Count(a => a.OrgUnitId == u.Id && a.RevokedAt == null &&
                                                        (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                                                        a.Role!.IsAdministrative)
            })
            .OrderBy(u => u.Level).ThenBy(u => u.SortOrder)
            .ToListAsync(ct);

        return Ok(units);
    }

    /// <summary>申请入会时展示可选机关；大会、常委会、审计席与中央工作局不作为申请目标。</summary>
    [HttpGet("public")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public async Task<IActionResult> Public(CancellationToken ct) =>
        Ok(await db.OrgUnits.AsNoTracking()
            .Where(u => u.IsActive && u.Type != OrgUnitType.Assembly && u.Type != OrgUnitType.StandingCommittee
                && u.Type != OrgUnitType.AuditBoard && u.Code != "BUREAU")
            .OrderBy(u => u.Level).ThenBy(u => u.SortOrder)
            .Select(u => new { u.Id, u.Name, u.Level, u.Type })
            .ToListAsync(ct));

    /// <summary>
    /// 机关：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        await context.RequireMemberAsync(ct);
        var unit = await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new KeyNotFoundException("机关不存在。");

        var path = new List<object>();
        foreach (var ancestorId in (await hierarchy.AncestorsAsync(id, ct)).Reverse())
        {
            var ancestor = await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ancestorId, ct);
            if (ancestor is not null) path.Add(new { ancestor.Id, ancestor.Name, ancestor.Type });
        }

        var members = await db.Members.AsNoTracking()
            .Where(m => m.OrgUnitId == id && m.Status != MemberStatus.Deleted)
            .Select(m => new { m.Id, m.Handle, m.DisplayName, m.Status })
            .ToListAsync(ct);

        var seats = await db.Appointments.AsNoTracking()
            .Where(a => a.OrgUnitId == id && a.RevokedAt == null && (a.EndAt == null || a.EndAt > DateTime.UtcNow))
            .Include(a => a.Role).Include(a => a.Member)
            .Select(a => new
            {
                a.Id, a.MemberId, member = a.Member!.DisplayName, role = a.Role!.Name, roleCode = a.Role.Code,
                a.StartAt, a.EndAt, a.TermNo
            })
            .ToListAsync(ct);

        return Ok(new
        {
            unit.Id, unit.Name, unit.ShortName, unit.Code, unit.Type, unit.ParentId,
            unit.Level, unit.Description, unit.IsActive, unit.CreatedAt,
            unit.SeatLimit, unit.SeatPolicy, unit.SelectionMode, unit.TermMonths,
            unit.MaxConsecutiveTerms, unit.SeatRoleCodes, seats, path, members
        });
    }

    /// <summary>
    /// 机关：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(OrgUnitRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (!Enum.IsDefined(request.Type))
            throw new DomainRuleException("机关类型无效。");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainRuleException("机关名称不可为空。");
        if (request.Type is OrgUnitType.Assembly or OrgUnitType.StandingCommittee or OrgUnitType.AuditBoard or OrgUnitType.Bureau)
            throw new DomainRuleException("全体会员大会及其常务机构、审计席、中央工作局依纲要设立，不由机关管理页任意新建。");
        var code = (request.Code ?? "").Trim().ToUpperInvariant();
        if (code.Length < 2) throw new DomainRuleException("机关代码至少两位。");
        if (await db.OrgUnits.AnyAsync(u => u.Code == code, ct)) throw new DomainRuleException("机关代码已存在。");

        var level = 1;
        if (request.ParentId is not null)
        {
            var parent = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.ParentId && u.IsActive, ct)
                         ?? throw new DomainRuleException("上级机关不存在或已停用。");
            if (parent.Type is OrgUnitType.Assembly or OrgUnitType.StandingCommittee or OrgUnitType.AuditBoard)
                throw new DomainRuleException("大会及其常务机构、审计席不领导常设行政层级，不能作为上级机关。");
            level = parent.Level + 1;
        }

        var unit = new OrgUnit
        {
            Name = request.Name.Trim(),
            ShortName = string.IsNullOrWhiteSpace(request.ShortName) ? request.Name.Trim() : request.ShortName.Trim(),
            Code = code,
            Description = request.Description ?? "",
            Type = request.Type,
            ParentId = request.ParentId,
            Level = level,
            SortOrder = request.SortOrder
        };

        db.OrgUnits.Add(unit);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "新设机关", "admin", unit.Name, ClientIp, ClientAgent, ct);
        return Ok(new { unit.Id });
    }

    /// <summary>
    /// 机关：修改记录，受状态机与字段冻结约束。
    /// </summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, OrgUnitRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (!Enum.IsDefined(request.Type))
            throw new DomainRuleException("机关类型无效。");
        var unit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new KeyNotFoundException("机关不存在。");

        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainRuleException("机关名称不可为空。");
        var code = (request.Code ?? "").Trim().ToUpperInvariant();
        if (code.Length < 2) throw new DomainRuleException("机关代码至少两位。");
        if (await db.OrgUnits.AnyAsync(u => u.Code == code && u.Id != id, ct))
            throw new DomainRuleException("机关代码已被其它机关占用。");

        if (request.ParentId == id) throw new DomainRuleException("不能以自身为上级机关。");
        if ((unit.Code is "ASSEMBLY" or "ASSEMBLY_STANDING" or "AUDIT_BOARD" or "BUREAU") && code != unit.Code)
            throw new DomainRuleException("大会、常委会、审计席与中央工作局的代码由纲要固定，不能修改。");

        var governanceType = (OrgUnitType t) => t is OrgUnitType.Assembly or OrgUnitType.StandingCommittee or OrgUnitType.AuditBoard;
        if (governanceType(unit.Type) && request.Type != unit.Type)
            throw new DomainRuleException("大会、常委会与审计席的机关性质不可改为普通常设机关。");
        if (!governanceType(unit.Type) && governanceType(request.Type))
            throw new DomainRuleException("不得把普通机关改为大会、常委会或审计席；此类机构应依纲要专设。");
        if (request.Type == OrgUnitType.Bureau && unit.Code != "BUREAU")
            throw new DomainRuleException("中央工作局为纲要固定机构，不得把普通机关改为工作局。");
        if (unit.Code == "BUREAU" && request.Type != OrgUnitType.Bureau)
            throw new DomainRuleException("中央工作局为固定二席之最高行政机关，机关性质不可变更。");
        if (unit.Code is "ASSEMBLY_STANDING" or "AUDIT_BOARD" && request.ParentId is not null)
            throw new DomainRuleException("常委会与审计席为独立选举机构，不隶属于行政上级。");
        if (unit.Code == "BUREAU" && request.ParentId is not null)
            throw new DomainRuleException("中央工作局为顶级机关，不隶属于任何上级。");

        if (unit.Type == OrgUnitType.Assembly)
        {
            if (request.ParentId is not null)
                throw new DomainRuleException("全体会员大会非常设，不隶属于任何机关。");
            unit.ParentId = null;
            unit.Level = 1;
            unit.Type = OrgUnitType.Assembly;
        }
        else if (request.ParentId is not null)
        {
            var descendants = await hierarchy.DescendantsAsync(id, ct);
            if (descendants.Contains(request.ParentId.Value))
                throw new DomainRuleException("不能将机关迁至其下级机关之下。");

            var parent = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.ParentId && u.IsActive, ct)
                         ?? throw new DomainRuleException("上级机关不存在或已停用。");
            if (parent.Type is OrgUnitType.Assembly or OrgUnitType.StandingCommittee or OrgUnitType.AuditBoard)
                throw new DomainRuleException("大会及其常务机构、审计席不领导常设行政层级，不能作为上级机关。");
            unit.ParentId = request.ParentId;
            unit.Level = parent.Level + 1;
        }
        else
        {
            unit.ParentId = null;
            unit.Level = 1;
        }

        unit.Name = request.Name.Trim();
        unit.Code = code;
        unit.ShortName = string.IsNullOrWhiteSpace(request.ShortName) ? unit.Name : request.ShortName.Trim();
        unit.Description = request.Description ?? unit.Description;
        unit.Type = request.Type;
        unit.SortOrder = request.SortOrder;

        // 迁址会改变整个子树的层级；只改当前节点的 Level 会让下级层级永久错乱。
        var all = await db.OrgUnits.ToListAsync(ct);
        void ApplyLevel(int parentId, int parentLevel)
        {
            foreach (var child in all.Where(u => u.ParentId == parentId))
            {
                child.Level = parentLevel + 1;
                ApplyLevel(child.Id, child.Level);
            }
        }
        ApplyLevel(unit.Id, unit.Level);

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "修改机关", "admin", unit.Name, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 机关：停用机关，特设机构与仍有在任成员的机关受保护。
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Deactivate(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var unit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new KeyNotFoundException("机关不存在。");

        if (unit.Type is OrgUnitType.Assembly or OrgUnitType.StandingCommittee or OrgUnitType.AuditBoard)
            throw new DomainRuleException("全体会员大会及其常务机构、审计席为纲要特设机构，不能停用。");
        if (unit.Code == "BUREAU")
            throw new DomainRuleException("中央工作局为固定二席之最高行政机关，不能停用。");
        if (await db.OrgUnits.AnyAsync(u => u.ParentId == id && u.IsActive, ct))
            throw new DomainRuleException("尚有下级机关，不能停用。");
        if (await db.Members.AnyAsync(m => m.OrgUnitId == id && m.Status == MemberStatus.Active, ct))
            throw new DomainRuleException("仍有在册会员，不能停用。");
        if (await db.Appointments.AnyAsync(a => a.OrgUnitId == id && a.RevokedAt == null &&
                                               (a.EndAt == null || a.EndAt > DateTime.UtcNow), ct))
            throw new DomainRuleException("仍有在任职务，须先依程序免职或完成改选，不能停用。");

        unit.IsActive = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "停用机关", "admin", unit.Name, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}




