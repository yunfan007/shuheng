<?php
declare(strict_types=1);

namespace Shuheng;

use PDO;
use PDOStatement;

/**
 * SQLite 数据访问层。默认数据库为 storage/shuheng.db，可用 SHUHENG_DB 覆盖。
 * 首次连接自动建表并写入基础种子；已有会员时不再写种子，避免覆盖真实数据。
 */
final class Db
{
    private static ?PDO $pdo = null;

    public static function pdo(): PDO
    {
        if (self::$pdo instanceof PDO) return self::$pdo;

        $path = getenv('SHUHENG_DB') ?: SHUHENG_ROOT . '/storage/shuheng.db';
        $dir = dirname($path);
        if (!is_dir($dir)) mkdir($dir, 0775, true);
        $fresh = !file_exists($path);

        self::$pdo = new PDO('sqlite:' . $path, null, null, [
            PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
            PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC,
            PDO::ATTR_EMULATE_PREPARES => false,
        ]);
        self::$pdo->exec('PRAGMA foreign_keys = ON');
        self::$pdo->exec('PRAGMA busy_timeout = 5000');
        self::$pdo->exec('PRAGMA journal_mode = WAL');

        $schema = file_get_contents(SHUHENG_ROOT . '/database/schema.sql');
        if ($schema === false) throw new \RuntimeException('数据库结构文件缺失。');
        self::$pdo->exec($schema);

        $count = (int) self::val('SELECT COUNT(*) FROM members');
        require_once SHUHENG_ROOT . '/database/judicial_seed.php';
        if ($count === 0) {
            // 首次初始化会把数百条种子数据逐条写入 SQLite。若不包事务，每次 INSERT 都会单独提交并落盘，
            // 在部分环境下会超过脚本最大执行时间，留下只写入一半的数据库。整段放入同一事务后既更快，
            // 也保证失败时完整回滚，下一次请求可以从空库重新初始化。
            self::$pdo->beginTransaction();
            try {
                require_once SHUHENG_ROOT . '/database/seed.php';
                seed_database(self::$pdo);
                seed_judicial(self::$pdo);
                self::$pdo->commit();
            } catch (\Throwable $e) {
                if (self::$pdo->inTransaction()) self::$pdo->rollBack();
                throw $e;
            }
        } else {
            // 已有数据的库只需幂等补齐司法职务与罪名目录，不覆盖管理员后续修改。
            seed_judicial(self::$pdo);
        }
        foreach (['wallet', 'charter'] as $module) {
            $sql = file_get_contents(SHUHENG_ROOT . '/database/' . $module . '.sql');
            if ($sql === false) throw new \RuntimeException("缺少 {$module} 数据库结构文件。");
            self::$pdo->exec($sql);
        }

        if ($fresh) @chmod($path, 0660);
        return self::$pdo;
    }

    public static function run(string $sql, array $params = []): PDOStatement
    {
        $stmt = self::pdo()->prepare($sql);
        $stmt->execute($params);
        return $stmt;
    }

    public static function all(string $sql, array $params = []): array
    {
        return self::run($sql, $params)->fetchAll();
    }

    public static function one(string $sql, array $params = []): ?array
    {
        $row = self::run($sql, $params)->fetch();
        return $row === false ? null : $row;
    }

    public static function val(string $sql, array $params = []): mixed
    {
        $value = self::run($sql, $params)->fetchColumn();
        return $value === false ? null : $value;
    }

    public static function count(string $table, string $where = '1=1', array $params = []): int
    {
        return (int) self::val("SELECT COUNT(*) FROM {$table} WHERE {$where}", $params);
    }

    public static function insert(string $table, array $data): int
    {
        $columns = array_map([self::class, 'column'], array_keys($data));
        $sql = 'INSERT INTO ' . $table . ' (' . implode(',', $columns) . ') VALUES ('
            . implode(',', array_fill(0, count($columns), '?')) . ')';
        self::run($sql, array_values($data));
        return (int) self::pdo()->lastInsertId();
    }

    public static function update(string $table, array $data, string $where, array $whereParams = []): int
    {
        if (!$data) return 0;
        $set = implode(',', array_map(fn ($key) => self::column($key) . '=?', array_keys($data)));
        return self::run("UPDATE {$table} SET {$set} WHERE {$where}", array_merge(array_values($data), $whereParams))->rowCount();
    }

    private static function column(string $name): string
    {
        return in_array(strtolower($name), ['order', 'key', 'value', 'action', 'type', 'text', 'group'], true)
            ? '"' . $name . '"' : $name;
    }

    public static function delete(string $table, string $where, array $params = []): int
    {
        return self::run("DELETE FROM {$table} WHERE {$where}", $params)->rowCount();
    }

    public static function exists(string $table, string $where, array $params = []): bool
    {
        return self::count($table, $where, $params) > 0;
    }

    public static function existsSql(string $sql, array $params = []): bool
    {
        return self::val($sql, $params) !== null;
    }

    /** 由最外层负责提交；内层异常交给调用方统一回滚，不能提前提交已占用的卡或票据。 */
    public static function transaction(callable $operation): mixed
    {
        if (self::pdo()->inTransaction()) return $operation();
        self::begin();
        try {
            $result = $operation();
            self::commit();
            return $result;
        } catch (\Throwable $e) {
            self::rollback();
            throw $e;
        }
    }

    public static function begin(): void
    {
        if (!self::pdo()->inTransaction()) self::pdo()->beginTransaction();
    }

    public static function commit(): void
    {
        if (self::pdo()->inTransaction()) self::pdo()->commit();
    }

    public static function rollback(): void
    {
        if (self::pdo()->inTransaction()) self::pdo()->rollBack();
    }
}

/**
 * 编号序列。scope 形如 MB-2026-；并发下用事务保证不重号。
 */
final class Sequence
{
    /**
     * 取出指定前缀与年度的下一个整数序号；并发下由单条 UPSERT 原子递增。
     */
    public static function nextNumber(string $prefix, int $year): int
    {
        $scope = strtoupper($prefix) . '-' . $year . '-';
        // 单条语句完成取号，不提交调用方的事务。回滚业务时，序号也一起回滚。
        return (int) Db::val('INSERT INTO sequences(scope, value) VALUES (?, 1)
            ON CONFLICT(scope) DO UPDATE SET value = value + 1 RETURNING value', [$scope]);
    }

    public static function next(string $prefix, int $year): string
    {
        return Support::code($prefix, $year, self::nextNumber($prefix, $year));
    }

    public static function ensureAtLeast(string $prefix, int $year, int $value): void
    {
        $scope = strtoupper($prefix) . '-' . $year . '-';
        Db::run('INSERT INTO sequences(scope, value) VALUES (?, ?)
            ON CONFLICT(scope) DO UPDATE SET value = MAX(value, excluded.value)', [$scope, $value]);
    }
}
