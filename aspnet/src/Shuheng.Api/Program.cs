// ─────────────────────────────────────────────────────────────
// 文件：Program.cs
// 说明：应用启动与请求管线。注册数据库、认证 Cookie、控制器、过滤器、异常映射和静态前端托管；启动时创建 App_Data 并执行种子，保证首次运行即可登录。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Shuheng.Api.Auth;
using Shuheng.Api.Seed;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Platform;

var builder = WebApplication.CreateBuilder(args);

// 兼容部署文档中的短环境变量名，避免指定了生产库或禁用演示数据却仍使用默认配置。
foreach (var (variable, key) in new[]
{
    ("SHUHENG_DB_PROVIDER", "Database:Provider"), ("SHUHENG_CONNECTION", "ConnectionStrings:Default"),
    ("SHUHENG_SEED_DEMO", "Platform:SeedDemoData"), ("SHUHENG_UPLOAD_ROOT", "Platform:UploadRoot"),
    ("SHUHENG_FOUNDER_PASSWORD", "Platform:FounderPassword")
})
{
    var value = Environment.GetEnvironmentVariable(variable);
    if (!string.IsNullOrWhiteSpace(value)) builder.Configuration[key] = value;
}

builder.Services.AddShuhengInfrastructure(builder.Configuration);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "shuheng_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.None
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();
// 按已认证的会员编号限流，不信任客户端自报的 IP；多实例部署还应在入口集中限流。
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (rejection, _) =>
    {
        var seconds = rejection.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
            ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 60;
        rejection.HttpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    };
    options.AddPolicy("wallet-redeem", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<MemberContext>();
builder.Services.AddScoped<PendingMemberFilter>();
builder.Services.AddScoped<BannedMemberFilter>();
builder.Services.AddScoped<ForcePasswordFilter>();
builder.Services.AddScoped<Shuheng.Api.Auth.VoteEligibility>();
builder.Services.AddScoped<DatabaseSeeder>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddControllers(options =>
    {
        options.Filters.Add<PendingMemberFilter>();
        options.Filters.Add<BannedMemberFilter>();
        options.Filters.Add<ForcePasswordFilter>();
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddProblemDetails();
builder.Services.AddResponseCompression(options =>
{
    // API 的 JSON 与前端静态资源都可能较大；同时启用 Brotli 与 Gzip，
    // 由客户端 Accept-Encoding 协商。HTTPS 下也压缩，避免反向代理未压缩时白跑带宽。
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 52L * 1024 * 1024;
});

var app = builder.Build();

// SQLite 与上传目录需先就位，否则首次启动会因目录缺失而失败。
Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "App_Data"));

app.UseExceptionHandler(handler => handler.Run(async context =>
{
    var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
    var status = feature?.Error switch
    {
        DomainRuleException => StatusCodes.Status400BadRequest,
        DbUpdateConcurrencyException => StatusCodes.Status409Conflict,
        UnauthorizedAccessException => StatusCodes.Status403Forbidden,
        KeyNotFoundException => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status500InternalServerError
    };
    var title = status switch
    {
        400 => "请求不符合规则",
        403 => "无权办理",
        404 => "对象不存在",
        409 => "状态已变更，请刷新后重试。",
        _ => "服务器内部错误"
    };

    context.Response.StatusCode = status;
    context.Response.ContentType = "application/problem+json; charset=utf-8";
    if (status == StatusCodes.Status500InternalServerError)
    {
        // 未预期异常写日志，对外只给通用说明，避免泄露内部类型与字段。
        app.Logger.LogError(feature?.Error, "未处理异常：{Path}", context.Request.Path);
    }
    await context.Response.WriteAsJsonAsync(new
    {
        type = "about:blank",
        title = title,
        status,
        detail = status switch
        {
            500 => "服务器内部错误，请稍后重试或联系管理员。",
            409 => title,
            _ => feature?.Error.Message ?? "未知错误"
        }
    });
}));

app.UseResponseCompression();

// 基础安全响应头统一放在管线最前，API、静态资源和错误响应都覆盖。
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers["Referrer-Policy"] = "same-origin";
    headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        // 前端构建产物带内容哈希，可长期缓存；index.html 不缓存，避免升级后取到旧壳。
        var path = context.Context.Request.Path.Value ?? string.Empty;
        if (context.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            context.Context.Response.Headers.CacheControl = "no-cache, no-store";
        }
        else if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase))
        {
            context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        }
    }
});

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<CsrfMiddleware>();
app.UseRateLimiter();

app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    product = "枢衡",
    version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.1.0",
    time = DateTimeOffset.UtcNow
}));

// SPA 路由回退；/api 下的未匹配路径仍应返回 404，而不是 index.html。
app.MapFallback(async context =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { title = "接口不存在", status = 404 });
        return;
    }

    var index = Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "index.html");
    if (!File.Exists(index))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsync("前端尚未构建：请在前端目录执行 npm install && npm run build。");
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache, no-store";
    await context.Response.SendFileAsync(index);
});

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ShuhengDbContext>();
    await db.Database.EnsureCreatedAsync();
    await JudicialSchemaUpgrade.EnsureAsync(db, app.Logger);
    await CharterSchemaUpgrade.EnsureAsync(db);

    var options = scope.ServiceProvider.GetRequiredService<PlatformOptions>();
    Directory.CreateDirectory(options.UploadRoot);

    var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    await seeder.SeedAsync();
    await JudicialSeeder.SeedAsync(db);
    // 钱包升级会补充财务职务，必须先让初始种子建立组织和基础职务。
    await WalletSchemaUpgrade.EnsureAsync(db);
}

app.Run();

/// <summary>
/// 应用启动与请求管线。注册数据库、认证 Cookie、控制器、过滤器、异常映射和静态前端托管；启动时创建 App_Data 并执行种子，保证首次运行即可登录。
/// </summary>
public partial class Program;
