// ─────────────────────────────────────────────────────────────
// 文件：BannedMemberFilter.cs
// 说明：封禁会员访问边界过滤器。封禁只用于除名表决等待期：允许登录、查看自己的入会申请、纪律案件、通知与仪表盘，其余业务接口一律拒绝，避免封禁等同于永久除名。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Infrastructure;

namespace Shuheng.Api.Auth;

/// <summary>
/// 被封禁（待除名表决）的会员仍可登录查看自身状态、提出申诉与接收通知，
/// 但不得继续使用会内业务功能，避免封禁期间仍能办理事项。
/// </summary>
public sealed class BannedMemberFilter(ShuhengDbContext db, MemberContext context) : IAsyncActionFilter
{
    private static readonly string[] AllowedPrefixes =
        ["/api/auth", "/api/applications", "/api/discipline", "/api/notifications", "/api/dashboard"];

    public async Task OnActionExecutionAsync(ActionExecutingContext actionContext, ActionExecutionDelegate next)
    {
        if (context.MemberId is int memberId)
        {
            var path = actionContext.HttpContext.Request.Path.Value ?? "";
            var allowed = AllowedPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                var banned = await db.Members.AsNoTracking()
                    .AnyAsync(m => m.Id == memberId && m.Status == MemberStatus.Banned);
                if (banned)
                    throw new UnauthorizedAccessException("账号处于封禁待表决状态，仅可查看通知与提起申诉。");
            }
        }

        await next();
    }
}


