<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 接单资质。小单直接申请；中单要求入会满两个月且无未了结处分；
 * 大单要求满三个月且最近两个月无处分，并缴纳押金。审核与押金确认分离，避免审核人同时收款。
 */
final class QualificationsController extends Controller
{
    public function mine(): Response
    {
        $member = $this->app->requireMember();
        $row = Db::one("SELECT * FROM qualifications WHERE member_id = ? AND status != 'Withdrawn' ORDER BY id DESC LIMIT 1", [$member['id']]);
        return $this->ok($row ?: null);
    }

    public function index(): Response
    {
        $this->app->requireAdmin();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $status = Support::str($this->app->request->query('status'));
        $where = '1=1';
        $params = [];
        if ($status !== '') { $where .= ' AND q.status = ?'; $params[] = $status; }
        $total = Db::count('qualifications q', $where, $params);
        $rows = Db::all(
            "SELECT q.*, m.display_name AS member, m.handle FROM qualifications q JOIN members m ON m.id = q.member_id
             WHERE {$where} ORDER BY q.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        return $this->paged($rows, $total, $page, $size);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $level = Support::str($data['level'] ?? 'Small');
        if (!in_array($level, ['Small', 'Medium', 'Large'], true)) throw new DomainException('资质级别无效。');
        $this->assertEligible($member, $level);
        if (Db::exists('qualifications', "member_id = ? AND status = 'Pending'", [$member['id']])) throw new DomainException('已有待审核的资质申请。');
        $current = Db::one("SELECT * FROM qualifications WHERE member_id = ? AND status = 'Approved' ORDER BY id DESC LIMIT 1", [$member['id']]);
        if ($current && $current['level'] === $level) throw new DomainException('您已持有该级别资质。');
        $id = Db::insert('qualifications', [
            'member_id' => $member['id'], 'level' => $level, 'status' => 'Pending', 'deposit_amount' => 0,
            'deposit_status' => '', 'experience' => Support::str($data['experience'] ?? ''),
            'statement' => Support::str($data['statement'] ?? ''), 'reviewer_id' => null, 'review_note' => '',
            'reviewed_at' => '', 'created_at' => Support::now(),
        ]);
        return $this->ok(['id' => $id], 201);
    }

    public function review(string $id): Response
    {
        $this->app->requireAdmin();
        $qualification = $this->find('qualifications', (int) $id, '资质申请不存在。');
        if ($qualification['status'] !== 'Pending') throw new DomainException('该申请已审核。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $note = Support::str($this->app->request->input('note', ''));
        $deposit = $approve && $qualification['level'] === 'Large' ? max(0, Support::float($this->app->request->input('depositAmount', 500), 500)) : 0;
        Db::update('qualifications', [
            'status' => $approve ? 'Approved' : 'Rejected', 'reviewer_id' => $this->app->member['id'],
            'review_note' => $note, 'reviewed_at' => Support::now(),
            'deposit_amount' => $deposit, 'deposit_status' => $approve && $qualification['level'] === 'Large' ? '未缴' : '',
        ], 'id = ?', [$qualification['id']]);
        $this->app->notify((int) $qualification['member_id'], '接单资质审核结果', $approve ? '已通过' . ($note ? '：' . $note : '') : '已驳回' . ($note ? '：' . $note : ''), 'Qualification', 'qualification', (int) $qualification['id']);
        return $this->ok(['ok' => true]);
    }

    public function deposit(string $id): Response
    {
        $this->app->requireAdmin();
        $qualification = $this->find('qualifications', (int) $id, '资质申请不存在。');
        if ($qualification['status'] !== 'Approved' || $qualification['level'] !== 'Large') throw new DomainException('只有已通过的大单资质需要押金。');
        if ($qualification['deposit_status'] === '已缴') throw new DomainException('押金已确认。');
        Db::update('qualifications', ['deposit_status' => '已缴'], 'id = ?', [$qualification['id']]);
        $this->app->audit('确认资质押金', 'qualification', '会员 ' . $qualification['member_id']);
        return $this->ok(['ok' => true]);
    }

    public function withdraw(string $id): Response
    {
        $member = $this->app->requireMember();
        $qualification = $this->find('qualifications', (int) $id, '资质申请不存在。');
        if ((int) $qualification['member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能撤回本人的申请。');
        if ($qualification['status'] !== 'Pending') throw new DomainException('只有待审核申请可以撤回。');
        Db::delete('qualifications', 'id = ?', [$qualification['id']]);
        return $this->ok(['ok' => true]);
    }

    private function assertEligible(array $member, string $level): void
    {
        if ($level === 'Small') return;
        $joined = $member['joined_at'] ?: $member['created_at'];
        $months = $level === 'Large' ? 3 : 2;
        $earliest = (new \DateTimeImmutable($joined, new \DateTimeZone('UTC')))->modify("+{$months} months");
        if ($earliest > new \DateTimeImmutable('now', new \DateTimeZone('UTC'))) {
            throw new DomainException('入会未满 ' . $months . ' 个月，暂不能申请该级别。');
        }
        $since = $level === 'Large'
            ? (new \DateTimeImmutable('-2 months', new \DateTimeZone('UTC')))->format(Support::DATE_FORMAT)
            : '';
        $sql = "SELECT COUNT(*) FROM discipline_cases WHERE subject_member_id = ? AND sanction_type != '' AND status NOT IN ('Dismissed','Closed')";
        $params = [$member['id']];
        if ($since !== '') { $sql .= ' AND created_at >= ?'; $params[] = $since; }
        if ((int) Db::val($sql, $params) > 0) throw new DomainException('存在未了结处分记录，暂不能申请该级别。');
    }
}
