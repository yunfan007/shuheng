<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 工单。会员提交，机关受理、办理、答复、关闭；终态不可倒回。
 * 逾期工单在读取时标记 Expired，避免依赖前端时钟。
 */
final class TicketsController extends Controller
{
    private const CLOSED = ['Closed', 'Expired', 'Rejected', 'Withdrawn'];

    public function index(): Response
    {
        $member = $this->app->requireMember();
        $this->expireOverdue();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'mine');
        if (!in_array($scope, ['mine', 'inbox', 'all'], true)) $scope = 'mine';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'mine') {
            $where[] = 't.submitter_id = ?'; $params[] = $member['id'];
        } elseif ($scope === 'inbox') {
            $managed = Auth::managedOrgUnitIds((int) $member['id']);
            if (!$managed) return $this->paged([], 0, $page, $size);
            $in = implode(',', array_fill(0, count($managed), '?'));
            $where[] = "(t.receiver_org_unit_id IN ({$in}) OR t.handler_id = ?)";
            array_push($params, ...$managed);
            $params[] = $member['id'];
        } elseif ($scope === 'all') {
            if (!Auth::isAdmin((int) $member['id'])) throw new \Shuheng\ForbiddenException('只有管理员可以查看全部工单。');
        }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('tickets t', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT t.*, o.name AS receiver, s.display_name AS submitter, h.display_name AS handler
             FROM tickets t LEFT JOIN org_units o ON o.id = t.receiver_org_unit_id
             LEFT JOIN members s ON s.id = t.submitter_id LEFT JOIN members h ON h.id = t.handler_id
             WHERE {$sqlWhere} ORDER BY t.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) $row['status_label'] = Labels::of($row['status']);
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->expireOverdue();
        $ticket = $this->find('tickets', (int) $id, '工单不存在。');
        // 工单正文可能含个人联系方式与办理材料，仅提交人、承办人、承办机关管理员与平台管理员可查看。
        $canView = (int) $ticket['submitter_id'] === (int) $member['id']
            || (int) $ticket['handler_id'] === (int) $member['id']
            || Auth::isAdmin((int) $member['id'])
            || Auth::canManage((int) $member['id'], (int) $ticket['receiver_org_unit_id']);
        if (!$canView) throw new \Shuheng\ForbiddenException('您无权查看该工单。');
        $ticket['receiver'] = $this->orgName((int) $ticket['receiver_org_unit_id']);
        $ticket['submitter'] = $this->memberName((int) $ticket['submitter_id']);
        $ticket['handler'] = $this->memberName((int) $ticket['handler_id']);
        $ticket['status_label'] = Labels::of($ticket['status']);
        $updates = Db::all(
            'SELECT u.*, m.display_name AS by_name FROM ticket_updates u LEFT JOIN members m ON m.id = u.member_id WHERE u.ticket_id = ? ORDER BY u.id',
            [$ticket['id']]
        );
        foreach ($updates as &$update) $update['by'] = $update['by_name'];
        $ticket['updates'] = $updates;
        $canHandle = Auth::isFounder((int) $member['id']) || Auth::canManage((int) $member['id'], (int) $ticket['receiver_org_unit_id']) || (int) $ticket['handler_id'] === (int) $member['id'];
        $ticket['can_handle'] = $canHandle;
        $ticket['can_withdraw'] = (int) $ticket['submitter_id'] === (int) $member['id'] && in_array($ticket['status'], ['Submitted', 'Accepted'], true);
        return $this->ok($ticket);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        $description = Support::str($data['description'] ?? '');
        if ($title === '') throw new DomainException('工单标题不可为空。');
        $orgId = Support::int($data['receiverOrgUnitId'] ?? 0);
        $org = $this->requireOrg($orgId);
        if (!$org['is_active']) throw new DomainException('受理机关已停用。');
        // 大会、常委会与审计席非常设办事机关，不受理工单；与 ASP.NET 版一致。
        if (\Shuheng\OrgRules::isGovernanceBody((string) $org['type'])) {
            throw new DomainException('大会、常委会与审计席不受理工单；请选择工作局、工委会或秘书处。');
        }
        $priority = Support::str($data['priority'] ?? 'Normal');
        if (!in_array($priority, ['Low', 'Normal', 'High', 'Urgent'], true)) throw new DomainException('工单优先级无效。');
        $configured = (int) Db::val('SELECT value FROM settings WHERE key = ?', ['ticket.timeout_days']);
        $fallbackDays = $configured >= 1 && $configured <= 90 ? $configured : 7;
        $requestedDays = Support::int($data['timeoutDays'] ?? 0, 0);
        $days = $requestedDays >= 1 && $requestedDays <= 90 ? $requestedDays : $fallbackDays;
        $now = Support::now();
        $code = Sequence::next('T', (int) date('Y'));
        $id = Db::insert('tickets', [
            'code' => $code, 'title' => $title, 'description' => $description,
            'submitter_id' => $member['id'], 'receiver_org_unit_id' => $orgId, 'status' => 'Submitted',
            'priority' => $priority, 'handler_id' => null, 'resolution' => '',
            'deadline' => Support::afterDays($days), 'updated_at' => $now, 'closed_at' => null, 'created_at' => $now,
        ]);
        Db::insert('ticket_updates', [
            'ticket_id' => $id, 'member_id' => $member['id'], 'action' => '提交', 'from_status' => '', 'to_status' => 'Submitted',
            'remark' => $description, 'created_at' => $now,
        ]);
        $this->app->notifyOrgAdmins($orgId, '新工单：' . $title, $description ?: $title, 'Ticket', 'ticket', $id);
        $this->app->audit('提交工单', 'ticket', $title);
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function update(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $ticket = $this->find('tickets', (int) $id, '工单不存在。');
        if (in_array($ticket['status'], self::CLOSED, true)) throw new DomainException('工单已结束，不能继续办理。');
        $canHandle = Auth::isFounder((int) $member['id']) || Auth::canManage((int) $member['id'], (int) $ticket['receiver_org_unit_id']) || (int) $ticket['handler_id'] === (int) $member['id'];
        if (!$canHandle) throw new \Shuheng\ForbiddenException('您不是该工单的承办人。');
        $status = Support::str($this->app->request->input('status'));
        $action = Support::str($this->app->request->input('action'), '办理');
        $remark = Support::str($this->app->request->input('remark'));
        $allowed = [
            'Submitted' => ['Accepted', 'Rejected'],
            'Accepted' => ['Processing', 'Rejected'],
            'Processing' => ['Resolved'],
            'Resolved' => ['Closed'],
        ];
        if (!in_array($status, $allowed[$ticket['status']] ?? [], true)) {
            throw new DomainException("不允许从「{$ticket['status']}」转为「{$status}」。");
        }
        $now = Support::now();
        $data = ['status' => $status, 'updated_at' => $now];
        if ($status === 'Accepted' && !$ticket['handler_id']) $data['handler_id'] = $member['id'];
        if ($status === 'Rejected' || $status === 'Closed' || $status === 'Resolved') $data['closed_at'] = $status === 'Resolved' ? null : $now;
        if ($remark !== '') $data['resolution'] = $remark;
        Db::update('tickets', $data, 'id = ?', [$ticket['id']]);
        Db::insert('ticket_updates', [
            'ticket_id' => $ticket['id'], 'member_id' => $member['id'], 'action' => $action,
            'from_status' => $ticket['status'], 'to_status' => $status, 'remark' => $remark, 'created_at' => $now,
        ]);
        $this->app->notify((int) $ticket['submitter_id'], '工单进展：' . $ticket['title'], $action . ' → ' . Labels::of($status) . ($remark !== '' ? '；' . $remark : ''), 'Ticket', 'ticket', (int) $ticket['id']);
        $this->app->audit('办理工单', 'ticket', "{$ticket['code']}：{$action} → {$status}");
        return $this->ok(['ok' => true]);
    }

    public function close(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $ticket = $this->find('tickets', (int) $id, '工单不存在。');
        if (in_array($ticket['status'], ['Closed', 'Expired', 'Rejected', 'Withdrawn'], true)) throw new DomainException('工单已结束。');
        $canHandle = Auth::isFounder((int) $member['id']) || Auth::canManage((int) $member['id'], (int) $ticket['receiver_org_unit_id']);
        if (!$canHandle) throw new \Shuheng\ForbiddenException('只有承办机关可以关闭工单。');
        $remark = Support::str($this->app->request->input('remark'));
        $now = Support::now();
        Db::update('tickets', ['status' => 'Closed', 'closed_at' => $now, 'updated_at' => $now, 'resolution' => $remark ?: $ticket['resolution']], 'id = ?', [$ticket['id']]);
        Db::insert('ticket_updates', [
            'ticket_id' => $ticket['id'], 'member_id' => $member['id'], 'action' => '关闭', 'from_status' => $ticket['status'],
            'to_status' => 'Closed', 'remark' => $remark, 'created_at' => $now,
        ]);
        $this->app->notify((int) $ticket['submitter_id'], '工单已关闭', $ticket['title'], 'Ticket', 'ticket', (int) $ticket['id']);
        $this->app->audit('关闭工单', 'ticket', $ticket['code']);
        return $this->ok(['ok' => true]);
    }

    public function withdraw(string $id): Response
    {
        $member = $this->app->requireMember();
        $ticket = $this->find('tickets', (int) $id, '工单不存在。');
        if ((int) $ticket['submitter_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能撤回本人提交的工单。');
        if (!in_array($ticket['status'], ['Submitted', 'Accepted'], true)) throw new DomainException('当前状态不能撤回。');
        $now = Support::now();
        Db::update('tickets', ['status' => 'Withdrawn', 'closed_at' => $now, 'updated_at' => $now], 'id = ?', [$ticket['id']]);
        Db::insert('ticket_updates', [
            'ticket_id' => $ticket['id'], 'member_id' => $member['id'], 'action' => '撤回', 'from_status' => $ticket['status'],
            'to_status' => 'Withdrawn', 'remark' => Support::str($this->app->request->input('remark')), 'created_at' => $now,
        ]);
        $this->app->notifyOrgAdmins((int) $ticket['receiver_org_unit_id'], '工单已撤回', $ticket['title'], 'Ticket', 'ticket', (int) $ticket['id']);
        $this->app->audit('撤回工单', 'ticket', $ticket['code']);
        return $this->ok(['ok' => true]);
    }

    private function expireOverdue(): void
    {
        $now = Support::now();
        $rows = Db::all("SELECT * FROM tickets WHERE status NOT IN ('Resolved','Closed','Expired','Rejected','Withdrawn') AND deadline != '' AND deadline < ?", [$now]);
        foreach ($rows as $ticket) {
            // 条件更新防止并发请求重复写入逾期记录与重复通知。
            $changed = Db::update('tickets', ['status' => 'Expired', 'closed_at' => $now, 'updated_at' => $now],
                "id = ? AND status NOT IN ('Resolved','Closed','Expired','Rejected','Withdrawn')", [(int) $ticket['id']]);
            if ($changed !== 1) continue;
            Db::insert('ticket_updates', [
                'ticket_id' => $ticket['id'], 'member_id' => null, 'action' => '逾期自动关闭', 'from_status' => $ticket['status'],
                'to_status' => 'Expired', 'remark' => '超过办理期限，系统自动关闭。', 'created_at' => $now,
            ]);
            $this->app->notify((int) $ticket['submitter_id'], '工单已逾期关闭：' . $ticket['title'],
                '该工单已超过办理期限，系统已自动关闭。', 'Ticket', 'ticket', (int) $ticket['id']);
            $this->app->notifyOrgAdmins((int) $ticket['receiver_org_unit_id'], '工单逾期关闭：' . $ticket['title'],
                '编号 ' . $ticket['code'] . ' 已超过办理期限并自动关闭。', 'Ticket', 'ticket', (int) $ticket['id']);
        }
    }
}
