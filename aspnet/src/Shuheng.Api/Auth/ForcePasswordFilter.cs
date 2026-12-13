// ─────────────────────────────────────────────────────────────
// 文件：ForcePasswordFilter.cs
// 说明：初始口令强制修改过滤器。种子账号首次登录后，在改密前只允许访问 /api/auth 下的接口，防止默认口令长期留存。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Shuheng.Infrastructure;

namespace Shuheng.Api.Auth;

/// <summary>初始口令未改前，除账户自身操作外不开放业务接口，避免前端提示被绕过。</summary>
public sealed class ForcePasswordFilter(ShuhengDbContext db, MemberContext context) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext actionContext, ActionExecutionDelegate next)
    {
        if (context.MemberId is int memberId)
        {
            var path = actionContext.HttpContext.Request.Path.Value ?? "";
            if (!path.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase))
            {
                var mustChange = await db.Members.AsNoTracking()
                    .AnyAsync(m => m.Id == memberId && m.ForcePasswordChange);
                if (mustChange)
                    throw new UnauthorizedAccessException("请先修改初始口令，再使用其他功能。");
            }
        }

        await next();
    }
}


