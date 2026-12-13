// ─────────────────────────────────────────────────────────────
// 文件：AuthController.cs
// 说明：认证与会话。负责注册、登录、登出、当前用户、改密、TOTP 绑定/关闭。登录失败按账号+IP 限流；封禁会员仍可登录申诉；初始口令未改前由 ForcePasswordFilter 限制访问范围。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using Shuheng.Api.Auth;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;
using Shuheng.Infrastructure.Security;

namespace Shuheng.Api.Controllers;

public sealed record LoginRequest(string Handle, string Password, string? Totp);
public sealed record RegisterRequest(
    string Handle, string Email, string Password, string? DisplayName, string? Nickname,
    int? TargetOrgUnitId, string? Motto, string? Contact, string? Referrer, string? Source,
    bool HasBeenExpelled, string? ExpelledDetail, MemberCategory Category = MemberCategory.Client);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record TotpEnableRequest(string Code);
public sealed record TotpDisableRequest(string Password, string? Code);

/// <summary>
/// 认证与会话。负责注册、登录、登出、当前用户、改密、TOTP 绑定/关闭。登录失败按账号+IP 限流；封禁会员仍可登录申诉；初始口令未改前由 ForcePasswordFilter 限制访问范围。
/// </summary>
public sealed class AuthController(
    ShuhengDbContext db,
    MemberContext context,
    PasswordHasher hasher,
    OrgHierarchyService hierarchy,
    AuditService audit,
    NotificationService notifier,
    IConfiguration config) : ApiControllerBase
{
    private const int MaxLoginFailures = 5;
    private static readonly ConcurrentDictionary<string, (int Count, DateTime ResetAt)> LoginFailures = new();

    /// <summary>
    /// 账户与会话：校验账号口令与动态码，失败按账号+IP 计数，成功后才清零。
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var key = (request.Handle ?? "").Trim();
        var throttleKey = $"{key}|{ClientIp}";
        if (LoginFailures.TryGetValue(throttleKey, out var throttle) &&
            throttle.ResetAt > DateTime.UtcNow && throttle.Count >= MaxLoginFailures)
            throw new DomainRuleException("登录失败次数过多，请十五分钟后再试。");

        var member = await db.Members.FirstOrDefaultAsync(m =>
            m.Handle == key || m.Email == key, ct);

        if (member is null || !hasher.Verify(request.Password ?? "", member.PasswordHash))
        {
            // 无论账号是否存在都计入失败次数，避免通过响应差异枚举账号。
            if (LoginFailures.Count > 5000)
            {
                var now = DateTime.UtcNow;
                foreach (var stale in LoginFailures.Where(x => x.Value.ResetAt <= now).Take(1000))
                    LoginFailures.TryRemove(stale.Key, out _);
            }
            LoginFailures.AddOrUpdate(throttleKey,
                _ => (1, DateTime.UtcNow.AddMinutes(15)),
                (_, old) => old.ResetAt <= DateTime.UtcNow
                    ? (1, DateTime.UtcNow.AddMinutes(15))
                    : (old.Count + 1, old.ResetAt));
            await audit.WriteAsync(member?.Id, "登录失败", "auth", $"账号 {key}", ClientIp, ClientAgent, ct);
            throw new DomainRuleException("会内称谓或口令不正确。");
        }

        if (member.Status is MemberStatus.Deleted or MemberStatus.Expelled)
            throw new DomainRuleException("账号已终止，如有异议请依纲要提起申诉。");

        if (member.TotpEnabled)
        {
            if (string.IsNullOrWhiteSpace(request.Totp))
                return Ok(new { requiresTotp = true });
            if (!Totp.Verify(member.TotpSecret, request.Totp, DateTime.UtcNow))
            {
                LoginFailures.AddOrUpdate(throttleKey,
                    _ => (1, DateTime.UtcNow.AddMinutes(15)),
                    (_, old) => old.ResetAt <= DateTime.UtcNow
                        ? (1, DateTime.UtcNow.AddMinutes(15))
                        : (old.Count + 1, old.ResetAt));
                await audit.WriteAsync(member.Id, "动态口令失败", "auth", $"账号 {member.Handle}", ClientIp, ClientAgent, ct);
                throw new DomainRuleException("动态口令人不符。");
            }
        }

        if (hasher.NeedsRehash(member.PasswordHash))
            member.PasswordHash = hasher.Hash(request.Password!);

        member.LastLoginAt = DateTime.UtcNow;
        LoginFailures.TryRemove(throttleKey, out _);
        await db.SaveChangesAsync(ct);

        await context.SignInAsync(HttpContext, member);
        await audit.WriteAsync(member.Id, "登录", "auth", $"账号 {member.Handle}", ClientIp, ClientAgent, ct);

        return Ok(new { ok = true, forcePasswordChange = member.ForcePasswordChange });
    }

    /// <summary>
    /// 账户与会话：清除认证 Cookie，结束当前会话。
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 账户与会话：返回当前会员、角色、管辖范围与待办计数；未登录返回 authenticated=false。
    /// </summary>
    [HttpGet("me")]
    [AllowAnonymous]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        if (context.MemberId is null) return Ok(new { authenticated = false });

        var member = await db.Members.AsNoTracking()
            .Include(m => m.OrgUnit)
            .FirstOrDefaultAsync(m => m.Id == context.MemberId, ct);
        if (member is null) return Ok(new { authenticated = false });
        if (member.Status is MemberStatus.Deleted or MemberStatus.Expelled)
            return Ok(new { authenticated = false });

        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => a.MemberId == member.Id && a.RevokedAt == null &&
                        (a.EndAt == null || a.EndAt > DateTime.UtcNow))
            .Include(a => a.Role).Include(a => a.OrgUnit)
            .Select(a => new
            {
                a.Id,
                role = a.Role!.Code,
                roleName = a.Role.Name,
                orgUnit = a.OrgUnit != null ? a.OrgUnit.Name : null,
                orgUnitId = a.OrgUnitId,
                a.StartAt,
                a.EndAt
            })
            .ToListAsync(ct);

        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        var isFounder = await context.IsFounderAsync(member.Id, ct);
        var isOversight = await context.IsOversightAsync(member.Id, ct);
        var managedOrgUnitIds = (await hierarchy.ManagedScopeAsync(member.Id, ct)).OrderBy(x => x).ToArray();
        var unread = await db.Notifications.CountAsync(n => n.MemberId == member.Id && !n.IsRead, ct);
        var pendingApprovals = isFounder
            ? await db.ApprovalSteps.CountAsync(s =>
                s.Decision == ApprovalDecision.Pending && s.Application!.Status == ApplicationStatus.Pending, ct)
            : await db.ApprovalSteps.CountAsync(s =>
                s.Decision == ApprovalDecision.Pending && s.Application!.Status == ApplicationStatus.Pending &&
                db.Appointments.Any(a => a.MemberId == member.Id && a.OrgUnitId == s.OrgUnitId &&
                                         a.RevokedAt == null &&
                                         (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                                         a.Role!.IsAdministrative), ct);

        return Ok(new
        {
            authenticated = true,
            id = member.Id,
            handle = member.Handle,
            displayName = member.DisplayName,
            email = member.Email,
            nickname = member.Nickname,
            status = member.Status.ToString(),
            statusLabel = Labels.Of(member.Status),
            category = member.Category.ToString(),
            categoryLabel = Labels.Of(member.Category),
            orgUnit = member.OrgUnit?.Name,
            orgUnitId = member.OrgUnitId,
            forcePasswordChange = member.ForcePasswordChange,
            totpEnabled = member.TotpEnabled,
            joinedAt = member.JoinedAt,
            lastLoginAt = member.LastLoginAt,
            roles = appointments,
            isAdmin,
            isFounder,
            isOversight,
            unread,
            pendingApprovals,
            capabilities = new
            {
                members = isAdmin,
                orgUnits = isAdmin,
                legal = isAdmin,
                votes = isAdmin,
                tickets = isAdmin,
                documents = isAdmin,
                exams = isAdmin,
                bookNumbers = isAdmin,
                finance = isAdmin,
                discipline = isAdmin,
                keys = true,
                audit = isAdmin || isOversight,
                managedOrgUnitIds
            },
            managedOrgUnitIds,
            productName = config["Platform:ProductName"] ?? "枢衡"
        });
    }

    /// <summary>
    /// 账户与会话：报名，校验活动开放状态、资格与重复报名。
    /// </summary>
    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        var handle = (request.Handle ?? "").Trim();
        var email = (request.Email ?? "").Trim();
        var password = request.Password ?? "";

        if (handle.Length is < 2 or > 64) throw new DomainRuleException("会内称谓应为 2 至 64 字。");
        if (!email.Contains('@') || email.Length < 5) throw new DomainRuleException("法定邮箱格式不正确。");
        if (password.Length < 8) throw new DomainRuleException("口令至少八位。");
        if (!Enum.IsDefined(request.Category))
            throw new DomainRuleException("会员类别无效。");
        if (request.HasBeenExpelled && string.IsNullOrWhiteSpace(request.ExpelledDetail))
            throw new DomainRuleException("曾受开除者，应在申请中申明时间、事由与限制期。");

        // 入会申请开关由系统设置控制，默认开启；关闭时仍保留既有会员登录与业务，不关闭申诉。
        var registrationSetting = await db.Settings.AsNoTracking()
            .Where(s => s.Key == "registration.enabled").Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(registrationSetting) &&
            (registrationSetting.Equals("false", StringComparison.OrdinalIgnoreCase) || registrationSetting == "0"))
            throw new DomainRuleException("当前未开放入会申请，请稍后再试或联系中央工作委员会。");

        if (await db.Members.AnyAsync(m => m.Handle == handle, ct))
            throw new DomainRuleException("该会内称谓已被使用。");
        if (await db.Members.AnyAsync(m => m.Email == email, ct))
            throw new DomainRuleException("该邮箱已登记。");

        // 会籍由中央工作委员会依纲要第六章办理，不按目标机关逐级审批。
        // 目标机关只对机构成员有意义；普通会员与护航人员不加入机关。
        OrgUnit? target = null;
        if (request.Category == MemberCategory.Institutional)
        {
            if (request.TargetOrgUnitId is null)
                throw new DomainRuleException("机构成员应选择拟任职机关或工作团。");
            target = await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == request.TargetOrgUnitId && u.IsActive, ct);
            if (target is null || !target.AcceptsMembershipApplication())
                throw new DomainRuleException("拟任职机关不存在、已停用，或属于大会、常委会、审计席、中央工作局等不可由入会直接进入的机构。");
        }

        var committee = await db.OrgUnits.FirstOrDefaultAsync(u => u.Code == "COMMITTEE" && u.IsActive, ct)
                        ?? throw new DomainRuleException("中央工作委员会尚未设立，暂不能受理入会申请。");

        var member = new Member
        {
            Handle = handle,
            Nickname = request.Nickname ?? handle,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? handle : request.DisplayName!,
            Email = email,
            PasswordHash = hasher.Hash(password),
            Category = request.Category,
            Status = MemberStatus.Pending,
            Contact = request.Contact ?? email,
            JoinedAt = DateTime.UtcNow
        };
        db.Members.Add(member);
        await db.SaveChangesAsync(ct);

        var application = new MembershipApplication
        {
            ApplicantMemberId = member.Id,
            Category = request.Category,
            TargetOrgUnitId = target?.Id,
            Motto = request.Motto ?? "",
            Intents = "",
            Referrer = request.Referrer ?? "",
            Source = request.Source ?? "平台",
            HasBeenExpelled = request.HasBeenExpelled,
            ExpelledDetail = request.ExpelledDetail ?? "",
            Status = ApplicationStatus.Pending
        };
        application.Steps.Add(new ApprovalStep { OrgUnitId = committee.Id, Order = 1 });

        db.MembershipApplications.Add(application);
        await db.SaveChangesAsync(ct);

        await notifier.NotifyOrgUnitAdminsAsync(committee.Id, "新的入会申请",
            $"{member.DisplayName}（{member.Handle}）申请入会；类别：{Labels.Of(request.Category)}" +
            (target is null ? "，不加入机关。" : $"，拟任职 {target.Name}。"),
            NotificationType.Approval, "membership_application", application.Id, ct);

        await audit.WriteAsync(member.Id, "提交入会申请", "application",
            $"类别 {Labels.Of(request.Category)}" + (target is null ? "；不加入机关" : $"；拟任职 {target.Name}"),
            ClientIp, ClientAgent, ct);

        return Ok(new { applicationId = application.Id, status = application.Status.ToString() });
    }

    /// <summary>
    /// 账户与会话：修改口令，校验当前口令与新口令强度。
    /// </summary>
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!hasher.Verify(request.CurrentPassword ?? "", member.PasswordHash))
            throw new DomainRuleException("原口令不正确。");
        if ((request.NewPassword ?? "").Length < 8)
            throw new DomainRuleException("新口令至少八位。");
        if (hasher.Verify(request.NewPassword!, member.PasswordHash))
            throw new DomainRuleException("新口令不能与原口令相同。");

        member.PasswordHash = hasher.Hash(request.NewPassword!);
        member.ForcePasswordChange = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "修改口令", "auth", "", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 账户与会话：生成动态口令密钥，暂存待确认。
    /// </summary>
    [HttpPost("totp/setup")]
    public async Task<IActionResult> SetupTotp(CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (member.TotpEnabled) throw new DomainRuleException("已启用动态口令，如需重置请先关闭。");

        var secret = Totp.CreateSecret();
        member.TotpSecret = secret;
        await db.SaveChangesAsync(ct);

        return Ok(new
        {
            secret,
            otpauth = Totp.BuildOtpauthUrl("枢衡", member.Handle, secret)
        });
    }

    /// <summary>
    /// 账户与会话：启用动态口令，校验确认码。
    /// </summary>
    [HttpPost("totp/enable")]
    public async Task<IActionResult> EnableTotp(TotpEnableRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (string.IsNullOrWhiteSpace(member.TotpSecret)) throw new DomainRuleException("请先生成动态口令密钥。");
        if (!Totp.Verify(member.TotpSecret, request.Code ?? "", DateTime.UtcNow))
            throw new DomainRuleException("动态口令人不符。");

        member.TotpEnabled = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "启用动态口令", "auth", "", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 账户与会话：关闭动态口令，同时校验口令与动态码。
    /// </summary>
    [HttpPost("totp/disable")]
    public async Task<IActionResult> DisableTotp(TotpDisableRequest request, CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        if (!hasher.Verify(request.Password ?? "", member.PasswordHash))
            throw new DomainRuleException("口令不正确。");
        if (member.TotpEnabled &&
            (string.IsNullOrWhiteSpace(request.Code) || !Totp.Verify(member.TotpSecret, request.Code, DateTime.UtcNow)))
            throw new DomainRuleException("动态口令人不符。");

        member.TotpEnabled = false;
        member.TotpSecret = "";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(member.Id, "关闭动态口令", "auth", "", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }
}





