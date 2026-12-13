<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\ForbiddenException;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 入会申请与审批链。会籍由中央工作委员会办理，目标机关只对机构成员有意义；
 * 普通会员和护航人员永远不因审批而落入机关。
 */
final class ApplicationsController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        $isAdmin = Auth::isAdmin((int) $member['id']) || Auth::isFounder((int) $member['id']);
        $scope = Support::str($this->app->request->query('scope'), $isAdmin ? 'inbox' : 'mine');
        if (!in_array($scope, ['mine', 'inbox', 'all'], true)) $scope = $isAdmin ? 'inbox' : 'mine';
        if ($scope === 'all' && !$isAdmin) throw new ForbiddenException('只有管理员可以查看全部申请。');
        if ($scope === 'inbox' && !$isAdmin) $scope = 'mine';
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $where = ['1=1'];
        $params = [];
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'a.status = ?'; $params[] = $status; }
        if ($scope === 'mine') {
            $where[] = 'a.applicant_member_id = ?';
            $params[] = $member['id'];
        } elseif ($scope === 'inbox') {
            if (Auth::isFounder((int) $member['id'])) {
                $where[] = "a.status = 'Pending'";
            } else {
                $managed = Auth::managedOrgUnitIds((int) $member['id']);
                if (!$managed) return $this->paged([], 0, $page, $size);
                $in = implode(',', array_fill(0, count($managed), '?'));
                $where[] = "a.status = 'Pending' AND EXISTS (SELECT 1 FROM approval_steps s WHERE s.application_id = a.id AND s.decision = 'Pending' AND s.org_unit_id IN ({$in}))";
                array_push($params, ...$managed);
            }
        }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('membership_applications a', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT a.*, m.display_name AS applicant, m.handle, o.name AS target_org_unit,
                    (SELECT COUNT(*) FROM approval_steps s WHERE s.application_id = a.id) AS steps,
                    (SELECT COUNT(*) FROM approval_steps s WHERE s.application_id = a.id AND s.decision = 'Pending') AS pending_steps
             FROM membership_applications a JOIN members m ON m.id = a.applicant_member_id
             LEFT JOIN org_units o ON o.id = a.target_org_unit_id
             WHERE {$sqlWhere} ORDER BY a.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['category_label'] = Labels::of($row['category']);
            $row['status_label'] = Labels::of($row['status']);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $application = $this->find('membership_applications', (int) $id, '入会申请不存在。');
        $isAdmin = Auth::isAdmin((int) $member['id']) || Auth::isFounder((int) $member['id']);
        if (!$isAdmin && (int) $application['applicant_member_id'] !== (int) $member['id']) {
            throw new ForbiddenException('只能查看本人的入会申请。');
        }
        $applicant = $this->find('members', (int) $application['applicant_member_id'], '申请人不存。');
        $target = $application['target_org_unit_id'] ? Db::one('SELECT id, name FROM org_units WHERE id = ?', [$application['target_org_unit_id']]) : null;
        $steps = Db::all(
            'SELECT s.*, o.name AS org_unit, m.display_name AS decided_by
             FROM approval_steps s LEFT JOIN org_units o ON o.id = s.org_unit_id LEFT JOIN members m ON m.id = s.decided_by_member_id
             WHERE s.application_id = ? ORDER BY s."order", s.id',
            [$application['id']]
        );
        $myStep = null;
        if (Auth::isFounder((int) $member['id'])) {
            foreach ($steps as $step) if ($step['decision'] === 'Pending') { $myStep = $step; break; }
        } else {
            $managed = Auth::managedOrgUnitIds((int) $member['id']);
            foreach ($steps as $step) {
                if ($step['decision'] === 'Pending' && in_array((int) $step['org_unit_id'], $managed, true)) { $myStep = $step; break; }
            }
        }
        $application['applicant'] = $applicant;
        $application['targetOrgUnit'] = $target;
        $application['steps'] = $steps;
        $application['categoryLabel'] = Labels::of($application['category']);
        $application['statusLabel'] = Labels::of($application['status']);
        $application['canDecide'] = $application['status'] === 'Pending' && $myStep !== null;
        $application['myStepId'] = $myStep['id'] ?? null;
        return $this->ok($application);
    }

    public function decide(string $id): Response
    {
        $member = $this->app->requireMember();
        $application = $this->find('membership_applications', (int) $id, '入会申请不存在。');
        if ($application['status'] !== 'Pending') throw new DomainException('该申请已结束，不能再审批。');
        $step = $this->find('approval_steps', (int) $this->app->request->input('stepId', 0), '审批环节不存在。');
        if ((int) $step['application_id'] !== (int) $application['id'] || $step['decision'] !== 'Pending') {
            throw new DomainException('该审批环节已处理或不属于此申请。');
        }
        if (!Auth::isFounder((int) $member['id']) && !Auth::canManage((int) $member['id'], (int) $step['org_unit_id'])) {
            throw new ForbiddenException('该环节不属于您的管辖范围。');
        }
        $approve = Support::bool($this->app->request->input('approve', false));
        $remark = Support::str($this->app->request->input('remark'));
        $now = Support::now();
        Db::begin();
        try {
            Db::update('approval_steps', [
                'decision' => $approve ? 'Approved' : 'Rejected', 'decided_by_member_id' => $member['id'],
                'remark' => $remark, 'decided_at' => $now,
            ], 'id = ?', [$step['id']]);
            if (!$approve) {
                Db::update('membership_applications', [
                    'status' => 'Rejected', 'decision_note' => $remark, 'decided_at' => $now,
                ], 'id = ?', [$application['id']]);
                Db::update('members', ['status' => 'Deleted', 'deleted_at' => $now], 'id = ?', [$application['applicant_member_id']]);
                $this->app->notify((int) $application['applicant_member_id'], '入会申请未获通过', $remark ?: '申请未获通过。', 'Approval', 'membership_application', (int) $application['id']);
            } else {
                $next = Db::one("SELECT * FROM approval_steps WHERE application_id = ? AND decision = 'Pending' ORDER BY \"order\", id LIMIT 1", [$application['id']]);
                if ($next) {
                    $this->app->notify((int) $application['applicant_member_id'], '入会申请已进入下一环节', '您的申请已通过当前环节，正在继续审批。', 'Approval', 'membership_application', (int) $application['id']);
                } else {
                    Db::update('membership_applications', [
                        'status' => 'Approved', 'decision_note' => $remark, 'decided_at' => $now,
                    ], 'id = ?', [$application['id']]);
                    Db::update('members', ['status' => 'Active', 'joined_at' => $now], 'id = ?', [$application['applicant_member_id']]);
                    if ($application['category'] === 'Institutional' && $application['target_org_unit_id']) {
                        Db::update('members', ['org_unit_id' => (int) $application['target_org_unit_id']], 'id = ?', [$application['applicant_member_id']]);
                        $role = Db::one("SELECT * FROM roles WHERE code = 'MEMBER'");
                        if ($role) {
                            Db::insert('appointments', [
                                'member_id' => $application['applicant_member_id'], 'role_id' => $role['id'],
                                'org_unit_id' => (int) $application['target_org_unit_id'], 'appointed_by_member_id' => $member['id'],
                                'start_at' => $now, 'end_at' => null, 'term_no' => 1, 'revoked_at' => null,
                                'note' => '入会审批通过', 'created_at' => $now,
                            ]);
                        }
                    }
                    $this->app->notify((int) $application['applicant_member_id'], '入会申请已通过', '欢迎加入。您现在可以使用会内业务功能。', 'Approval', 'membership_application', (int) $application['id']);
                }
            }
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->audit($approve ? '批准入会申请' : '驳回入会申请', 'application', "申请 #{$application['id']}；意见：{$remark}");
        return $this->ok(['ok' => true, 'status' => $approve ? 'Approved' : 'Rejected']);
    }

    public function cancel(string $id): Response
    {
        $member = $this->app->requireMember();
        $application = $this->find('membership_applications', (int) $id, '入会申请不存在。');
        if ((int) $application['applicant_member_id'] !== (int) $member['id']) throw new ForbiddenException('只能撤回本人的申请。');
        if ($application['status'] !== 'Pending') throw new DomainException('只有审批中的申请可以撤回。');
        $now = Support::now();
        Db::update('membership_applications', ['status' => 'Cancelled', 'decided_at' => $now], 'id = ?', [$application['id']]);
        Db::update('members', ['status' => 'Deleted', 'deleted_at' => $now], 'id = ?', [$application['applicant_member_id']]);
        $this->app->audit('撤回入会申请', 'application', "申请 #{$application['id']}");
        return $this->ok(['ok' => true]);
    }
}
