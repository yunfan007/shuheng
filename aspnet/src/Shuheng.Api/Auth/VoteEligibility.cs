// ─────────────────────────────────────────────────────────────
// 文件：VoteEligibility.cs
// 说明：表决与选举的选民资格计算。统一处理全体在册会员、机关范围、机关树范围与职务范围，确保普通会员和护航人员也计入全员投票基数。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;

namespace Shuheng.Api.Auth;

/// <summary>
/// 计算表决的应投票人范围。范围口径依《基本纲要》关于表决权与机关层级的规定：
/// 全体会员、指定机关、机关及其全部下级、按职务代码。
/// 独立成服务，供表决、提案、选举等控制器共用，避免控制器之间互相依赖。
/// </summary>
public sealed class VoteEligibility(ShuhengDbContext db)
{
    public async Task<HashSet<int>> EligibleIdsAsync(Vote vote, CancellationToken ct)
    {
        var query = db.Members.AsNoTracking().Where(m => m.Status == MemberStatus.Active);

        switch (vote.Scope)
        {
            case VoteScope.OrgUnit when vote.OrgUnitId is not null:
                query = query.Where(m => m.OrgUnitId == vote.OrgUnitId);
                break;

            case VoteScope.OrgUnitTree when vote.OrgUnitId is not null:
            {
                var orgUnits = await db.OrgUnits.AsNoTracking().ToListAsync(ct);
                var ids = new List<int> { vote.OrgUnitId.Value };
                var queue = new Queue<int>();
                queue.Enqueue(vote.OrgUnitId.Value);
                while (queue.Count > 0)
                {
                    var parent = queue.Dequeue();
                    foreach (var child in orgUnits.Where(u => u.ParentId == parent).Select(u => u.Id))
                    {
                        ids.Add(child);
                        queue.Enqueue(child);
                    }
                }
                query = query.Where(m => m.OrgUnitId != null && ids.Contains(m.OrgUnitId.Value));
                break;
            }

            case VoteScope.RoleCode when !string.IsNullOrWhiteSpace(vote.RoleCode):
                query = query.Where(m => db.Appointments.Any(a =>
                    a.MemberId == m.Id && a.RevokedAt == null &&
                    (a.EndAt == null || a.EndAt > DateTime.UtcNow) && a.Role!.Code == vote.RoleCode));
                break;
        }

        return (await query.Select(m => m.Id).ToListAsync(ct)).ToHashSet();
    }
}


