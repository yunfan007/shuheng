<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 接单资质。小单直接申请；中单要求入会满两个月且无任何已生效处分；
 * 大单要求满三个月且最近两个月无处分，并缴纳押金。审核与押金确认分离，避免审核人同时收款。
 *
 * 申请与审核通过两个入口都必须重新核对入会年限与处分记录，
 * 防止申请后条件变化（如新受处分）仍被批准。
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
        $this->assertActive($member);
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
        $this->app->audit('申请接单资质', 'member', "{$level}", (int) $member['id']);
        return $this->ok(['id' => $id], 201);
    }

    public function review(string $id): Response
    {
        $actor = $this->app->requireAdmin();
        $qualification = $this->find('qualifications', (int) $id, '资质申请不存在。');
        if ($qualification['status'] !== 'Pending') throw new DomainException('该申请已审核。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $note = Support::str($this->app->request->input('note', ''));
        $deposit = 0.0;
        if ($approve) {
            $applicant = Db::one('SELECT * FROM members WHERE id = ?', [$qualification['member_id']]);
            if (!$applicant) throw new DomainException('申请人不存在。');
            // 申请至审核期间可能新增处分或会龄规则被重新核对，批准前必须再次校验。
            $this->assertEligible($applicant, (string) $qualification['level']);
            if ($qualification['level'] === 'Large') {
                $deposit = Support::float($this->app->request->input('depositAmount', 500), 500);
                if ($deposit <= 0 || $deposit > 10000000) {
                    throw new DomainException('大单押金应为正数且不超过一千万元。');
                }
            }
        }
        Db::update('qualifications', [
            'status' => $approve ? 'Approved' : 'Rejected', 'reviewer_id' => $actor['id'],
            'review_note' => $note, 'reviewed_at' => Support::now(),
            'deposit_amount' => $deposit, 'deposit_status' => $approve && $qualification['level'] === 'Large' ? '未缴' : '',
        ], 'id = ?', [$qualification['id']]);
        $this->app->notify((int) $qualification['member_id'], '接单资质审核结果', $approve ? '已通过' . ($note ? '：' . $note : '') : '已驳回' . ($note ? '：' . $note : ''), 'Qualification', 'qualification', (int) $qualification['id']);
        $this->app->audit('审核接单资质', 'admin', "{$qualification['member_id']}：{$qualification['level']} " . ($approve ? 'Approved' : 'Rejected'), (int) $actor['id']);
        return $this->ok(['ok' => true]);
    }

    public function deposit(string $id): Response
    {
        $actor = $this->app->requireAdmin();
        $qualification = $this->find('qualifications', (int) $id, '资质申请不存在。');
        if ($qualification['status'] !== 'Approved' || $qualification['level'] !== 'Large') throw new DomainException('只有已通过的大单资质需要押金。');
        if ($qualification['deposit_status'] !== '未缴') throw new DomainException($qualification['deposit_status'] === '已缴' ? '押金已确认。' : '该资质当前不处于待缴押金状态。');
        // 审核与押金确认岗位分离：同一管理员不得既批准资质又确认其押金，防止“自审自收”。
        if ((int) $qualification['reviewer_id'] === (int) $actor['id']) {
            throw new DomainException('押金确认须由另一名管理员办理，审核人不得同时确认本人审核的资质押金。');
        }
        Db::update('qualifications', ['deposit_status' => '已缴'], 'id = ?', [$qualification['id']]);
        $this->app->notify((int) $qualification['member_id'], '资质押金已确认', '您的大单接单资质押金已确认到账，现在可以承接大单任务。', 'Qualification', 'qualification', (int) $qualification['id']);
        $this->app->audit('确认资质押金', 'qualification', '会员 ' . $qualification['member_id'], (int) $actor['id']);
        return $this->ok(['ok' => true]);
    }

    public function withdraw(string $id): Response
    {
        $member = $this->app->requireMember();
        $qualification = $this->find('qualifications', (int) $id, '资质申请不存在。');
        if ((int) $qualification['member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能撤回本人的申请。');
        if ($qualification['status'] !== 'Pending') throw new DomainException('只有待审核申请可以撤回。');
        // 保留撤回记录而不是物理删除，便于管理员查看历史申请与审计追溯；会员可重新提交新申请。
        Db::update('qualifications', ['status' => 'Withdrawn', 'reviewed_at' => Support::now(), 'review_note' => '申请人撤回'], 'id = ?', [$qualification['id']]);
        $this->app->audit('撤回资质申请', 'member', (string) $qualification['level'], (int) $member['id']);
        return $this->ok(['ok' => true]);
    }

    private function assertEligible(array $member, string $level): void
    {
        if ($level === 'Small') return;
        $joined = $member['joined_at'] ?: $member['created_at'];
        $months = $level === 'Large' ? 3 : 2;
        $earliest = (new \DateTimeImmutable($joined, new \DateTimeZone('UTC')))->modify("+{$months} months");
        if ($earliest > new \DateTimeImmutable('now', new \DateTimeZone('UTC'))) {
            throw new DomainException($level === 'Large' ? '大单资质须入会满三个月。' : '中单资质须入会满两个月。');
        }
        // 已生效处分以 sanction_type 非空且非 None 为准，结案不会抹除处分；
        // 只有经申诉改判为 None 才视为无处分。时间取作出处分之日，缺省回退立案日。
        $sql = "SELECT COUNT(*) FROM discipline_cases WHERE subject_member_id = ? AND sanction_type NOT IN ('', 'None')";
        $params = [$member['id']];
        if ($level === 'Large') {
            $sql .= " AND COALESCE(NULLIF(decided_at, ''), created_at) >= ?";
            $params[] = Support::beforeMonths(2);
        }
        if ((int) Db::val($sql, $params) > 0) {
            throw new DomainException($level === 'Large'
                ? '最近两个月内有违规记录者不得取得或使用大单资质。'
                : '有违规记录者不得取得或使用中单资质。');
        }
    }
}