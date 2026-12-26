// ─────────────────────────────────────────────────────────────
// 文件：MembersController.cs
// 说明：会员名录、资料维护、职务任命与免职。区分普通会员、护航人员、机构成员；会长与副会长席位只能由继承产生；选举/继承席位不能走普通免职；专门职务只能挂在其法定机关。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;
using Shuheng.Infrastructure.Security;

namespace Shuheng.Api.Controllers;

public sealed record MemberCreateRequest(string Handle, string Email, string Password, string? DisplayName,
    int? OrgUnitId, string? Contact, MemberCategory Category = MemberCategory.Client);

public sealed record MemberUpdateRequest(string? DisplayName, string? Nickname, string? Email, string? Contact,
    int? OrgUnitId, MemberStatus? Status, MemberCategory? Category = null);

public sealed record AppointmentRequest(int MemberId, int RoleId, int? OrgUnitId, string? Note);

/// <summary>
/// 会员名录、资料维护、职务任命与免职。区分普通会员、护航人员、机构成员；会长与副会长席位只能由继承产生；选举/继承席位不能走普通免职；专门职务只能挂在其法定机关。
/// </summary>
public sealed class MembersController(
    ShuhengDbContext db,
    MemberContext context,
    PasswordHasher hasher,
    AuditService audit) : ApiControllerBase
{
    /// <summary>
    /// 会员与职务：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? status,
        [FromQuery] int? orgUnitId, [FromQuery] string? category, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var viewer = await context.RequireMemberAsync(ct);
        // 通讯录只向普通会员展示公开字段；邮箱、最近登录与两步验证状态仅管理员可见，
        // 与 PHP 版保持一致，避免任何登录会员批量导出他人联系方式。
        var isAdmin = await context.IsAdministrativeAsync(viewer.Id, ct);
        var query = db.Members.AsNoTracking().Include(m => m.OrgUnit).AsQueryable();

        if (!string.IsNullOrWhiteSpace(q))
            query = isAdmin
                ? query.Where(m => m.Handle.Contains(q) || m.DisplayName.Contains(q) || m.Email.Contains(q))
                : query.Where(m => m.Handle.Contains(q) || m.DisplayName.Contains(q));

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<MemberStatus>(status, true, out var parsed))
            query = query.Where(m => m.Status == parsed);

        if (!string.IsNullOrWhiteSpace(category) && Enum.TryParse<MemberCategory>(category, true, out var parsedCategory))
            query = query.Where(m => m.Category == parsedCategory);

        if (orgUnitId is not null)
            query = query.Where(m => m.OrgUnitId == orgUnitId);

        var (skip, take, current, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        var rows = await query.OrderBy(m => m.Id).Skip(skip).Take(take)
            .Select(m => new
            {
                m.Id,
                m.Handle,
                m.DisplayName,
                m.Nickname,
                Email = isAdmin ? m.Email : null,
                m.Status,
                statusLabel = Labels.Of(m.Status),
                m.Category,
                categoryLabel = Labels.Of(m.Category),
                orgUnit = m.OrgUnit != null ? m.OrgUnit.Name : null,
                m.OrgUnitId,
                m.JoinedAt,
                LastLoginAt = isAdmin ? m.LastLoginAt : null,
                TotpEnabled = isAdmin && m.TotpEnabled
            })
            .ToListAsync(ct);

        var ids = rows.Select(r => r.Id).ToList();
        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => ids.Contains(a.MemberId) && a.RevokedAt == null &&
                        (a.EndAt == null || a.EndAt > DateTime.UtcNow))
            .Select(a => new { a.MemberId, role = a.Role!.Name, roleCode = a.Role.Code })
            .ToListAsync(ct);

        var items = rows.Select(r => new
        {
            r.Id, r.Handle, r.DisplayName, r.Nickname, r.Email, r.Status, r.statusLabel,
            r.Category, r.categoryLabel, r.orgUnit,
            r.OrgUnitId, r.JoinedAt, r.LastLoginAt, r.TotpEnabled,
            isFounder = appointments.Any(a => a.MemberId == r.Id && a.roleCode == "FOUNDER"),
            roles = appointments.Where(a => a.MemberId == r.Id).Select(a => a.role).ToList()
        }).ToList();

        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), total, current, size));
    }

    /// <summary>
    /// 会员与职务：读取详情，并校验参与人或管辖机关。
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Detail(int id, CancellationToken ct)
    {
        var viewer = await context.RequireMemberAsync(ct);
        var member = await db.Members.AsNoTracking().Include(m => m.OrgUnit)
            .FirstOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new KeyNotFoundException("会员不存在。");
        // 会员详情同样区分公开资料与私密联系信息：只有本人或管理员可见邮箱、联系方式、
        // 游戏账号、最近登录与两步验证状态，避免任意会员通过编号遍历读取他人隐私。
        var canSeePrivate = viewer.Id == id || await context.IsAdministrativeAsync(viewer.Id, ct);

        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => a.MemberId == id).Include(a => a.Role).Include(a => a.OrgUnit)
            .OrderByDescending(a => a.StartAt)
            .Select(a => new
            {
                a.Id, role = a.Role!.Code, roleName = a.Role.Name,
                orgUnit = a.OrgUnit != null ? a.OrgUnit.Name : null, a.OrgUnitId, a.StartAt, a.EndAt, a.RevokedAt
            })
            .ToListAsync(ct);

        var qualifications = await db.Qualifications.AsNoTracking()
            .Where(q => q.MemberId == id)
            .Select(q => new { q.Id, q.Level, q.Status, q.CreatedAt })
            .ToListAsync(ct);

        var certificates = await db.CertificationHolders.AsNoTracking()
            .Where(h => h.MemberId == id).Include(h => h.Certification).Include(h => h.Level)
            .Select(h => new
            {
                h.Id, certification = h.Certification!.Name, level = h.Level!.Name,
                h.CertificateNo, h.IssuedAt, h.ExpiresAt, h.Status
            })
            .ToListAsync(ct);

        var hasPublicKey = await db.GpgKeys.AnyAsync(k => k.OwnerType == KeyOwnerType.Member &&
                                                          k.OwnerId == id && k.KeyType == KeyType.Public, ct);
        var isFounder = appointments.Any(a => a.RevokedAt == null &&
                                               (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                                               a.role == "FOUNDER");

        return Ok(new
        {
            member.Id,
            member.Handle,
            member.DisplayName,
            member.Nickname,
            Email = canSeePrivate ? member.Email : null,
            Contact = canSeePrivate ? member.Contact : null,
            BackupContact = canSeePrivate ? member.BackupContact : null,
            GameAccount = canSeePrivate ? member.GameAccount : null,
            GameId = canSeePrivate ? member.GameId : null,
            member.Specialties,
            member.Status,
            statusLabel = Labels.Of(member.Status),
            member.Category,
            categoryLabel = Labels.Of(member.Category),
            orgUnit = member.OrgUnit?.Name,
            orgUnitCode = member.OrgUnit?.Code,
            member.OrgUnitId,
            member.JoinedAt,
            LastLoginAt = canSeePrivate ? member.LastLoginAt : null,
            TotpEnabled = canSeePrivate && member.TotpEnabled,
            isFounder,
            appointments,
            qualifications,
            certificates,
            hasPublicKey
        });
    }

    /// <summary>
    /// 会员与职务：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(MemberCreateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        if (!Enum.IsDefined(request.Category))
            throw new DomainRuleException("会员类别无效。");
        var handle = (request.Handle ?? "").Trim();
        if (handle.Length < 2) throw new DomainRuleException("会内称谓过短。");
        if ((request.Password ?? "").Length < 8) throw new DomainRuleException("口令至少八位。");
        var email = (request.Email ?? "").Trim();
        if (!IsEmail(email)) throw new DomainRuleException("法定邮箱格式不正确。");
        if (await db.Members.AnyAsync(m => m.Handle == handle, ct)) throw new DomainRuleException("会内称谓已被使用。");
        if (await db.Members.AnyAsync(m => m.Email == email, ct)) throw new DomainRuleException("该邮箱已登记。");

        OrgUnit? orgUnit = null;
        if (request.Category == MemberCategory.Institutional)
        {
            if (request.OrgUnitId is null) throw new DomainRuleException("机构成员应选择所属机关或工作团。");
            var candidate = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.OrgUnitId && u.IsActive, ct);
            if (candidate is null || !candidate.AcceptsMembershipApplication())
                throw new DomainRuleException("所属机关不存在、已停用，或属于大会、常委会、审计席、中央工作局等不可由后台直接进入的机构。");
            orgUnit = candidate;
        }

        var member = new Member
        {
            Handle = handle,
            Email = email,
            PasswordHash = hasher.Hash(request.Password!),
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? handle : request.DisplayName!.Trim(),
            Nickname = handle,
            OrgUnitId = orgUnit?.Id,
            Category = request.Category,
            Contact = request.Contact ?? "",
            Status = MemberStatus.Active,
            ForcePasswordChange = true
        };

        db.Members.Add(member);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "新建会员", "admin",
            $"{member.Handle}；{Labels.Of(member.Category)}" + (orgUnit is null ? "；不加入机关" : $"；{orgUnit.Name}"),
            ClientIp, ClientAgent, ct);

        return Ok(new { member.Id });
    }

    /// <summary>
    /// 会员与职务：修改记录，受状态机与字段冻结约束。
    /// </summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, MemberUpdateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == id, ct)
                     ?? throw new KeyNotFoundException("会员不存在。");

        // 中央工作局是固定二席之最高行政机关，其成员档案与口令只能由本人或会长处理，
        // 防止普通管理员通过改资料、重置口令实质改变工作局组成。
        if (await IsCentralBureauMemberAsync(id, ct) &&
            actor.Id != id && !await context.IsFounderAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("中央工作局成员的档案与口令只能由本人或会长处理。");

        if (await context.IsFounderAsync(id, ct) && request.Status is not null && request.Status != MemberStatus.Active)
            throw new DomainRuleException("会长之身份依纲要超然，不受一般处分；如需处理请依罢免程序办理。");

        if (request.DisplayName is not null)
        {
            if (string.IsNullOrWhiteSpace(request.DisplayName)) throw new DomainRuleException("姓名不可为空。");
            member.DisplayName = request.DisplayName.Trim();
        }
        if (request.Nickname is not null) member.Nickname = request.Nickname.Trim();
        if (request.Email is not null)
        {
            var email = request.Email.Trim();
            if (!IsEmail(email)) throw new DomainRuleException("法定邮箱格式不正确。");
            if (email != member.Email)
            {
                if (await db.Members.AnyAsync(m => m.Email == email && m.Id != id, ct))
                    throw new DomainRuleException("该邮箱已被登记。");
                member.Email = email;
            }
        }
        if (request.Contact is not null) member.Contact = request.Contact;

        var category = request.Category ?? member.Category;
        if (category != MemberCategory.Institutional)
        {
            // 普通会员与护航人员不加入机关。若仍持有机关职务或管理职务，先免职再改类别，避免“无机关却有管理权”。
            var hasOrgAppointment = await db.Appointments.AnyAsync(a =>
                a.MemberId == id && a.RevokedAt == null && (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                (a.OrgUnitId != null || a.Role!.IsAdministrative), ct);
            if (hasOrgAppointment)
                throw new DomainRuleException("该会员仍持有机关或管理职务，请先免职，再改为普通会员或护航人员。");
            member.Category = category;
            member.OrgUnitId = null;
        }
        else
        {
            var orgUnitId = request.OrgUnitId ?? member.OrgUnitId;
            if (orgUnitId is null)
                throw new DomainRuleException("机构成员应选择所属机关或工作团。");

            // 只有真正变更机关时才校验“可否作为入会意向机关”；
            // 已在中央工作局等固定机构的成员，可由会长原样保存资料而不被误判为“新进入”。
            if (request.OrgUnitId is not null && request.OrgUnitId != member.OrgUnitId)
            {
                var candidate = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == orgUnitId && u.IsActive, ct);
                if (candidate is null || !candidate.AcceptsMembershipApplication())
                    throw new DomainRuleException("所属机关不存在、已停用，或属于大会、常委会、审计席、中央工作局等不可由后台直接进入的机构。");
                member.OrgUnitId = candidate.Id;
            }

            member.Category = MemberCategory.Institutional;
        }
        if (request.Status is not null)
        {
            // 封禁、除名只能由纪律程序或全体会员表决产生；待审批由入会申请产生；删除走终止程序。
            // 后台编辑只保留「在册／停权」两种日常状态，避免绕过纪律与表决。
            if (request.Status is not (MemberStatus.Active or MemberStatus.Suspended))
                throw new DomainRuleException("封禁、除名、待审批与删除状态不能在此直接修改；请依纪律、入会审批或终止程序办理。");
            member.Status = request.Status.Value;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "修改会员", "admin",
            $"{member.Handle}: {request.Status?.ToString() ?? "资料"}；{Labels.Of(member.Category)}",
            ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 会员与职务：重置口令，生成临时口令并强制下次改密。
    /// </summary>
    [HttpPost("{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == id, ct)
                     ?? throw new KeyNotFoundException("会员不存在。");

        if (await IsCentralBureauMemberAsync(id, ct) &&
            actor.Id != id && !await context.IsFounderAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("中央工作局成员的口令只能由本人或会长重置。");

        if (await context.IsFounderAsync(id, ct) && !await context.IsFounderAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("会长账号之口令重置须由会长本人办理。");

        var temporary = "Shuheng-" + Guid.NewGuid().ToString("N")[..10];
        member.PasswordHash = hasher.Hash(temporary);
        member.ForcePasswordChange = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "重置口令", "admin", member.Handle, ClientIp, ClientAgent, ct);

        return Ok(new { temporaryPassword = temporary, forcePasswordChange = true });
    }

    /// <summary>
    /// 会员与职务：列出职务字典，供任命与筛选使用。
    /// </summary>
    [HttpGet("roles")]
    public async Task<IActionResult> Roles(CancellationToken ct) =>
        Ok(await db.Roles.AsNoTracking().OrderByDescending(r => r.Rank)
            .Select(r => new { r.Id, r.Code, r.Name, r.Description, r.Rank, r.IsAdministrative })
            .ToListAsync(ct));

    /// <summary>
    /// 会员与职务：列出任职记录，包含任期与撤销状态。
    /// </summary>
    [HttpGet("{id:int}/appointments")]
    public async Task<IActionResult> Appointments(int id, CancellationToken ct) =>
        Ok(await db.Appointments.AsNoTracking().Where(a => a.MemberId == id)
            .Include(a => a.Role).Include(a => a.OrgUnit)
            .Select(a => new
            {
                a.Id, role = a.Role!.Name, roleCode = a.Role.Code,
                orgUnit = a.OrgUnit != null ? a.OrgUnit.Name : null, a.OrgUnitId, a.StartAt, a.EndAt,
                a.TermNo, a.RevokedAt,
                electionSeat = a.OrgUnit != null &&
                               (a.OrgUnit.SelectionMode == SelectionMode.Elected ||
                                a.OrgUnit.SelectionMode == SelectionMode.Succession) ||
                               a.Role.Code == "STANDING_COMMITTEE_MEMBER" || a.Role.Code == "AUDITOR" ||
                               a.Role.Code == "FOUNDER" || a.Role.Code == "VICE_FOUNDER"
            }).ToListAsync(ct));

    /// <summary>
    /// 会员与职务：任命职务，校验席位上限、法定机关与产生方式。
    /// </summary>
    [HttpPost("appointments")]
    public async Task<IActionResult> Appoint(AppointmentRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var target = await db.Members.FirstOrDefaultAsync(m => m.Id == request.MemberId, ct)
                     ?? throw new DomainRuleException("会员不存在。");
        if (target.Status != MemberStatus.Active)
            throw new DomainRuleException("仅现任会员可被任命职务。");
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == request.RoleId, ct)
                   ?? throw new DomainRuleException("职务不存在。");
        OrgUnit? orgUnit = null;
        if (request.OrgUnitId is not null)
        {
            orgUnit = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.OrgUnitId && u.IsActive, ct)
                      ?? throw new DomainRuleException("任职机关不存在或已停用。");
            if (orgUnit.Type.IsGovernanceBody())
                throw new DomainRuleException("大会、常委会与审计席不设可径行任命之职务；常委会与审计席成员应通过选举产生。");
        }
        if (orgUnit is not null && !await context.CanManageAsync(actor.Id, orgUnit.Id, ct))
            throw new UnauthorizedAccessException("只能在本人管辖机关内任命职务。");

        // 角色目录中的 FINANCE 刻意设为非行政职，
        // 但它与 SYSTEM_ADMIN 一样授予卡密钱包管理能力。
        // 这两种平台级关键职务只能由会长授予或撤销。
        if ((role.Code is "FINANCE" or "SYSTEM_ADMIN") && !await context.IsFounderAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("财务与系统管理员职务只能由会长授予。");
        if (role.IsAdministrative && orgUnit is null)
            throw new DomainRuleException("管理类职务应明确任职机关；普通会员身份不必任命。");

        // 在机关任职即成为机构成员；避免出现“类别仍为普通会员、却持有机关职务”的不一致状态。
        if (orgUnit is not null)
        {
            target.Category = MemberCategory.Institutional;
            target.OrgUnitId = orgUnit.Id;
        }

        // 会长、副会长之任免依纲要属会长职权，且只能由继承程序产生，不能走普通任命。
        if (role.Code is "FOUNDER" or "VICE_FOUNDER")
            throw new DomainRuleException("会长、副会长席位由继承程序产生，不得以普通任命设置。");

        // 专门职务只在其法定机关内生效，防止把常委会、审计、工委会职务挂到普通工作团而绕开选举或专门管辖。
        var expectedOrgCode = role.Code switch
        {
            "STANDING_COMMITTEE_MEMBER" => "ASSEMBLY_STANDING",
            "AUDITOR" => "AUDIT_BOARD",
            "COMMITTEE_MEMBER" => "COMMITTEE",
            "SECRETARY" => "SECRETARIAT",
            "BUREAU_STAFF" => "BUREAU_OFFICE",
            _ => null
        };
        if (expectedOrgCode is not null && orgUnit?.Code != expectedOrgCode)
            throw new DomainRuleException($"「{role.Name}」只能设于其法定机关。");
        if (role.Code == "SYSTEM_ADMIN" && orgUnit?.Code != "BUREAU_OFFICE")
            throw new DomainRuleException("系统管理员职务只能设于中央工作局办公室。");
        if (role.Code == "FINANCE" && orgUnit?.Code is not ("BUREAU_OFFICE" or "SECRETARIAT"))
            throw new DomainRuleException("财务职务只能设于工作局办公室或中央秘书处。");

        var duplicate = await db.Appointments.AnyAsync(a => a.MemberId == request.MemberId &&
                                                           a.RoleId == request.RoleId &&
                                                           a.OrgUnitId == request.OrgUnitId &&
                                                           a.RevokedAt == null &&
                                                           (a.EndAt == null || a.EndAt > DateTime.UtcNow));
        if (duplicate) throw new DomainRuleException("该会员已在此机关担任同一职务。");

        if (orgUnit is not null && orgUnit.SelectionMode is SelectionMode.Elected or SelectionMode.Succession)
            throw new DomainRuleException($"「{orgUnit.Name}」的席位由{(orgUnit.SelectionMode == SelectionMode.Elected ? "选举" : "继承")}产生，不得用普通任命绕过程序。");

        if (orgUnit is not null && orgUnit.SeatLimit is int seatLimit)
        {
            var allowedRoleCodes = orgUnit.SeatRoleCodes
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (allowedRoleCodes.Length > 0 && !allowedRoleCodes.Contains(role.Code))
                throw new DomainRuleException($"「{orgUnit.Name}」只设 {string.Join("、", allowedRoleCodes)} 席位，不能任命「{role.Name}」。");

            var occupiedQuery = db.Appointments.Where(a => a.OrgUnitId == orgUnit.Id &&
                                                           a.RevokedAt == null &&
                                                           (a.EndAt == null || a.EndAt > DateTime.UtcNow));
            var occupied = await occupiedQuery.CountAsync(ct);
            if (occupied >= seatLimit)
                throw new DomainRuleException($"「{orgUnit.Name}」席位已满（{occupied}/{seatLimit}），须先依程序出缺。");
        }

        var appointment = new Appointment
        {
            MemberId = request.MemberId,
            RoleId = request.RoleId,
            OrgUnitId = orgUnit?.Id,
            AppointedByMemberId = actor.Id,
            Note = request.Note ?? ""
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(actor.Id, "任命职务", "admin",
            $"{target.Handle} → {role.Name}", ClientIp, ClientAgent, ct);

        return Ok(new { appointment.Id });
    }

    /// <summary>
    /// 会员与职务：免去职务，选举或继承席位不得普通免职。
    /// </summary>
    [HttpDelete("appointments/{appointmentId:int}")]
    public async Task<IActionResult> RevokeAppointment(int appointmentId, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var appointment = await db.Appointments.Include(a => a.Role).Include(a => a.OrgUnit)
                              .FirstOrDefaultAsync(a => a.Id == appointmentId, ct)
                          ?? throw new KeyNotFoundException("任职记录不存在。");
        if (appointment.RevokedAt is not null)
            throw new DomainRuleException("该任职已免去，不能重复操作。");

        if (appointment.Role!.Code is "FOUNDER" or "VICE_FOUNDER")
            throw new DomainRuleException("会长、副会长为中央工作局固定席位，终身在位；除继承程序外不得免职。");

        if ((appointment.Role.Code is "FINANCE" or "SYSTEM_ADMIN") && !await context.IsFounderAsync(actor.Id, ct))
            throw new UnauthorizedAccessException("财务与系统管理员职务只能由会长撤销。");

        if (appointment.Role.Code is "STANDING_COMMITTEE_MEMBER" or "AUDITOR" ||
            appointment.OrgUnit?.SelectionMode is SelectionMode.Elected or SelectionMode.Succession)
            throw new DomainRuleException("选举或继承产生之席位，须经罢免、改选或继承程序出缺，不能以普通免职处理。");

        if (appointment.OrgUnitId is int orgUnitId)
        {
            if (!await context.CanManageAsync(actor.Id, orgUnitId, ct) &&
                !await context.IsFounderAsync(actor.Id, ct))
                throw new UnauthorizedAccessException("只能免去本机关管辖范围内之职务。");
        }
        else if (!await context.IsFounderAsync(actor.Id, ct))
        {
            throw new UnauthorizedAccessException("全会性职务须由会长免去。");
        }

        appointment.RevokedAt = DateTime.UtcNow;
        appointment.EndAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "免去职务", "admin",
            $"{appointment.Role.Name} #{appointment.Id}", ClientIp, ClientAgent, ct);

        return Ok(new { ok = true });
    }

    /// <summary>
    /// 判断会员是否属于中央工作局体系（工作局本身或工作局办公室），
    /// 包含会长、副会长、局务秘书等固定席位。用于档案与口令的特别保护。
    /// </summary>
    private async Task<bool> IsCentralBureauMemberAsync(int memberId, CancellationToken ct)
    {
        var byOrg = await db.Members.AsNoTracking().AnyAsync(m =>
            m.Id == memberId && m.OrgUnit != null &&
            (m.OrgUnit.Code == "BUREAU" || m.OrgUnit.Code == "BUREAU_OFFICE"), ct);
        if (byOrg) return true;

        return await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Role != null && a.Role.Code != null &&
            (a.Role.Code == "FOUNDER" || a.Role.Code == "VICE_FOUNDER" || a.Role.Code == "BUREAU_STAFF" ||
             (a.OrgUnit != null && (a.OrgUnit.Code == "BUREAU" || a.OrgUnit.Code == "BUREAU_OFFICE"))), ct);
    }

    private static bool IsEmail(string value)
    {
        var at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && at < value.Length - 2 && !value.Contains(' ');
    }
}



