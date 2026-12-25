using Microsoft.EntityFrameworkCore;

namespace Shuheng.Infrastructure;

// 记录履办凭证，不在此表中复制文书、证据原件或会员敏感资料。
public sealed class CharterRecord
{
    public int Id { get; set; }
    public int ApplicantId { get; set; }
    public int Chapter { get; set; }
    public int Article { get; set; }
    public string Subject { get; set; } = "";
    public string FieldsJson { get; set; } = "";
    public string State { get; set; } = "Open";
    public int Stage { get; set; }
    public int Revision { get; set; }
    public long Created { get; set; }
    public long? Due { get; set; }
    public int Severity { get; set; }
    public bool Extended { get; set; }
    public long? Known { get; set; }
}

public sealed class CharterEvent
{
    public int Id { get; set; }
    public int RecordId { get; set; }
    public int ActorId { get; set; }
    public string Label { get; set; } = "";
    public string Note { get; set; } = "";
    public long At { get; set; }
}

public partial class ShuhengDbContext
{
    public DbSet<CharterRecord> CharterRecords => Set<CharterRecord>();
    public DbSet<CharterEvent> CharterEvents => Set<CharterEvent>();

    private static void ConfigureCharter(ModelBuilder b)
    {
        b.Entity<CharterRecord>().Property(r => r.Revision).IsConcurrencyToken();
        b.Entity<CharterRecord>().HasIndex(r => new { r.ApplicantId, r.Id });
        b.Entity<CharterRecord>().HasIndex(r => new { r.Chapter, r.State });
        b.Entity<CharterEvent>().HasIndex(e => new { e.RecordId, e.Id });
    }
}

public static class CharterSchemaUpgrade
{
    public static async Task EnsureAsync(ShuhengDbContext db)
    {
        // 此处只拼接固定的提供程序方言；用户内容始终通过 EF 参数写入。
        var sqlite = db.Database.IsSqlite();
        var id = sqlite ? "INTEGER PRIMARY KEY AUTOINCREMENT" : "INT AUTO_INCREMENT PRIMARY KEY";
        var indexes = sqlite ? "" : ", INDEX ix_charter_owner (ApplicantId, Id), INDEX ix_charter_queue (Chapter, State)";
        var timeline = sqlite ? "" : ", INDEX ix_charter_events (RecordId, Id)";
        var records = $"""
            CREATE TABLE IF NOT EXISTS CharterRecords (
              Id {id}, ApplicantId INT NOT NULL, Chapter INT NOT NULL, Article INT NOT NULL,
              Subject VARCHAR(120) NOT NULL, FieldsJson TEXT NOT NULL, State VARCHAR(16) NOT NULL,
              Stage INT NOT NULL, Revision INT NOT NULL, Created BIGINT NOT NULL, Due BIGINT NULL,
              Severity INT NOT NULL, Extended BOOLEAN NOT NULL, Known BIGINT NULL {indexes})
            """;
        var events = $"""
            CREATE TABLE IF NOT EXISTS CharterEvents (
              Id {id}, RecordId INT NOT NULL, ActorId INT NOT NULL, Label VARCHAR(120) NOT NULL,
              Note TEXT NOT NULL, At BIGINT NOT NULL {timeline})
            """;
        await db.Database.ExecuteSqlRawAsync(records);
        await db.Database.ExecuteSqlRawAsync(events);
        if (!sqlite) return;
        await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_CharterRecords_ApplicantId_Id ON CharterRecords(ApplicantId, Id)");
        await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_CharterRecords_Chapter_State ON CharterRecords(Chapter, State)");
        await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_CharterEvents_RecordId_Id ON CharterEvents(RecordId, Id)");
    }
}
