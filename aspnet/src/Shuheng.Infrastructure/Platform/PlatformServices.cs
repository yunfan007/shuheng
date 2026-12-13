// ─────────────────────────────────────────────────────────────
// 文件：PlatformServices.cs
// 说明：平台基础服务。OrgHierarchyService 计算机关祖先/后代与管辖范围；AuditService 写审计日志；NotificationService 写站内通知并按机关管理员群发。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Domain.Entities;

namespace Shuheng.Infrastructure.Platform;

/// <summary>机关层级查询与管辖范围。旧 auth.php 的 get_ancestor_ids / get_descendant_ids 由此承接。</summary>
public sealed class OrgHierarchyService(ShuhengDbContext db)
{
    public async Task<Dictionary<int, int?>> ParentMapAsync(CancellationToken ct = default) =>
        await db.OrgUnits.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.ParentId, ct);

    public async Task<IReadOnlyList<int>> AncestorsAsync(int orgUnitId, CancellationToken ct = default)
    {
        var map = await ParentMapAsync(ct);
        var result = new List<int>();
        var current = orgUnitId;
        var guard = 0;
        while (map.TryGetValue(current, out var parent) && parent is not null && guard++ < 64)
        {
            result.Add(parent.Value);
            current = parent.Value;
        }
        return result;
    }

    public async Task<IReadOnlyList<int>> DescendantsAsync(int orgUnitId, CancellationToken ct = default)
    {
        var map = await ParentMapAsync(ct);
        var result = new List<int>();
        var queue = new Queue<int>();
        queue.Enqueue(orgUnitId);
        var guard = 0;
        while (queue.Count > 0 && guard++ < 10_000)
        {
            var current = queue.Dequeue();
            foreach (var child in map.Where(kv => kv.Value == current).Select(kv => kv.Key))
            {
                result.Add(child);
                queue.Enqueue(child);
            }
        }
        return result;
    }

    /// <summary>管辖范围：本人任管理职之机关及其全部下级。</summary>
    public async Task<HashSet<int>> ManagedScopeAsync(int memberId, CancellationToken ct = default)
    {
        // 停权、封禁期间不得行使管理职权，即使仍挂有职务。
        var active = await db.Members.AsNoTracking()
            .AnyAsync(m => m.Id == memberId && m.Status == MemberStatus.Active, ct);
        if (!active) return [];

        var isFounder = await db.Appointments.AsNoTracking().AnyAsync(a =>
            a.MemberId == memberId && a.RevokedAt == null &&
            (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
            a.Role!.Code == "FOUNDER", ct);
        if (isFounder)
            return (await db.OrgUnits.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct))
                .ToHashSet();

        var orgUnitIds = await db.Appointments.AsNoTracking()
            .Where(a => a.MemberId == memberId && a.RevokedAt == null &&
                        (a.EndAt == null || a.EndAt > DateTime.UtcNow) &&
                        a.Role!.IsAdministrative && a.OrgUnitId != null)
            .Select(a => a.OrgUnitId!.Value)
            .Distinct()
            .ToListAsync(ct);

        var scope = new HashSet<int>();
        foreach (var orgUnitId in orgUnitIds)
        {
            scope.Add(orgUnitId);
            foreach (var child in await DescendantsAsync(orgUnitId, ct)) scope.Add(child);
        }
        return scope;
    }

    public async Task<bool> CanManageAsync(int memberId, int orgUnitId, CancellationToken ct = default)
    {
        var scope = await ManagedScopeAsync(memberId, ct);
        return scope.Contains(orgUnitId);
    }
}

/// <summary>审计日志。写入即不可修改；管理员删除亦另记一条。</summary>
public sealed class AuditService(ShuhengDbContext db)
{
    public async Task WriteAsync(int? memberId, string action, string category, string detail,
        string ip = "", string userAgent = "", CancellationToken ct = default)
    {
        db.AuditLogs.Add(new AuditLog
        {
            MemberId = memberId,
            Action = action,
            Category = category,
            Detail = detail.Length > 4000 ? detail[..4000] : detail,
            IpAddress = ip,
            UserAgent = userAgent.Length > 500 ? userAgent[..500] : userAgent,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// 平台基础服务。OrgHierarchyService 计算机关祖先/后代与管辖范围；AuditService 写审计日志；NotificationService 写站内通知并按机关管理员群发。
/// </summary>
public sealed class NotificationService(ShuhengDbContext db)
{
    public async Task SendAsync(int memberId, string title, string content, NotificationType type,
        string relatedType = "", int? relatedId = null, CancellationToken ct = default)
    {
        db.Notifications.Add(new Notification
        {
            MemberId = memberId,
            Title = title,
            Content = content,
            Type = type,
            RelatedType = relatedType,
            RelatedId = relatedId,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task NotifyOrgUnitAdminsAsync(int orgUnitId, string title, string content,
        NotificationType type, string relatedType = "", int? relatedId = null, CancellationToken ct = default)
    {
        var memberIds = await db.Appointments.AsNoTracking()
            .Where(a => a.OrgUnitId == orgUnitId && a.RevokedAt == null && a.Role!.IsAdministrative)
            .Select(a => a.MemberId)
            .Distinct()
            .ToListAsync(ct);

        foreach (var memberId in memberIds)
            await SendAsync(memberId, title, content, type, relatedType, relatedId, ct);
    }
}


