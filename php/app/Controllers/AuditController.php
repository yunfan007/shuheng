<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 审计日志：只读事实记录，不提供修改与单条删除。
 * 清理仅按 `log.retention_months` 成批删除过期记录，清理动作本身也会写入审计。
 */
final class AuditController extends Controller
{
    public function index(): Response
    {
        $this->app->requireOversight();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 50));
        $where = ['1=1'];
        $params = [];
        $category = Support::str($this->app->request->query('category'));
        if ($category !== '') { $where[] = 'a.category = ?'; $params[] = $category; }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') { $where[] = '(a.action LIKE ? OR a.detail LIKE ?)'; array_push($params, "%{$q}%", "%{$q}%"); }
        $whereSql = implode(' AND ', $where);
        $total = Db::count('audit_logs a', $whereSql, $params);
        $rows = Db::all(
            "SELECT a.*, m.display_name AS member FROM audit_logs a LEFT JOIN members m ON m.id = a.member_id
             WHERE {$whereSql} ORDER BY a.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        return $this->paged($rows, $total, $page, $size);
    }

    public function categories(): Response
    {
        $this->app->requireOversight();
        return $this->ok(array_column(Db::all('SELECT DISTINCT category FROM audit_logs WHERE category != ? ORDER BY category', ['']), 'category'));
    }

    public function prune(): Response
    {
        $this->app->requireAdmin();
        $months = (int) Db::val('SELECT value FROM settings WHERE key = ?', ['log.retention_months']);
        if ($months <= 0) $months = 6;
        $cutoff = (new \DateTimeImmutable("-{$months} months", new \DateTimeZone('UTC')))->format(Support::DATE_FORMAT);
        $stmt = Db::pdo()->prepare('SELECT COUNT(*) FROM audit_logs WHERE created_at < ?');
        $stmt->execute([$cutoff]);
        $removed = (int) $stmt->fetchColumn();
        Db::delete('audit_logs', 'created_at < ?', [$cutoff]);
        $this->app->audit('清理过期审计日志', 'audit', "保留 {$months} 个月，删除 {$removed} 条");
        return $this->ok(['removed' => $removed, 'months' => $months]);
    }
}
