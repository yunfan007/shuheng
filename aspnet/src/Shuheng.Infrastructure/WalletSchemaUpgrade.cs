using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Shuheng.Domain.Entities;

namespace Shuheng.Infrastructure;

/// <summary>EnsureCreated 不会升级旧库。仅创建钱包新增表、索引，不重建库或改写历史余额和事项。</summary>
public static class WalletSchemaUpgrade
{
    public static async Task EnsureAsync(ShuhengDbContext db, CancellationToken ct = default)
    {
        // 使用当前提供程序生成 DDL，使 SQLite / MySQL 的自增、外键、类型与全新安装保持一致。
        var sqlite = db.Database.IsSqlite();
        var tables = await db.Database.SqlQueryRaw<string>(sqlite
            ? "SELECT name FROM sqlite_master WHERE type='table'"
            : "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA=DATABASE()")
            .ToListAsync(ct);
        var indexes = await db.Database.SqlQueryRaw<string>(sqlite
            ? "SELECT name FROM sqlite_master WHERE type='index'"
            : "SELECT INDEX_NAME FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA=DATABASE()")
            .ToListAsync(ct);
        var wallet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { nameof(db.WalletAccounts), nameof(db.WalletCards), nameof(db.WalletEntries), nameof(db.MatterCharges),
              nameof(db.FeeNotices), nameof(db.FeeCases) };
        var model = db.GetService<IDesignTimeModel>().Model;
        var operations = db.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel())
            .Where(op => op switch
            {
                CreateTableOperation t => wallet.Contains(t.Name) && !tables.Contains(t.Name, StringComparer.OrdinalIgnoreCase),
                CreateIndexOperation i => wallet.Contains(i.Table) && !indexes.Contains(i.Name, StringComparer.OrdinalIgnoreCase),
                _ => false
            }).ToArray();
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(operations, model))
            await db.Database.ExecuteSqlRawAsync(command.CommandText, ct);

        if (!await db.Roles.AnyAsync(x => x.Code == "FINANCE", ct))
        {
            db.Roles.Add(new Role { Code = "FINANCE", Name = "财务员", Rank = 50, IsAdministrative = false,
                Description = "负责内部充值卡发放、作废与核对，不因此获得行政管理权限。" });
            await db.SaveChangesAsync(ct);
        }
    }
}
