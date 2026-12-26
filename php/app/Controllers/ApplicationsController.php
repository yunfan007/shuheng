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
        $applicantRow = $this->find('members', (int) $application['applicant_member_id'], '申请人不存在。');
        // 仅返回申请人的必要联系信息，绝不把口令散列、TOTP 密钥等敏感字段带出接口。
        $applicant = [
            'id' => (int) $applicantRow['id'],
            'handle' => $applicantRow['handle'],
            'nickname' => $applicantRow['nickname'],
            'display_name' => $applicantRow['display_name'],
            'email' => $applicantRow['email'],
            'contact' => $applicantRow['contact'],
            'status' => $applicantRow['status'],
            'category' => $applicantRow['category'],
            'org_unit_id' => $applicantRow['org_unit_id'],
            'joined_at' => $applicantRow['joined_at'],
        ];
        $target = $application['target_org_unit_id'] ? Db::one('SELECT id, name FROM org_units WHERE id = ?', [$application['target_org_unit_id']]) : null;
        $steps = Db::all(
            'SELECT s.*, o.name AS org_unit, m.display_name AS decided_by
             FROM approval_steps s LEFT JOIN org_units o ON o.id = s.org_unit_id LEFT JOIN members m ON m.id = s.decided_by_member_id
             WHERE s.application_id = ? ORDER BY s."order", s.id',
            [$application['id']]
        );
        $myStep = null;
        // 只能处理当前最前一序；若最前一序不在本人管辖范围，不得越过它直接批后一序。
        $firstPending = Db::one(
            "SELECT * FROM approval_steps WHERE application_id = ? AND decision = 'Pending' ORDER BY \"order\", id LIMIT 1",
            [$application['id']]
        );
        if ($firstPending) {
            if (Auth::isFounder((int) $member['id'])) {
                $myStep = $firstPending;
            } elseif (in_array((int) $firstPending['org_unit_id'], Auth::managedOrgUnitIds((int) $member['id']), true)) {
                $myStep = $firstPending;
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
        // 逐级审批：前面的任一环节尚未通过时，后面的环节不得越级批准或驳回。
        $blocked = (int) Db::val(
            "SELECT COUNT(*) FROM approval_steps WHERE application_id = ? AND \"order\" < ? AND decision != 'Approved'",
            [$application['id'], (int) $step['order']]
        );
        if ($blocked > 0) throw new DomainException('前一序尚未通过，不得越级审批。');
        $applicantStatus = (string) Db::val('SELECT status FROM members WHERE id = ?', [$application['applicant_member_id']]);
        if ($applicantStatus !== 'Pending') throw new DomainException('申请人已不处于待审批状态，不能继续审批。');
        if (!Auth::isFounder((int) $member['id']) && !Auth::canManage((int) $member['id'], (int) $step['org_unit_id'])) {
            throw new ForbiddenException('该环节不属于您的管辖范围。');
        }
        $approve = Support::bool($this->app->request->input('approve', false));
        $remark = Support::str($this->app->request->input('remark'));
        $remaining = (int) Db::val(
            "SELECT COUNT(*) FROM approval_steps WHERE application_id = ? AND decision = 'Pending' AND id != ?",
            [$application['id'], $step['id']]
        );
        $approvedOrgId = null;
        if ($approve && $remaining === 0 && $application['category'] === 'Institutional') {
            // 最终批准时再次核验意向机关：审批期间机关可能已停用或被改为不可经入会直接进入的机构。
            $targetId = (int) ($application['target_org_unit_id'] ?? 0);
            $target = $targetId > 0 ? Db::one('SELECT * FROM org_units WHERE id = ? AND is_active = 1', [$targetId]) : null;
            if (!$target || !\Shuheng\OrgRules::acceptsMembership($target)) {
                throw new DomainException('意向机关不存在、已停用，或属于大会、常委会、审计席、中央工作局等不可由入会直接进入的机构。');
            }
            $approvedOrgId = $targetId;
        }
        $now = Support::now();
        Db::begin();
        try {
            $changed = Db::update('approval_steps', [
                'decision' => $approve ? 'Approved' : 'Rejected', 'decided_by_member_id' => $member['id'],
                'remark' => $remark, 'decided_at' => $now,
            ], "id = ? AND decision = 'Pending'", [$step['id']]);
            if ($changed !== 1) throw new DomainException('该审批环节已被他人处理，请刷新后重试。');
            if (!$approve) {
                Db::update('membership_applications', [
                    'status' => 'Rejected', 'decision_note' => $remark, 'decided_at' => $now,
                ], 'id = ?', [$application['id']]);
                // 驳回只终止申请，不注销申请人账号：申请人仍可登录查看驳回理由与状态，
                // 但待审批账号继续受访问边界限制，不能读取会内资料。
                $this->app->notify((int) $application['applicant_member_id'], '入会申请未获通过', $remark ?: '申请未获通过。', 'Approval', 'membership_application', (int) $application['id']);
            } else {
                $next = $remaining > 0 ? Db::one(
                        "SELECT * FROM approval_steps WHERE application_id = ? AND decision = 'Pending' AND id != ? ORDER BY \"order\", id LIMIT 1",
                        [$application['id'], $step['id']]
                    ) : null;
                if ($next) {
                    // 通知下一环节的管辖机关管理员前往审批，而不是只告知申请人。
                    $this->app->notifyOrgAdmins(
                        (int) $next['org_unit_id'],
                        '新的入会申请待审批',
                        '有一份入会申请已通过当前环节，请予审批。',
                        'Approval',
                        'membership_application',
                        (int) $application['id']
                    );
                    $this->app->notify((int) $application['applicant_member_id'], '入会申请已进入下一环节', '您的申请已通过当前环节，正在继续审批。', 'Approval', 'membership_application', (int) $application['id']);
                } else {
                    Db::update('membership_applications', [
                        'status' => 'Approved', 'decision_note' => $remark, 'decided_at' => $now,
                    ], 'id = ?', [$application['id']]);
                    // 最终通过时以申请类别为准同步会员类别、机关归属与入会时间；普通会员和护航人员不落任何机关。
                    Db::update('members', [
                        'status' => 'Active',
                        'category' => $application['category'],
                        'joined_at' => $now,
                        'org_unit_id' => $approvedOrgId,
                    ], 'id = ?', [$application['applicant_member_id']]);
                    if ($approvedOrgId !== null) {
                        $role = Db::one("SELECT * FROM roles WHERE code = 'MEMBER'");
                        if ($role) {
                            Db::insert('appointments', [
                                'member_id' => $application['applicant_member_id'], 'role_id' => $role['id'],
                                'org_unit_id' => $approvedOrgId, 'appointed_by_member_id' => $member['id'],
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
        // 撤回申请只取消本次申请，保留待审账号供申请人登录查看记录，避免误删账号导致无法再次联系。
        $this->app->audit('撤回入会申请', 'application', "申请 #{$application['id']}");
        return $this->ok(['ok' => true]);
    }
}
