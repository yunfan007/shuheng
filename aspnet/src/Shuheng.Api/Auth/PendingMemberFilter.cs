// ─────────────────────────────────────────────────────────────
// 文件：PendingMemberFilter.cs
// 说明：待审批会员访问边界过滤器。入会申请尚未批准时，只允许查看 /api/auth 与 /api/applications，防止未入会者读取会员名录、会议、文书等会内资料。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Infrastructure;

namespace Shuheng.Api.Auth;

/// <summary>
/// 入会申请尚在审批中的账号只能查看申请进度与账户自身信息，
/// 避免未获批的申请人读取会员目录、制度、会议等会内资料。
/// </summary>
public sealed class PendingMemberFilter(ShuhengDbContext db, MemberContext context) : IAsyncActionFilter
{
    private static readonly string[] AllowedPrefixes = ["/api/auth", "/api/applications"];

    public async Task OnActionExecutionAsync(ActionExecutingContext actionContext, ActionExecutionDelegate next)
    {
        if (context.MemberId is int memberId)
        {
            var path = actionContext.HttpContext.Request.Path.Value ?? "";
            var allowed = AllowedPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                var pending = await db.Members.AsNoTracking()
                    .AnyAsync(m => m.Id == memberId && m.Status == MemberStatus.Pending);
                if (pending)
                    throw new UnauthorizedAccessException("入会申请审批中，仅可查看申请进度。");
            }
        }
        await next();
    }
}


