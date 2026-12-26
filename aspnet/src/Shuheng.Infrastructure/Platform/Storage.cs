// ─────────────────────────────────────────────────────────────
// 文件：Storage.cs
// 说明：持久化辅助。SequenceService 用独立作用域生成持久化流水，避免把调用方未完成的实体改动一起保存；FileStorage 负责扩展名白名单、大小限制、哈希和按年月落盘。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shuheng.Domain.Entities;

namespace Shuheng.Infrastructure.Platform;

/// <summary>
/// 流水编号。统一「前缀-年份-序号」格式，序号按年递增，事务内取最大值加一。
/// 每次取号使用独立作用域，避免把调用方尚未完成的实体改动一起保存。
/// </summary>
public sealed class SequenceService(IServiceScopeFactory scopeFactory)
{
    // SQLite 为单写库；进程内串行化可避免两个请求同时读到同一最大值而发出重复编号。
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task EnsureAtLeastAsync(string prefix, int year, int minimum, CancellationToken ct = default)
    {
        if (minimum <= 0) return;
        await Gate.WaitAsync(ct);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ShuhengDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var key = "seq:" + $"{prefix}-{year}-";
            var currentText = await db.Settings.AsNoTracking()
                .Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
            var current = int.TryParse(currentText, out var value) ? value : 0;
            if (current < minimum)
            {
                var setting = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
                if (setting is null)
                    db.Settings.Add(new Setting { Key = key, Value = minimum.ToString(), UpdatedAt = DateTime.UtcNow });
                else
                {
                    setting.Value = minimum.ToString();
                    setting.UpdatedAt = DateTime.UtcNow;
                }
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    public Task<string> NextAsync(string prefix, CancellationToken ct = default) =>
        NextAsync(prefix, DateTime.UtcNow.Year, ct);

    /// <summary>按日流水校准：兼容种子数据或旧库中已存在的同日编号。</summary>
    public async Task EnsureDailyAtLeastAsync(string prefix, DateTime day, int minimum, CancellationToken ct = default)
    {
        if (minimum <= 0) return;
        await Gate.WaitAsync(ct);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ShuhengDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var key = "seq:" + $"{prefix}-{day:yyyyMMdd}-";
            var currentText = await db.Settings.AsNoTracking()
                .Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
            var current = int.TryParse(currentText, out var value) ? value : 0;
            if (current < minimum)
            {
                var setting = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
                if (setting is null)
                    db.Settings.Add(new Setting { Key = key, Value = minimum.ToString(), UpdatedAt = DateTime.UtcNow });
                else
                {
                    setting.Value = minimum.ToString();
                    setting.UpdatedAt = DateTime.UtcNow;
                }
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>按日流水：用于“前缀-YYYYMMDD-序号”类编号，跨进程重启仍延续。</summary>
    public async Task<int> NextDailyAsync(string prefix, DateTime day, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ShuhengDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var head = $"{prefix}-{day:yyyyMMdd}-";
            var max = await db.Settings.AsNoTracking()
                .Where(s => s.Key == "seq:" + head)
                .Select(s => s.Value)
                .FirstOrDefaultAsync(ct);
            var next = int.TryParse(max, out var value) ? value + 1 : 1;

            var setting = await db.Settings.FirstOrDefaultAsync(s => s.Key == "seq:" + head, ct);
            if (setting is null)
                db.Settings.Add(new Setting { Key = "seq:" + head, Value = next.ToString(), UpdatedAt = DateTime.UtcNow });
            else
            {
                setting.Value = next.ToString();
                setting.UpdatedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return next;
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<string> NextAsync(string prefix, int year, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ShuhengDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var head = $"{prefix}-{year}-";
            var max = await db.Settings.AsNoTracking()
                .Where(s => s.Key == "seq:" + head)
                .Select(s => s.Value)
                .FirstOrDefaultAsync(ct);

            var next = int.TryParse(max, out var value) ? value + 1 : 1;

            var setting = await db.Settings.FirstOrDefaultAsync(s => s.Key == "seq:" + head, ct);
            if (setting is null)
            {
                db.Settings.Add(new Setting { Key = "seq:" + head, Value = next.ToString(), UpdatedAt = DateTime.UtcNow });
            }
            else
            {
                setting.Value = next.ToString();
                setting.UpdatedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return $"{head}{next:0000}";
        }
        finally
        {
            Gate.Release();
        }
    }
}

/// <summary>
/// 本地文件存储。按年月分目录，文件名以随机标识，扩展名白名单；
/// 旧版 uploads 目录下可直接执行脚本的隐患由此消除。
/// </summary>
public sealed class FileStorage(string rootPath)
{
    private static readonly HashSet<string> AllowedExtensions =
    [
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".zip", ".7z", ".tex",
        ".csv", ".json", ".html", ".htm"
    ];

    public const long MaxBytes = 50L * 1024 * 1024;

    public string RootPath { get; } = rootPath;

    public async Task<(string RelativePath, string Hash, long Size)> SaveAsync(
        Stream content, string originalName, CancellationToken ct = default)
    {
        var extension = Path.GetExtension(originalName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
            throw new InvalidOperationException($"不允许的文件类型：{extension}");

        var folder = Path.Combine(RootPath, DateTime.UtcNow.ToString("yyyyMM"));
        Directory.CreateDirectory(folder);

        var storedName = $"{Guid.NewGuid():N}{extension}";
        var fullPath = Path.Combine(folder, storedName);

        await using (var target = File.Create(fullPath))
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > MaxBytes)
                {
                    await target.DisposeAsync();
                    File.Delete(fullPath);
                    throw new InvalidOperationException("文件超过 50MB 上限。");
                }

                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }

        var size = new FileInfo(fullPath).Length;
        if (size > MaxBytes)
        {
            File.Delete(fullPath);
            throw new InvalidOperationException("文件超过 50MB 上限。");
        }

        string hash;
        await using (var stream = File.OpenRead(fullPath))
        {
            hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, ct));
        }

        var relative = Path.Combine(DateTime.UtcNow.ToString("yyyyMM"), storedName).Replace('\\', '/');
        return (relative, hash, size);
    }

    public string Resolve(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var full = Path.GetFullPath(Path.Combine(RootPath, normalized));
        var root = Path.GetFullPath(RootPath);
        // 必须以目录分隔符收尾再比较，否则同级的 storage-backup 等目录也会被误判为存储根目录内。
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("非法的文件路径。");
        return full;
    }

    public void Delete(string relativePath)
    {
        var full = Resolve(relativePath);
        if (File.Exists(full)) File.Delete(full);
    }
}


