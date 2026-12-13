// ─────────────────────────────────────────────────────────────
// 文件：CsrfMiddleware.cs
// 说明：双提交 Cookie 的 CSRF 防护。为每个会话签发随机令牌，写入非 HttpOnly 的 shuheng_csrf Cookie；所有写请求必须通过 X-CSRF 头回传同一令牌，读请求与健康检查放行。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Security.Cryptography;

namespace Shuheng.Api.Auth;

/// <summary>
/// CSRF 防护：双提交 Cookie。任何写操作须带 X-CSRF 头，且与 shuheng_csrf Cookie 一致。
/// 旧系统把 token 放在表单隐藏字段，重构后前端统一走请求头，避免遗漏。
/// </summary>
public sealed class CsrfMiddleware(RequestDelegate next)
{
    public const string CookieName = "shuheng_csrf";
    public const string HeaderName = "X-CSRF";

    private static readonly HashSet<string> SafeMethods = ["GET", "HEAD", "OPTIONS", "TRACE"];
    private static readonly HashSet<string> ExemptPaths =
    [
        "/api/auth/login",
        "/api/auth/logout",
        "/api/install"
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        var token = context.Request.Cookies[CookieName];
        if (string.IsNullOrEmpty(token))
        {
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            context.Response.Cookies.Append(CookieName, token, new CookieOptions
            {
                HttpOnly = false,
                SameSite = SameSiteMode.Lax,
                Secure = context.Request.IsHttps,
                Path = "/",
                Expires = DateTimeOffset.UtcNow.AddDays(7)
            });
        }

        var requestPath = context.Request.Path.Value?.ToLowerInvariant() ?? "";
        if (!SafeMethods.Contains(context.Request.Method) &&
            context.Request.Path.StartsWithSegments("/api") &&
            !ExemptPaths.Contains(requestPath))
        {
            var header = context.Request.Headers[HeaderName].ToString();
            if (string.IsNullOrEmpty(header) || !CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(header),
                    System.Text.Encoding.UTF8.GetBytes(token)))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new
                {
                    title = "请求校验失败",
                    status = 400,
                    detail = "安全令牌缺失或不匹配，请刷新页面后重试。"
                });
                return;
            }
        }

        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
        context.Response.Headers["Referrer-Policy"] = "same-origin";

        await next(context);
    }
}


