// ─────────────────────────────────────────────────────────────
// 文件：MemberContext.cs
// 说明：当前登录会员上下文。集中封装会员加载、在册状态判断、管理员/会长识别、机关管辖判断，供所有控制器复用，避免各控制器自行解释权限。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Shuheng.Infrastructure;

namespace Shuheng.Api.Auth;

/// <summary>违反议事规则或业务约束。以 400 返回，消息直接面向用户。</summary>
public sealed class DomainRuleException(string message) : Exception(message);

/// <summary>当前会话。所有权限判断由此收口，控制器只表达业务。</summary>
public sealed class MemberContext(IHttpContextAccessor accessor, ShuhengDbContext db, Infrastructure.Platform.OrgHierarchyService hierarchy)
{
    public int? MemberId
    {
        get
        {
            var value = accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(value, out var id) ? id : null;
        }
    }

    public async Task<Domain.Entities.Member> RequireMemberAsync(CancellationToken ct = default)
    {
        var id = MemberId ?? throw new DomainRuleException("请先登录。");
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == id, ct)
                     ?? throw new DomainRuleException("账号不存在。");

        if (member.Status is Domain.MemberStatus.Deleted or Domain.MemberStatus.Expelled)
            throw new DomainRuleException("账号已终止，如有异议请提交申诉。");

        return member;
    }

    /// <summary>
    /// 是否具有日常行政管理权。除「在任 + 管理类职务」外，还必须处于在册状态：
    /// 停权、封禁期间即使名义上仍有职务，也不得查看全量数据或代办管理事项。
    /// 常委会是大会的非常设监督机构，不是日常行政层级，故其委员不因该职务取得行政管理权。
    /// </summary>
    public async Task<bool> IsAdministrativeAsync(int memberId, CancellationToken ct = default) =>
        await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Member!.Status == Domain.MemberStatus.Active &&
            a.Role!.IsAdministrative &&
            a.Role.Code != "STANDING_COMMITTEE_MEMBER", ct);

    /// <summary>
    /// 是否属于监督/审计读取范围。审计员与常委会委员可查阅审计日志，
    /// 但清理日志仍只允许日常管理员办理，读与删不能混为一谈。
    /// </summary>
    public async Task<bool> IsOversightAsync(int memberId, CancellationToken ct = default) =>
        await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Member!.Status == Domain.MemberStatus.Active &&
            (a.Role!.Code == "AUDITOR" || a.Role.Code == "STANDING_COMMITTEE_MEMBER"), ct);

    public async Task<bool> IsFounderAsync(int memberId, CancellationToken ct = default) =>
        await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Role!.Code == "FOUNDER" && a.Member!.Status == Domain.MemberStatus.Active, ct);

    /// <summary>中央工作委员会司法职权：会长、工作委员会委员、秘书处秘书。</summary>
    public async Task<bool> IsJudicialAsync(int memberId, CancellationToken ct = default) =>
        await IsFounderAsync(memberId, ct) || await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Member!.Status == Domain.MemberStatus.Active &&
            (a.Role!.Code == "COMMITTEE_MEMBER" || a.Role.Code == "SECRETARY"), ct);

    /// <summary>公诉职权：会长与中央工作委员会委员。</summary>
    public async Task<bool> IsProsecutorAsync(int memberId, CancellationToken ct = default) =>
        await IsFounderAsync(memberId, ct) || await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Member!.Status == Domain.MemberStatus.Active &&
            a.Role!.Code == "COMMITTEE_MEMBER", ct);

    /// <summary>中央工作局：会长、副会长。赦免、上诉、复核与接管司法之权。</summary>
    public async Task<bool> IsBureauAsync(int memberId, CancellationToken ct = default) =>
        await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Member!.Status == Domain.MemberStatus.Active &&
            (a.Role!.Code == "FOUNDER" || a.Role.Code == "VICE_FOUNDER"), ct);

    /// <summary>司法监察员。可由专门职务或审计职务兼任；会长不兼任监察员。</summary>
    public async Task<bool> IsJudicialInspectorAsync(int memberId, CancellationToken ct = default) =>
        await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Member!.Status == Domain.MemberStatus.Active &&
            (a.Role!.Code == "JUDICIAL_INSPECTOR" || a.Role.Code == "AUDITOR"), ct);

    public async Task<Domain.Entities.Member> RequireJudicialAsync(CancellationToken ct = default)
    {
        var member = await RequireMemberAsync(ct);
        if (member.Status != Domain.MemberStatus.Active)
            throw new UnauthorizedAccessException("停权或封禁期间不得行使司法职权。");
        if (!await IsJudicialAsync(member.Id, ct))
            throw new UnauthorizedAccessException("司法调查、听证、审判与执行属中央工作委员会职权。");
        return member;
    }

    public async Task<Domain.Entities.Member> RequireProsecutorAsync(CancellationToken ct = default)
    {
        var member = await RequireMemberAsync(ct);
        if (member.Status != Domain.MemberStatus.Active)
            throw new UnauthorizedAccessException("停权或封禁期间不得行使公诉职权。");
        if (!await IsProsecutorAsync(member.Id, ct))
            throw new UnauthorizedAccessException("公诉须由中央工作委员会提起。");
        return member;
    }

    public async Task<Domain.Entities.Member> RequireBureauAsync(CancellationToken ct = default)
    {
        var member = await RequireMemberAsync(ct);
        if (member.Status != Domain.MemberStatus.Active)
            throw new UnauthorizedAccessException("停权或封禁期间不得行使中央工作局职权。");
        if (!await IsBureauAsync(member.Id, ct))
            throw new UnauthorizedAccessException("此操作依纲要属中央工作局职权。");
        return member;
    }

    public async Task<Domain.Entities.Member> RequireAdministrativeAsync(CancellationToken ct = default)
    {
        var member = await RequireMemberAsync(ct);
        if (member.Status != Domain.MemberStatus.Active)
            throw new UnauthorizedAccessException("停权或封禁期间不得行使管理职权。");
        if (!await IsAdministrativeAsync(member.Id, ct))
            throw new UnauthorizedAccessException("此操作须由管理员办理。");
        return member;
    }

    public async Task<Domain.Entities.Member> RequireFounderAsync(CancellationToken ct = default)
    {
        var member = await RequireMemberAsync(ct);
        if (member.Status != Domain.MemberStatus.Active)
            throw new UnauthorizedAccessException("停权或封禁期间不得行使会长职权。");
        if (!await IsFounderAsync(member.Id, ct))
            throw new UnauthorizedAccessException("此操作依纲要属会长职权。");
        return member;
    }

    public async Task<bool> CanManageAsync(int memberId, int orgUnitId, CancellationToken ct = default)
    {
        var active = await db.Members.AsNoTracking()
            .AnyAsync(m => m.Id == memberId && m.Status == Domain.MemberStatus.Active, ct);
        return active && await hierarchy.CanManageAsync(memberId, orgUnitId, ct);
    }

    public async Task<Domain.Entities.Member> RequireManageAsync(int orgUnitId, CancellationToken ct = default)
    {
        var member = await RequireMemberAsync(ct);
        if (!await CanManageAsync(member.Id, orgUnitId, ct))
            throw new UnauthorizedAccessException("超出您的管辖范围。");
        return member;
    }

    public async Task SignInAsync(HttpContext http, Domain.Entities.Member member, bool persistent = false)
    {
        var roles = await db.Appointments.AsNoTracking()
            .Where(a => a.MemberId == member.Id && a.RevokedAt == null &&
                        (a.EndAt == null || a.EndAt > DateTime.UtcNow))
            .Select(a => a.Role!.Code)
            .Distinct()
            .ToListAsync();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, member.Id.ToString()),
            new(ClaimTypes.Name, member.Handle),
            new("display_name", member.DisplayName)
        };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties
            {
                IsPersistent = persistent,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(persistent ? 24 * 14 : 12)
            });
    }
}


