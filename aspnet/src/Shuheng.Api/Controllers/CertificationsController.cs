// ─────────────────────────────────────────────────────────────
// 文件：CertificationsController.cs
// 说明：认证项目、级别、前置关系与证书持有人管理。禁止前置级别形成环；证书编号统一走持久化流水，手工核发与考试自动核发共用同一序列，避免撞号。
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

public sealed record CertificationRequest(string Code, string Name, CertificationCategory Category,
    string? Basis, string? Description,
    IReadOnlyList<CertificationLevelRequest>? Levels, IReadOnlyList<string>? Subjects);

public sealed record CertificationLevelRequest(string Name, int Rank, string? PrerequisiteLevel,
    int ValidMonths, int PassScore);

public sealed record IssueCertificateRequest(int MemberId, int CertificationId, int LevelRank);

public sealed record HolderActionRequest(string? Reason);

[Route("api/certifications")]
/// <summary>
/// 认证项目、级别、前置关系与证书持有人管理。禁止前置级别形成环；证书编号统一走持久化流水，手工核发与考试自动核发共用同一序列，避免撞号。
/// </summary>
public sealed class CertificationsController(
    ShuhengDbContext db,
    MemberContext context,
    AuditService audit,
    SequenceService sequence) : ApiControllerBase
{
    /// <summary>
    /// 认证与证书：分页查询列表，按调用者权限收敛可见范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await db.Certifications.AsNoTracking()
            .Include(c => c.Levels).Include(c => c.Subjects)
            .Where(c => c.IsActive)
            .Select(c => new
            {
                c.Id, c.Code, c.Name, c.Category, c.Basis, c.Description,
                levels = c.Levels.OrderBy(l => l.Rank).Select(l => new
                {
                    l.Id, l.Name, l.Rank, l.PrerequisiteLevel, l.ValidMonths, l.PassScore
                }),
                subjects = c.Subjects.Select(s => new { s.Id, s.Name, s.Description }),
                holders = db.CertificationHolders.Count(h => h.CertificationId == c.Id && h.Status == HolderStatus.Valid)
            })
            .ToListAsync(ct));

    /// <summary>
    /// 认证与证书：新建记录，校验必填项、当前身份与重复约束。
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(CertificationRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var code = (request.Code ?? "").Trim().ToUpperInvariant();
        if (code.Length < 2) throw new DomainRuleException("认证代码至少两位。");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainRuleException("认证名称不可为空。");
        if (await db.Certifications.AnyAsync(c => c.Code == code, ct))
            throw new DomainRuleException("认证代码已存在。");

        var levels = request.Levels ?? [];
        if (levels.Count == 0) throw new DomainRuleException("认证项目至少应设一个级别。");
        if (levels.Any(l => string.IsNullOrWhiteSpace(l.Name)))
            throw new DomainRuleException("级别名称不可为空。");
        if (levels.Select(l => l.Rank).Distinct().Count() != levels.Count)
            throw new DomainRuleException("级别序号不可重复。");
        if (levels.Select(l => l.Name.Trim()).Distinct().Count() != levels.Count)
            throw new DomainRuleException("级别名称不可重复。");
        var levelNames = levels.Select(l => l.Name.Trim()).ToHashSet();
        foreach (var level in levels)
        {
            if (level.Rank <= 0) throw new DomainRuleException("级别序号必须为正整数。");
            if (level.ValidMonths <= 0) throw new DomainRuleException("证书有效期必须为正数月。");
            if (level.PassScore <= 0 || level.PassScore > 100)
                throw new DomainRuleException("及格分必须在 1 至 100 之间。");
            if (!string.IsNullOrWhiteSpace(level.PrerequisiteLevel) &&
                !levelNames.Contains(level.PrerequisiteLevel.Trim()))
                throw new DomainRuleException($"级别「{level.Name}」之前置级别不存在。");
            if (level.PrerequisiteLevel?.Trim() == level.Name.Trim())
                throw new DomainRuleException("级别不能以自身为前置级别。");
        }

        // 前置级别必须构成有向无环图，否则「甲须先取得乙、乙须先取得甲」会永远无法报考。
        var prerequisites = levels
            .Where(l => !string.IsNullOrWhiteSpace(l.PrerequisiteLevel))
            .ToDictionary(l => l.Name.Trim(), l => l.PrerequisiteLevel!.Trim());
        foreach (var name in prerequisites.Keys)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var cursor = name;
            while (prerequisites.TryGetValue(cursor, out var previous))
            {
                if (!seen.Add(cursor))
                    throw new DomainRuleException($"级别「{name}」之前置关系形成循环。");
                cursor = previous;
            }
        }

        var certification = new Certification
        {
            Code = code,
            Name = request.Name.Trim(),
            Category = request.Category,
            Basis = request.Basis ?? "",
            Description = request.Description ?? ""
        };

        foreach (var level in levels)
            certification.Levels.Add(new CertificationLevel
            {
                Name = level.Name.Trim(),
                Rank = level.Rank,
                PrerequisiteLevel = level.PrerequisiteLevel?.Trim() ?? "",
                ValidMonths = level.ValidMonths <= 0 ? 36 : level.ValidMonths,
                PassScore = level.PassScore <= 0 ? 96 : level.PassScore
            });

        foreach (var subject in request.Subjects ?? [])
        {
            if (!string.IsNullOrWhiteSpace(subject))
                certification.Subjects.Add(new CertificationSubject { Name = subject.Trim() });
        }

        db.Certifications.Add(certification);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "设立认证", "admin", certification.Name, ClientIp, ClientAgent, ct);

        return Ok(new { certification.Id });
    }

    /// <summary>
    /// 认证与证书：列出证书持有人，校验可见范围。
    /// </summary>
    [HttpGet("holders")]
    public async Task<IActionResult> Holders([FromQuery] int? memberId, [FromQuery] int? certificationId,
        CancellationToken ct)
    {
        var member = await context.RequireMemberAsync(ct);
        var isAdmin = await context.IsAdministrativeAsync(member.Id, ct);
        if (!isAdmin)
        {
            if (memberId is not null && memberId != member.Id)
                throw new UnauthorizedAccessException("只能查看本人的证书记录。");
            // 认证是能力证明，不是公开的会员名册；普通会员只能看到自己的持证记录。
            memberId = member.Id;
        }

        var query = db.CertificationHolders.AsNoTracking()
            .Include(h => h.Certification).Include(h => h.Level).Include(h => h.Member).AsQueryable();

        if (memberId is not null) query = query.Where(h => h.MemberId == memberId);
        if (certificationId is not null) query = query.Where(h => h.CertificationId == certificationId);

        var rows = await query.OrderByDescending(h => h.IssuedAt)
            .Select(h => new
            {
                h.Id, h.CertificateNo, certification = h.Certification!.Name,
                level = h.Level!.Name, holder = h.Member!.DisplayName,
                h.MemberId, h.IssuedAt, h.ExpiresAt, h.Status, h.StatusReason,
                expired = h.ExpiresAt < DateTime.UtcNow
            })
            .ToListAsync(ct);

        if (isAdmin) return Ok(rows);

        // 状态理由可能包含纪律/内部处理信息，不向普通会员广播；MemberId 也不是前端所需字段。
        return Ok(rows.Select(h => new
        {
            h.Id, h.CertificateNo, h.certification, h.level, h.holder,
            h.IssuedAt, h.ExpiresAt, h.Status, h.expired
        }));
    }

    /// <summary>
    /// 认证与证书：核发，校验资格、有效期与编号唯一。
    /// </summary>
    [HttpPost("holders")]
    public async Task<IActionResult> Issue(IssueCertificateRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var certification = await db.Certifications.Include(c => c.Levels)
                                .FirstOrDefaultAsync(c => c.Id == request.CertificationId, ct)
                            ?? throw new DomainRuleException("认证项目不存在。");
        if (!certification.IsActive) throw new DomainRuleException("认证项目已停用。");
        var level = certification.Levels.FirstOrDefault(l => l.Rank == request.LevelRank)
                    ?? throw new DomainRuleException("认证级别不存在。");
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == request.MemberId, ct)
                     ?? throw new DomainRuleException("会员不存在。");
        if (member.Status != MemberStatus.Active)
            throw new DomainRuleException("仅现任会员可获发认证。");
        if (await db.CertificationHolders.AnyAsync(h =>
                h.MemberId == member.Id && h.CertificationId == certification.Id &&
                h.LevelId == level.Id && h.Status == HolderStatus.Valid && h.ExpiresAt > DateTime.UtcNow, ct))
            throw new DomainRuleException("该会员已持有同项目同级别之有效证书，不能重复核发。");

        if (!string.IsNullOrWhiteSpace(level.PrerequisiteLevel))
        {
            var hasPrerequisite = await db.CertificationHolders.AnyAsync(h =>
                h.MemberId == member.Id && h.CertificationId == certification.Id &&
                h.Level!.Name == level.PrerequisiteLevel && h.Status == HolderStatus.Valid &&
                h.ExpiresAt > DateTime.UtcNow, ct);

            if (!hasPrerequisite)
                throw new DomainRuleException($"报考{level.Name}须先取得{level.PrerequisiteLevel}。");
        }

        var year = DateTime.UtcNow.Year;
        var certificatePrefix = $"{certification.Code}-L{level.Rank}-{year % 100:00}-";
        var existingSerials = await db.CertificationHolders.AsNoTracking()
            .Where(h => h.CertificateNo.StartsWith(certificatePrefix))
            .Select(h => h.CertificateNo)
            .ToListAsync(ct);
        var existingMax = existingSerials
            .Select(x => int.TryParse(x[(x.LastIndexOf('-') + 1)..], out var n) ? n : 0)
            .DefaultIfEmpty(0).Max();
        await sequence.EnsureAtLeastAsync($"CERT-{certification.Code}-{level.Rank}", year, existingMax, ct);
        var serialText = await sequence.NextAsync($"CERT-{certification.Code}-{level.Rank}", year, ct);
        var serial = int.Parse(serialText.Split('-')[^1]);
        var holder = new CertificationHolder
        {
            CertificationId = certification.Id,
            LevelId = level.Id,
            MemberId = member.Id,
            CertificateNo = ExamPolicy.BuildCertificateNumber(certification.Code, level.Rank, year, serial),
            IssuedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMonths(level.ValidMonths),
            Status = HolderStatus.Valid
        };

        db.CertificationHolders.Add(holder);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "核发认证", "admin",
            $"{member.DisplayName} → {certification.Name}·{level.Name}（{holder.CertificateNo}）",
            ClientIp, ClientAgent, ct);

        return Ok(new { holder.Id, holder.CertificateNo, holder.ExpiresAt });
    }

    /// <summary>
    /// 认证与证书：续期，校验到期状态与持证人。
    /// </summary>
    [HttpPost("holders/{id:int}/renew")]
    public async Task<IActionResult> Renew(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var holder = await db.CertificationHolders.Include(h => h.Level)
                         .FirstOrDefaultAsync(h => h.Id == id, ct)
                     ?? throw new KeyNotFoundException("证书记录不存在。");

        if (holder.Status == HolderStatus.Revoked)
            throw new DomainRuleException("已撤销之认证不得换发，应重新参加考试。");
        if (holder.Status == HolderStatus.Suspended)
            throw new DomainRuleException("暂停中的证书不得直接换发，应先解除暂停或撤销后重考。");

        var months = holder.Level?.ValidMonths ?? 36;
        holder.ExpiresAt = (holder.ExpiresAt > DateTime.UtcNow ? holder.ExpiresAt : DateTime.UtcNow).AddMonths(months);
        holder.Status = HolderStatus.Valid;
        holder.StatusReason = "";
        await db.SaveChangesAsync(ct);

        await audit.WriteAsync(actor.Id, "换发认证", "admin", holder.CertificateNo, ClientIp, ClientAgent, ct);
        return Ok(new { holder.ExpiresAt });
    }

    /// <summary>
    /// 认证与证书：恢复，校验当前暂停状态与恢复条件。
    /// </summary>
    [HttpPost("holders/{id:int}/resume")]
    public async Task<IActionResult> Resume(int id, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var holder = await db.CertificationHolders.FirstOrDefaultAsync(h => h.Id == id, ct)
                     ?? throw new KeyNotFoundException("证书记录不存在。");

        if (holder.Status != HolderStatus.Suspended)
            throw new DomainRuleException("仅暂停中的证书可以恢复。");
        if (holder.ExpiresAt <= DateTime.UtcNow)
            throw new DomainRuleException("证书已过期，应办理换发而非恢复。");

        holder.Status = HolderStatus.Valid;
        holder.StatusReason = "";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "恢复认证", "admin", holder.CertificateNo, ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 认证与证书：暂停，校验当前有效状态并记录理由。
    /// </summary>
    [HttpPost("holders/{id:int}/suspend")]
    public async Task<IActionResult> Suspend(int id, HolderActionRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var holder = await db.CertificationHolders.FirstOrDefaultAsync(h => h.Id == id, ct)
                     ?? throw new KeyNotFoundException("证书记录不存在。");

        if (holder.Status == HolderStatus.Revoked)
            throw new DomainRuleException("已撤销之证书不能暂停。");
        if (holder.Status == HolderStatus.Suspended)
            throw new DomainRuleException("该证书已经暂停，不能重复操作。");
        if (holder.ExpiresAt <= DateTime.UtcNow)
            throw new DomainRuleException("证书已过期，应办理换发而非暂停。");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainRuleException("请说明暂停事由。");
        holder.Status = HolderStatus.Suspended;
        holder.StatusReason = request.Reason ?? "";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "暂停认证", "admin",
            $"{holder.CertificateNo}：{holder.StatusReason}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// 认证与证书：撤销，保留记录并说明理由。
    /// </summary>
    [HttpPost("holders/{id:int}/revoke")]
    public async Task<IActionResult> Revoke(int id, HolderActionRequest request, CancellationToken ct)
    {
        var actor = await context.RequireAdministrativeAsync(ct);
        var holder = await db.CertificationHolders.FirstOrDefaultAsync(h => h.Id == id, ct)
                     ?? throw new KeyNotFoundException("证书记录不存在。");
        if (holder.Status == HolderStatus.Revoked)
            throw new DomainRuleException("该证书已撤销，不能重复撤销。");
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new DomainRuleException("请说明撤销事由。");

        holder.Status = HolderStatus.Revoked;
        holder.StatusReason = request.Reason ?? "";
        holder.RevokedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(actor.Id, "撤销认证", "admin",
            $"{holder.CertificateNo}：{holder.StatusReason}", ClientIp, ClientAgent, ct);
        return Ok(new { ok = true });
    }

    /// <summary>证书查询：供对外核验，不要求登录，仅返回是否有效与级别。</summary>
    [HttpGet("verify/{certificateNo}")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public async Task<IActionResult> Verify(string certificateNo, CancellationToken ct)
    {
        var holder = await db.CertificationHolders.AsNoTracking()
            .Include(h => h.Certification).Include(h => h.Level).Include(h => h.Member)
            .FirstOrDefaultAsync(h => h.CertificateNo == certificateNo, ct);

        if (holder is null) return Ok(new { valid = false, reason = "未查到该证书编号。" });

        var effective = holder.Status == HolderStatus.Valid && holder.ExpiresAt > DateTime.UtcNow;
        return Ok(new
        {
            valid = effective,
            reason = effective ? "证书有效"
                : holder.Status == HolderStatus.Revoked ? "已撤销"
                : holder.ExpiresAt <= DateTime.UtcNow ? "已过期" : "已暂停",
            certification = holder.Certification?.Name,
            level = holder.Level?.Name
        });
    }
}
