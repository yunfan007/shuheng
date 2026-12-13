// ─────────────────────────────────────────────────────────────
// 文件：JudicialSchemaUpgrade.cs
// 说明：司法模块的增量建表与补列。首次运行由 EnsureCreated 建全量库；已有 1.x 数据库在此补齐司法字段与从属表，不破坏既有数据。
// 维护：新增司法实体或字段时，必须同时在此登记 SQLite 与 MySQL 两种定义。
// ─────────────────────────────────────────────────────────────

using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Shuheng.Infrastructure.Platform;

public static class JudicialSchemaUpgrade
{
    public static async Task EnsureAsync(ShuhengDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(ct);
        try
        {
            var sqlite = db.Database.IsSqlite();
            await AddColumnsAsync(db, connection, sqlite, logger, ct);
            foreach (var sql in sqlite ? SqliteTables : MySqlTables)
                await ExecuteAsync(connection, sql, ct);
            logger.LogInformation("司法模块数据库结构已就绪。");
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private static async Task AddColumnsAsync(ShuhengDbContext db, DbConnection connection, bool sqlite,
        ILogger logger, CancellationToken ct)
    {
        var caseColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ProcedureLevel"] = sqlite ? "INTEGER NOT NULL DEFAULT 1" : "INT NOT NULL DEFAULT 1",
            ["OffenseCode"] = Text(sqlite),
            ["OffenseName"] = Text(sqlite),
            ["ChargesJson"] = LongText(sqlite),
            ["ProposedSanction"] = Int(sqlite),
            ["FineAmount"] = sqlite ? "TEXT NOT NULL DEFAULT '0'" : "DECIMAL(12,2) NOT NULL DEFAULT 0",
            ["SuspensionDays"] = Int(sqlite),
            ["Confiscation"] = Bool(sqlite),
            ["UnwelcomeMonths"] = Int(sqlite),
            ["GuaranteeRequired"] = Bool(sqlite),
            ["ProsecutorId"] = "INTEGER NULL",
            ["ProsecutionStatus"] = Int(sqlite),
            ["ProsecutionDecision"] = LongText(sqlite),
            ["AcceptedAt"] = DateTimeType(sqlite),
            ["IndictedAt"] = DateTimeType(sqlite),
            ["IndictmentServedAt"] = DateTimeType(sqlite),
            ["NoticeServedAt"] = DateTimeType(sqlite),
            ["TrialStartedAt"] = DateTimeType(sqlite),
            ["JudgmentAt"] = DateTimeType(sqlite),
            ["JudgmentPublishedAt"] = DateTimeType(sqlite),
            ["AppealDeadline"] = DateTimeType(sqlite),
            ["AppealWaived"] = Bool(sqlite),
            ["EffectiveAt"] = DateTimeType(sqlite),
            ["ExecutionStartedAt"] = DateTimeType(sqlite),
            ["ExecutionCompletedAt"] = DateTimeType(sqlite),
            ["ClosedAt"] = DateTimeType(sqlite),
            ["JudgmentNo"] = Text(sqlite),
            ["JudgmentSummary"] = LongText(sqlite),
            ["JudgmentReasoning"] = LongText(sqlite),
            ["DefenseAgentId"] = "INTEGER NULL",
            ["DefenseStatement"] = LongText(sqlite),
            ["TrialPanelSize"] = Int(sqlite),
            ["IsPublished"] = Bool(sqlite),
            ["PublicSummary"] = LongText(sqlite),
            ["PardonId"] = "INTEGER NULL",
            ["MediationId"] = "INTEGER NULL",
            ["ProcedureNote"] = LongText(sqlite)
        };
        var appealColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Kind"] = Int(sqlite),
            ["DecisionType"] = Int(sqlite),
            ["Grounds"] = LongText(sqlite),
            ["OriginalDecision"] = LongText(sqlite),
            ["FiledAt"] = DateTimeType(sqlite),
            ["Deadline"] = DateTimeType(sqlite),
            ["HearingNote"] = LongText(sqlite)
        };

        await EnsureColumnsAsync(connection, sqlite, "DisciplineCases", caseColumns, logger, ct);
        await EnsureColumnsAsync(connection, sqlite, "Appeals", appealColumns, logger, ct);
    }

    private static async Task EnsureColumnsAsync(DbConnection connection, bool sqlite, string table,
        IReadOnlyDictionary<string, string> columns, ILogger logger, CancellationToken ct)
    {
        var existing = await ReadColumnsAsync(connection, sqlite, table, ct);
        foreach (var (name, definition) in columns)
        {
            if (existing.Contains(name)) continue;
            var sql = sqlite
                ? $"ALTER TABLE \"{table}\" ADD COLUMN \"{name}\" {definition};"
                : $"ALTER TABLE `{table}` ADD COLUMN `{name}` {definition};";
            try
            {
                await ExecuteAsync(connection, sql, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "补充司法字段失败：{Table}.{Column}", table, name);
            }
        }
    }

    private static async Task<HashSet<string>> ReadColumnsAsync(DbConnection connection, bool sqlite, string table,
        CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sqlite
            ? $"PRAGMA table_info(\"{table}\");"
            : "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t;";
        if (!sqlite)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@t";
            p.Value = table;
            cmd.Parameters.Add(p);
        }
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(Convert.ToString(reader.GetValue(sqlite ? 1 : 0)) ?? "");
        return result;
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string Text(bool sqlite) => sqlite ? "TEXT NOT NULL DEFAULT ''" : "VARCHAR(255) NOT NULL DEFAULT ''";
    private static string LongText(bool sqlite) => sqlite ? "TEXT NOT NULL DEFAULT ''" : "LONGTEXT NULL";
    private static string Int(bool sqlite) => sqlite ? "INTEGER NOT NULL DEFAULT 0" : "INT NOT NULL DEFAULT 0";
    private static string Bool(bool sqlite) => sqlite ? "INTEGER NOT NULL DEFAULT 0" : "TINYINT(1) NOT NULL DEFAULT 0";
    private static string DateTimeType(bool sqlite) => sqlite ? "TEXT NULL" : "DATETIME(6) NULL";

    private static readonly string[] SqliteTables =
    [
        """
        CREATE TABLE IF NOT EXISTS "JudicialPanelMembers" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialPanelMembers" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "MemberId" INTEGER NOT NULL, "Role" TEXT NOT NULL DEFAULT '',
          "Vote" TEXT NOT NULL DEFAULT '', "Opinion" TEXT NOT NULL DEFAULT '',
          "IsRecused" INTEGER NOT NULL DEFAULT 0, "CreatedAt" TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialEvidence" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialEvidence" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "ExhibitNo" TEXT NOT NULL DEFAULT '', "Type" INTEGER NOT NULL DEFAULT 0,
          "Title" TEXT NOT NULL DEFAULT '', "Source" TEXT NOT NULL DEFAULT '', "Description" TEXT NOT NULL DEFAULT '',
          "FilePath" TEXT NOT NULL DEFAULT '', "Hash" TEXT NOT NULL DEFAULT '', "CollectedById" INTEGER NULL,
          "CollectedAt" TEXT NOT NULL, "Admissibility" INTEGER NOT NULL DEFAULT 0,
          "ExaminationNote" TEXT NOT NULL DEFAULT '', "ExaminedAt" TEXT NULL, "IsSealed" INTEGER NOT NULL DEFAULT 0
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialHearings" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialHearings" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "ScheduledAt" TEXT NOT NULL, "HeldAt" TEXT NULL, "PresidedById" INTEGER NULL,
          "Participants" TEXT NOT NULL DEFAULT '', "IsPublic" INTEGER NOT NULL DEFAULT 1,
          "Transcript" TEXT NOT NULL DEFAULT '', "Statements" TEXT NOT NULL DEFAULT '',
          "EvidenceNote" TEXT NOT NULL DEFAULT '', "FinalStatement" TEXT NOT NULL DEFAULT '',
          "AbsentNote" TEXT NOT NULL DEFAULT '', "SignedById" INTEGER NULL, "SignedAt" TEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialServiceRecords" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialServiceRecords" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "DocType" TEXT NOT NULL DEFAULT '', "Method" TEXT NOT NULL DEFAULT '',
          "ServedAt" TEXT NOT NULL, "Receipt" TEXT NOT NULL DEFAULT '', "Deadline" TEXT NULL,
          "Note" TEXT NOT NULL DEFAULT '', "ServedById" INTEGER NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialExecutions" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialExecutions" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "Status" INTEGER NOT NULL DEFAULT 0, "Measures" TEXT NOT NULL DEFAULT '',
          "FineAmount" TEXT NOT NULL DEFAULT '0', "FinePaid" TEXT NOT NULL DEFAULT '0',
          "SuspendedUntil" TEXT NULL, "StartedAt" TEXT NOT NULL, "CompletedAt" TEXT NULL,
          "Note" TEXT NOT NULL DEFAULT '', "PublishedAt" TEXT NULL, "CreatedById" INTEGER NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "ExecutionObjections" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_ExecutionObjections" PRIMARY KEY AUTOINCREMENT,
          "ExecutionId" INTEGER NOT NULL, "MemberId" INTEGER NOT NULL, "Reason" TEXT NOT NULL DEFAULT '',
          "Status" TEXT NOT NULL DEFAULT 'Pending', "Decision" TEXT NOT NULL DEFAULT '',
          "CreatedAt" TEXT NOT NULL, "DecidedAt" TEXT NULL, "DecidedById" INTEGER NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "MediationCases" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_MediationCases" PRIMARY KEY AUTOINCREMENT,
          "Code" TEXT NOT NULL DEFAULT '', "ApplicantId" INTEGER NOT NULL, "RespondentId" INTEGER NOT NULL,
          "Subject" TEXT NOT NULL DEFAULT '', "Status" INTEGER NOT NULL DEFAULT 0, "MediatorId" INTEGER NULL,
          "Agreement" TEXT NOT NULL DEFAULT '', "FailureNote" TEXT NOT NULL DEFAULT '',
          "RelatedCaseId" INTEGER NULL, "CreatedAt" TEXT NOT NULL, "ClosedAt" TEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "PardonOrders" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_PardonOrders" PRIMARY KEY AUTOINCREMENT,
          "Code" TEXT NOT NULL DEFAULT '', "Type" INTEGER NOT NULL DEFAULT 0, "TargetMemberId" INTEGER NULL,
          "Scope" TEXT NOT NULL DEFAULT '', "Reason" TEXT NOT NULL DEFAULT '', "EffectiveAt" TEXT NOT NULL,
          "OrderText" TEXT NOT NULL DEFAULT '', "CaseId" INTEGER NULL, "CreatedById" INTEGER NOT NULL,
          "CreatedAt" TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialProtests" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialProtests" PRIMARY KEY AUTOINCREMENT,
          "Code" TEXT NOT NULL DEFAULT '', "InspectorId" INTEGER NOT NULL, "Scope" TEXT NOT NULL DEFAULT '',
          "Grounds" TEXT NOT NULL DEFAULT '', "Status" INTEGER NOT NULL DEFAULT 0, "Decision" TEXT NOT NULL DEFAULT '',
          "CreatedAt" TEXT NOT NULL, "DecidedAt" TEXT NULL, "DecidedById" INTEGER NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "RecusalRequests" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_RecusalRequests" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NULL, "TargetMemberId" INTEGER NOT NULL, "RequestedById" INTEGER NOT NULL,
          "Reason" TEXT NOT NULL DEFAULT '', "Status" INTEGER NOT NULL DEFAULT 0, "Decision" TEXT NOT NULL DEFAULT '',
          "CreatedAt" TEXT NOT NULL, "DecidedAt" TEXT NULL, "DecidedById" INTEGER NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "OffenseDefinitions" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_OffenseDefinitions" PRIMARY KEY AUTOINCREMENT,
          "Code" TEXT NOT NULL DEFAULT '', "Name" TEXT NOT NULL DEFAULT '', "Article" TEXT NOT NULL DEFAULT '',
          "MinSanction" INTEGER NOT NULL DEFAULT 1, "MaxSanction" INTEGER NOT NULL DEFAULT 1,
          "FineMin" TEXT NOT NULL DEFAULT '0', "FineMax" TEXT NOT NULL DEFAULT '0',
          "SuspensionMinDays" INTEGER NOT NULL DEFAULT 0, "SuspensionMaxDays" INTEGER NOT NULL DEFAULT 0,
          "AllowsConfiscation" INTEGER NOT NULL DEFAULT 0, "AllowsExpulsion" INTEGER NOT NULL DEFAULT 0,
          "AllowsUnwelcomeList" INTEGER NOT NULL DEFAULT 0, "IsActive" INTEGER NOT NULL DEFAULT 1,
          "Notes" TEXT NOT NULL DEFAULT ''
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "UnwelcomeListEntries" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_UnwelcomeListEntries" PRIMARY KEY AUTOINCREMENT,
          "MemberId" INTEGER NOT NULL, "CaseId" INTEGER NULL, "Reason" TEXT NOT NULL DEFAULT '',
          "StartAt" TEXT NOT NULL, "EndAt" TEXT NOT NULL, "IsActive" INTEGER NOT NULL DEFAULT 1,
          "RemovedAt" TEXT NULL, "CreatedAt" TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialEvents" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialEvents" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "Stage" TEXT NOT NULL DEFAULT '', "Action" TEXT NOT NULL DEFAULT '',
          "ActorId" INTEGER NULL, "Detail" TEXT NOT NULL DEFAULT '', "CreatedAt" TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "JudicialParticipants" (
          "Id" INTEGER NOT NULL CONSTRAINT "PK_JudicialParticipants" PRIMARY KEY AUTOINCREMENT,
          "CaseId" INTEGER NOT NULL, "MemberId" INTEGER NULL, "Role" INTEGER NOT NULL DEFAULT 0,
          "Name" TEXT NOT NULL DEFAULT '', "Note" TEXT NOT NULL DEFAULT ''
        );
        """
    ];

    private static readonly string[] MySqlTables =
    [
        """
        CREATE TABLE IF NOT EXISTS `JudicialPanelMembers` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `MemberId` INT NOT NULL, `Role` VARCHAR(255) NOT NULL DEFAULT '',
          `Vote` VARCHAR(64) NOT NULL DEFAULT '', `Opinion` LONGTEXT NULL,
          `IsRecused` TINYINT(1) NOT NULL DEFAULT 0, `CreatedAt` DATETIME(6) NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialEvidence` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `ExhibitNo` VARCHAR(64) NOT NULL DEFAULT '', `Type` INT NOT NULL DEFAULT 0,
          `Title` VARCHAR(255) NOT NULL DEFAULT '', `Source` VARCHAR(255) NOT NULL DEFAULT '',
          `Description` LONGTEXT NULL, `FilePath` VARCHAR(512) NOT NULL DEFAULT '',
          `Hash` VARCHAR(128) NOT NULL DEFAULT '', `CollectedById` INT NULL, `CollectedAt` DATETIME(6) NOT NULL,
          `Admissibility` INT NOT NULL DEFAULT 0, `ExaminationNote` LONGTEXT NULL,
          `ExaminedAt` DATETIME(6) NULL, `IsSealed` TINYINT(1) NOT NULL DEFAULT 0
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialHearings` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `ScheduledAt` DATETIME(6) NOT NULL, `HeldAt` DATETIME(6) NULL,
          `PresidedById` INT NULL, `Participants` LONGTEXT NULL, `IsPublic` TINYINT(1) NOT NULL DEFAULT 1,
          `Transcript` LONGTEXT NULL, `Statements` LONGTEXT NULL, `EvidenceNote` LONGTEXT NULL,
          `FinalStatement` LONGTEXT NULL, `AbsentNote` LONGTEXT NULL,
          `SignedById` INT NULL, `SignedAt` DATETIME(6) NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialServiceRecords` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `DocType` VARCHAR(128) NOT NULL DEFAULT '',
          `Method` VARCHAR(64) NOT NULL DEFAULT '', `ServedAt` DATETIME(6) NOT NULL,
          `Receipt` VARCHAR(255) NOT NULL DEFAULT '', `Deadline` DATETIME(6) NULL,
          `Note` LONGTEXT NULL, `ServedById` INT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialExecutions` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `Status` INT NOT NULL DEFAULT 0, `Measures` LONGTEXT NULL,
          `FineAmount` DECIMAL(12,2) NOT NULL DEFAULT 0, `FinePaid` DECIMAL(12,2) NOT NULL DEFAULT 0,
          `SuspendedUntil` DATETIME(6) NULL, `StartedAt` DATETIME(6) NOT NULL, `CompletedAt` DATETIME(6) NULL,
          `Note` LONGTEXT NULL, `PublishedAt` DATETIME(6) NULL, `CreatedById` INT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `ExecutionObjections` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `ExecutionId` INT NOT NULL, `MemberId` INT NOT NULL, `Reason` LONGTEXT NULL,
          `Status` VARCHAR(32) NOT NULL DEFAULT 'Pending', `Decision` LONGTEXT NULL,
          `CreatedAt` DATETIME(6) NOT NULL, `DecidedAt` DATETIME(6) NULL, `DecidedById` INT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `MediationCases` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `Code` VARCHAR(64) NOT NULL DEFAULT '', `ApplicantId` INT NOT NULL, `RespondentId` INT NOT NULL,
          `Subject` VARCHAR(255) NOT NULL DEFAULT '', `Status` INT NOT NULL DEFAULT 0, `MediatorId` INT NULL,
          `Agreement` LONGTEXT NULL, `FailureNote` LONGTEXT NULL, `RelatedCaseId` INT NULL,
          `CreatedAt` DATETIME(6) NOT NULL, `ClosedAt` DATETIME(6) NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `PardonOrders` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `Code` VARCHAR(64) NOT NULL DEFAULT '', `Type` INT NOT NULL DEFAULT 0, `TargetMemberId` INT NULL,
          `Scope` VARCHAR(255) NOT NULL DEFAULT '', `Reason` LONGTEXT NULL,
          `EffectiveAt` DATETIME(6) NOT NULL, `OrderText` LONGTEXT NULL, `CaseId` INT NULL,
          `CreatedById` INT NOT NULL, `CreatedAt` DATETIME(6) NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialProtests` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `Code` VARCHAR(64) NOT NULL DEFAULT '', `InspectorId` INT NOT NULL,
          `Scope` VARCHAR(255) NOT NULL DEFAULT '', `Grounds` LONGTEXT NULL,
          `Status` INT NOT NULL DEFAULT 0, `Decision` LONGTEXT NULL,
          `CreatedAt` DATETIME(6) NOT NULL, `DecidedAt` DATETIME(6) NULL, `DecidedById` INT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `RecusalRequests` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NULL, `TargetMemberId` INT NOT NULL, `RequestedById` INT NOT NULL,
          `Reason` LONGTEXT NULL, `Status` INT NOT NULL DEFAULT 0, `Decision` LONGTEXT NULL,
          `CreatedAt` DATETIME(6) NOT NULL, `DecidedAt` DATETIME(6) NULL, `DecidedById` INT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `OffenseDefinitions` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `Code` VARCHAR(64) NOT NULL DEFAULT '', `Name` VARCHAR(255) NOT NULL DEFAULT '',
          `Article` VARCHAR(64) NOT NULL DEFAULT '', `MinSanction` INT NOT NULL DEFAULT 1,
          `MaxSanction` INT NOT NULL DEFAULT 1, `FineMin` DECIMAL(12,2) NOT NULL DEFAULT 0,
          `FineMax` DECIMAL(12,2) NOT NULL DEFAULT 0, `SuspensionMinDays` INT NOT NULL DEFAULT 0,
          `SuspensionMaxDays` INT NOT NULL DEFAULT 0, `AllowsConfiscation` TINYINT(1) NOT NULL DEFAULT 0,
          `AllowsExpulsion` TINYINT(1) NOT NULL DEFAULT 0, `AllowsUnwelcomeList` TINYINT(1) NOT NULL DEFAULT 0,
          `IsActive` TINYINT(1) NOT NULL DEFAULT 1, `Notes` LONGTEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `UnwelcomeListEntries` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `MemberId` INT NOT NULL, `CaseId` INT NULL, `Reason` LONGTEXT NULL,
          `StartAt` DATETIME(6) NOT NULL, `EndAt` DATETIME(6) NOT NULL,
          `IsActive` TINYINT(1) NOT NULL DEFAULT 1, `RemovedAt` DATETIME(6) NULL,
          `CreatedAt` DATETIME(6) NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialEvents` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `Stage` VARCHAR(64) NOT NULL DEFAULT '',
          `Action` VARCHAR(64) NOT NULL DEFAULT '', `ActorId` INT NULL, `Detail` LONGTEXT NULL,
          `CreatedAt` DATETIME(6) NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS `JudicialParticipants` (
          `Id` INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
          `CaseId` INT NOT NULL, `MemberId` INT NULL, `Role` INT NOT NULL DEFAULT 0,
          `Name` VARCHAR(255) NOT NULL DEFAULT '', `Note` LONGTEXT NULL
        );
        """
    ];
}
