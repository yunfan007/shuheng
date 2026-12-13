// ─────────────────────────────────────────────────────────────
// 文件：InfrastructureRegistration.cs
// 说明：基础设施依赖注入。注册 EF Core（SQLite/MySQL）、口令哈希、OpenPGP、敏感字段保护、上传存储、机关层级、审计、通知与流水服务，并解析部署配置。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shuheng.Infrastructure.Platform;
using Shuheng.Infrastructure.Security;

namespace Shuheng.Infrastructure;

/// <summary>
/// 部署配置。产品名、组织名、上传根目录、主密钥、自动迁移与演示数据开关均从配置节读取；
/// 主密钥用于加密 TOTP 秘钥与 GPG 私钥，生产环境必须显式配置且不得入库。
/// </summary>
public sealed class PlatformOptions
{
    public string ProductName { get; set; } = "枢衡";
    public string OrganizationName { get; set; } = "示例组织";
    public string UploadRoot { get; set; } = "App_Data/uploads";
    public string MasterKey { get; set; } = "";
    public bool AutoMigrate { get; set; } = true;
    public bool SeedDemoData { get; set; } = true;
    public string PublicBaseUrl { get; set; } = "";
}

/// <summary>
/// 基础设施注册入口。按 Database:Provider 选择 SQLite 或 MySQL，注册仓储、安全服务、机关层级、审计、通知与流水；
/// 控制器不直接 new 这些服务，便于测试替换与统一生命周期。
/// </summary>
public static class InfrastructureRegistration
{
    public static IServiceCollection AddShuhengInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var provider = (config["Database:Provider"] ?? "Sqlite").Trim();
        var connectionString = config.GetConnectionString("Default")
                               ?? "Data Source=App_Data/shuheng.db";

        if (!provider.Equals("MySql", StringComparison.OrdinalIgnoreCase))
        {
            // SQLite 的相对路径一律以程序目录为基准，避免随启动目录漂移。
            var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString);
            if (!Path.IsPathRooted(builder.DataSource))
            {
                var absolute = Path.Combine(AppContext.BaseDirectory, builder.DataSource);
                Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
                builder.DataSource = absolute;
                connectionString = builder.ToString();
            }
        }

        services.AddDbContext<ShuhengDbContext>(options =>
        {
            if (provider.Equals("MySql", StringComparison.OrdinalIgnoreCase))
            {
                options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString),
                    mysql => mysql.EnableStringComparisonTranslations());
            }
            else
            {
                options.UseSqlite(connectionString);
            }
        });

        services.AddSingleton(new PasswordHasher());
        services.AddSingleton<OpenPgpService>();

        var masterKey = config["Security:MasterKey"];
        if (string.IsNullOrWhiteSpace(masterKey))
            masterKey = Environment.GetEnvironmentVariable("SHUHENG_MASTER_KEY");
        masterKey ??= "";
        services.AddSingleton(new SecretProtector(masterKey));

        var options = new PlatformOptions();
        config.GetSection("Platform").Bind(options);
        options.MasterKey = masterKey;
        options.UploadRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, options.UploadRoot));
        services.AddSingleton(options);
        services.AddSingleton(new FileStorage(options.UploadRoot));

        services.AddScoped<OrgHierarchyService>();
        services.AddScoped<AuditService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<SequenceService>();

        return services;
    }
}


