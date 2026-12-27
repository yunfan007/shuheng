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
    /** schema.sql + judicial + wallet.sql + charter.sql 已完成后的数据库版本。 */
    private const SCHEMA_VERSION = 2;
    private static ?PDO $pdo = null;
    /** 手动 BEGIN IMMEDIATE 开启的事务标记；PDO::inTransaction() 不识别手动 BEGIN。 */
    private static bool $transactionActive = false;

    public static function pdo(): PDO
    {
        if (self::$pdo instanceof PDO) return self::$pdo;

        $configuredPath = getenv('SHUHENG_DB');
        $path = is_string($configuredPath) && trim($configuredPath) !== ''
            ? $configuredPath : SHUHENG_ROOT . '/storage/shuheng.db';
        $memory = $path === ':memory:' || str_starts_with(strtolower($path), 'file::memory:');
        if (!$memory) {
            $dir = dirname($path);
            if (!is_dir($dir) && !mkdir($dir, 0775, true) && !is_dir($dir)) {
                throw new \RuntimeException("无法创建数据库目录：{$dir}");
            }
        }

        $fresh = !$memory && !is_file($path);
        $pdo = null;
        $lock = null;
        try {
            $pdo = new PDO('sqlite:' . $path, null, null, [
                PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
                PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC,
                PDO::ATTR_EMULATE_PREPARES => false,
            ]);
            $pdo->exec('PRAGMA foreign_keys = ON');
            $pdo->exec('PRAGMA busy_timeout = 5000');

            // 已完成迁移的请求只读版本号后直接复用连接，绝不重复执行 wallet.sql 的
            // INSERT/CREATE INDEX，也就不会在业务写入期间额外争抢 SQLite 升级锁。
            $version = (int) $pdo->query('PRAGMA user_version')->fetchColumn();
            if ($version >= self::SCHEMA_VERSION) {
                self::$transactionActive = false;
                self::$pdo = $pdo;
                return $pdo;
            }

            // :memory: 数据库只属于当前进程，不能也不应在工作目录创建 .init.lock。
            // 文件数据库则必须跨进程串行化首次迁移；拿到锁后再次检查版本，避免等待者重复写入。
            if (!$memory) {
                $lock = @fopen($path . '.init.lock', 'c');
                if ($lock === false || !flock($lock, LOCK_EX)) {
                    if (is_resource($lock)) fclose($lock);
                    $lock = null;
                    throw new \RuntimeException('无法锁定数据库初始化文件。');
                }
                $version = (int) $pdo->query('PRAGMA user_version')->fetchColumn();
                if ($version >= self::SCHEMA_VERSION) {
                    self::$transactionActive = false;
                    self::$pdo = $pdo;
                    return $pdo;
                }
                $pdo->exec('PRAGMA journal_mode = WAL');
            }

            $schema = file_get_contents(SHUHENG_ROOT . '/database/schema.sql');
            if ($schema === false) throw new \RuntimeException('数据库结构文件缺失。');
            require_once SHUHENG_ROOT . '/database/judicial_seed.php';

            // schema、种子和追加模块必须作为一个原子初始化单元；失败时新库文件也一并清理，
            // 下一个进程可以从真正的空状态重试，而不是误判为已初始化。
            $pdo->beginTransaction();
            try {
                $pdo->exec($schema);
                $count = (int) $pdo->query('SELECT COUNT(*) FROM members')->fetchColumn();
                if ($count === 0) {
                    require_once SHUHENG_ROOT . '/database/seed.php';
                    seed_database($pdo);
                    seed_judicial($pdo);
                } else {
                    // 已有数据的库只需幂等补齐司法职务与罪名目录，不覆盖管理员后续修改。
                    seed_judicial($pdo);
                }
                foreach (['wallet', 'charter'] as $module) {
                    $sql = file_get_contents(SHUHENG_ROOT . '/database/' . $module . '.sql');
                    if ($sql === false) throw new \RuntimeException("缺少 {$module} 数据库结构文件。");
                    $pdo->exec($sql);
                }
                // 版本标记必须最后写入；只有所有结构、种子和追加表都成功后，后续请求才走快路径。
                $pdo->exec('PRAGMA user_version = ' . self::SCHEMA_VERSION);
                $pdo->commit();
            } catch (\Throwable $e) {
                if ($pdo->inTransaction()) $pdo->rollBack();
                throw $e;
            }

            if ($fresh) @chmod($path, 0660);
            self::$transactionActive = false;
            self::$pdo = $pdo;
            return $pdo;
        } catch (\Throwable $e) {
            self::$transactionActive = false;
            self::$pdo = null;
            // 仅删除本次创建的数据库；已有运营库即使迁移失败也必须保留原文件供修复。
            if ($fresh) {
                @unlink($path);
                @unlink($path . '-wal');
                @unlink($path . '-shm');
            }
            throw $e;
        } finally {
            if (is_resource($lock)) {
                flock($lock, LOCK_UN);
                fclose($lock);
            }
        }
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

    /** 当前连接是否处于事务中（兼容 PDO 原生事务与手动 BEGIN IMMEDIATE）。 */
    public static function inTransaction(): bool
    {
        return self::$transactionActive || (self::$pdo instanceof PDO && self::$pdo->inTransaction());
    }

    /** 由最外层负责提交；内层异常交给调用方统一回滚，不能提前提交已占用的卡或票据。 */
    public static function transaction(callable $operation): mixed
    {
        if (self::inTransaction()) return $operation();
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
        if (self::inTransaction()) return;
        // 所有调用方都在事务中进行写入。BEGIN（DEFERRED）会先拿共享读锁，
        // 随后升级写锁时可能在两个并发请求互相持有读锁的情况下立即 SQLITE_BUSY；
        // BEGIN IMMEDIATE 让 busy_timeout 在事务入口等待唯一写锁，避免 [200,500] 竞态。
        self::pdo()->exec('BEGIN IMMEDIATE');
        self::$transactionActive = true;
    }

    public static function commit(): void
    {
        if (self::$transactionActive) {
            try {
                self::pdo()->exec('COMMIT');
                self::$transactionActive = false;
            } catch (\Throwable $e) {
                // 提交失败时回滚并清除手动事务标记，避免残留未结束事务污染后续请求。
                self::rollback();
                throw $e;
            }
            return;
        }
        if (self::$pdo instanceof PDO && self::$pdo->inTransaction()) self::$pdo->commit();
    }

    public static function rollback(): void
    {
        if (self::$transactionActive) {
            self::$transactionActive = false;
            try {
                self::pdo()->exec('ROLLBACK');
            } catch (\Throwable) {
                // 连接已经自动回滚或事务尚未真正建立时忽略，保持请求异常原样向上抛出。
            }
            return;
        }
        if (self::$pdo instanceof PDO && self::$pdo->inTransaction()) self::$pdo->rollBack();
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
