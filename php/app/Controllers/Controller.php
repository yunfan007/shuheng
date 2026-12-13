<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\App;
use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\ForbiddenException;
use Shuheng\Labels;
use Shuheng\NotFoundException;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 控制器基类。只做编排与投影，权限判断统一交给 App/Auth。
 */
abstract class Controller
{
    public function __construct(protected App $app) {}

    protected function ok(mixed $data = ['ok' => true], int $status = 200): Response
    {
        return Response::json($data, $status);
    }

    protected function paged(array $items, int $total, int $page, int $pageSize): Response
    {
        return Response::json(Support::paged($items, $total, $page, $pageSize));
    }

    protected function find(string $table, int $id, string $message = '对象不存在。'): array
    {
        $row = Db::one("SELECT * FROM {$table} WHERE id = ?", [$id]);
        if (!$row) throw new NotFoundException($message);
        return $row;
    }

    protected function orgName(?int $id): ?string
    {
        if (!$id) return null;
        return Db::val('SELECT name FROM org_units WHERE id = ?', [$id]) ?: null;
    }

    protected function memberName(?int $id): ?string
    {
        if (!$id) return null;
        return Db::val('SELECT display_name FROM members WHERE id = ?', [$id]) ?: null;
    }

    protected function roleName(?int $id): ?string
    {
        if (!$id) return null;
        return Db::val('SELECT name FROM roles WHERE id = ?', [$id]) ?: null;
    }

    protected function requireOrg(int $id): array
    {
        return $this->find('org_units', $id, '机关不存在。');
    }

    protected function requireMatter(int $id): array
    {
        return $this->find('matters', $id, '事项不存在。');
    }

    protected function requireArray(mixed $value, string $message = '请求格式不正确。'): array
    {
        if (!is_array($value)) throw new \Shuheng\DomainException($message);
        return $value;
    }

    protected function str(mixed $value, string $default = ''): string
    {
        return Support::str($value, $default);
    }

    protected function int(mixed $value, int $default = 0): int
    {
        return Support::int($value, $default);
    }

    protected function bool(mixed $value): bool
    {
        return Support::bool($value);
    }

    protected function statusLabel(string $status): string
    {
        return Labels::of($status);
    }

    protected function canManageOrFounder(int $memberId, int $orgUnitId): bool
    {
        return Auth::isFounder($memberId) || Auth::canManage($memberId, $orgUnitId);
    }

    protected function assertActive(array $member): void
    {
        if ($member['status'] !== 'Active') throw new ForbiddenException('会员资格未生效，不能办理该业务。');
    }
}
