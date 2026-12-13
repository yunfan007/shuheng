<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 护航任务。小单可直接承接；中单、大单先报名，再由发布人或管理机关派单。
 * 接单与派单都会再次复核资质，避免“申请时合格、接单时已过期”的漏洞。
 */
final class TasksController extends Controller
{
    public function index(): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'open');
        if (!in_array($scope, ['open', 'mine'], true)) $scope = 'open';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'open') $where[] = "t.status = 'Open'";
        elseif ($scope === 'mine') {
            $where[] = '(t.taker_id = ? OR t.dispatcher_id = ? OR EXISTS (SELECT 1 FROM task_events e WHERE e.task_id = t.id AND e.member_id = ? AND e.action = ?))';
            array_push($params, $member['id'], $member['id'], $member['id'], 'Applied');
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 't.status = ?'; $params[] = $status; }
        $whereSql = implode(' AND ', $where);
        $total = Db::count('escort_tasks t', $whereSql, $params);
        $rows = Db::all(
            "SELECT t.*, tk.display_name AS taker, d.display_name AS dispatcher
             FROM escort_tasks t LEFT JOIN members tk ON tk.id = t.taker_id LEFT JOIN members d ON d.id = t.dispatcher_id
             WHERE {$whereSql} ORDER BY t.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['status_label'] = Labels::of($row['status']);
            $row['can_take'] = $this->canTake($row, $member);
            $row['can_apply'] = $this->canApply($row, $member);
            $row['can_manage'] = $this->canManage($row, $member);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        $task['taker'] = $this->memberName((int) $task['taker_id']);
        $task['dispatcher'] = $this->memberName((int) $task['dispatcher_id']);
        $task['status_label'] = Labels::of($task['status']);
        $task['events'] = Db::all(
            'SELECT e.*, m.display_name AS by_name FROM task_events e LEFT JOIN members m ON m.id = e.member_id WHERE e.task_id = ? ORDER BY e.id',
            [$task['id']]
        );
        foreach ($task['events'] as &$event) $event['by'] = $event['by_name'];
        $task['applicants'] = Db::all(
            "SELECT e.member_id, m.display_name AS name, e.remark, e.created_at FROM task_events e JOIN members m ON m.id = e.member_id
             WHERE e.task_id = ? AND e.action = 'Applied' ORDER BY e.id",
            [$task['id']]
        );
        $task['can_take'] = $this->canTake($task, $member);
        $task['can_apply'] = $this->canApply($task, $member);
        $task['can_manage'] = $this->canManage($task, $member);
        $task['is_taker'] = (int) $task['taker_id'] === (int) $member['id'];
        return $this->ok($task);
    }

    public function store(): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('任务名称不能为空。');
        $level = Support::str($data['requiredLevel'] ?? 'Small');
        if (!in_array($level, ['Small', 'Medium', 'Large'], true)) throw new DomainException('所需资质无效。');
        $deadline = Support::str($data['deadline'] ?? '');
        if ($deadline === '' || $deadline < Support::now()) throw new DomainException('截止时间必须晚于当前时间。');
        $code = Sequence::next('TSK', (int) date('Y'));
        $id = Db::insert('escort_tasks', [
            'code' => $code, 'title' => $title, 'game' => Support::str($data['game'] ?? ''),
            'category' => Support::str($data['category'] ?? ''), 'description' => Support::str($data['description'] ?? ''),
            'client_name' => Support::str($data['clientName'] ?? ''), 'required_level' => $level,
            'reward' => max(0, Support::float($data['reward'] ?? 0)), 'deposit' => max(0, Support::float($data['deposit'] ?? 0)),
            'taker_id' => null, 'dispatcher_id' => $member['id'], 'status' => 'Open', 'deadline' => $deadline,
            'started_at' => '', 'completed_at' => '', 'acceptance_note' => '', 'rating' => null, 'created_at' => Support::now(),
        ]);
        $this->event($id, (int) $member['id'], '发布', '发布护航任务');
        $this->app->audit('发布护航任务', 'task', "{$code} {$title}");
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function take(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canTake($task, $member)) throw new \Shuheng\ForbiddenException('当前不能承接该任务。');
        Db::update('escort_tasks', ['taker_id' => $member['id'], 'status' => 'Assigned'], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '承接', '小单直接承接');
        $this->app->notify((int) $task['dispatcher_id'], '任务已被承接：' . $task['title'], $member['display_name'] . ' 承接了任务。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function apply(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canApply($task, $member)) throw new \Shuheng\ForbiddenException('当前不能报名该任务。');
        if (Db::exists('task_events', "task_id = ? AND member_id = ? AND action = 'Applied'", [$task['id'], $member['id']])) throw new DomainException('您已报名该任务。');
        $this->event($task['id'], (int) $member['id'], 'Applied', Support::str($this->app->request->input('note', '')) ?: '报名待选');
        $this->app->notify((int) $task['dispatcher_id'], '任务有新报名：' . $task['title'], $member['display_name'] . ' 报名。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function assign(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权派单。');
        if ($task['status'] !== 'Open') throw new DomainException('只有待接单任务可以派单。');
        $target = $this->find('members', Support::int($this->app->request->input('memberId', 0)), '承接人不存在。');
        if (!in_array($target['status'], ['Active'], true)) throw new DomainException('承接人不是在册会员。');
        $this->requireQualified((int) $target['id'], (string) $task['required_level']);
        Db::update('escort_tasks', ['taker_id' => $target['id'], 'status' => 'Assigned'], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '派单', '派单给 ' . $target['display_name'] . '：' . Support::str($this->app->request->input('note', '')));
        $this->app->notify((int) $target['id'], '任务派单：' . $task['title'], '您已被派单，请确认后开工。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function start(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ((int) $task['taker_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只有承接人可以开工。');
        if ($task['status'] !== 'Assigned') throw new DomainException('当前状态不能开工。');
        $this->requireQualified((int) $member['id'], (string) $task['required_level']);
        Db::update('escort_tasks', ['status' => 'InProgress', 'started_at' => Support::now()], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '开工', '任务开始');
        return $this->ok(['ok' => true]);
    }

    public function submit(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ((int) $task['taker_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只有承接人可以提交验收。');
        if ($task['status'] !== 'InProgress') throw new DomainException('只有进行中任务可以提交验收。');
        Db::update('escort_tasks', ['status' => 'Submitted'], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '提交验收', Support::str($this->app->request->input('note', '')));
        $this->app->notify((int) $task['dispatcher_id'], '任务待验收：' . $task['title'], '承接人已提交验收。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    /** 兼容旧接口命名：complete 等价于提交验收。 */
    public function complete(string $id): \Shuheng\Response
    {
        return $this->submit($id);
    }

    public function accept(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权验收。');
        if (!in_array($task['status'], ['Submitted', 'Disputed'], true)) throw new DomainException('当前状态不能验收。');
        $rating = max(0, min(5, Support::int($this->app->request->input('rating', 5), 5)));
        Db::update('escort_tasks', [
            'status' => 'Accepted', 'completed_at' => Support::now(), 'rating' => $rating,
            'acceptance_note' => Support::str($this->app->request->input('note', '')),
        ], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '验收', '评分 ' . $rating . '：' . Support::str($this->app->request->input('note', '')));
        if ($task['taker_id']) $this->app->notify((int) $task['taker_id'], '任务已验收：' . $task['title'], '评分 ' . $rating . '。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function dispute(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ((int) $task['taker_id'] !== (int) $member['id'] && !$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权提出争议。');
        if (!in_array($task['status'], ['Assigned', 'InProgress', 'Submitted'], true)) throw new DomainException('当前状态不能提出争议。');
        $note = Support::str($this->app->request->input('note', ''));
        if ($note === '') throw new DomainException('请填写争议说明。');
        Db::update('escort_tasks', ['status' => 'Disputed'], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '争议', $note);
        return $this->ok(['ok' => true]);
    }

    public function cancel(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权中止任务。');
        if (in_array($task['status'], ['Accepted', 'Cancelled', 'Expired'], true)) throw new DomainException('该任务已结束。');
        Db::update('escort_tasks', ['status' => 'Cancelled'], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '中止', Support::str($this->app->request->input('note', '')));
        if ($task['taker_id']) $this->app->notify((int) $task['taker_id'], '任务已中止：' . $task['title'], '发布人中止了任务。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function release(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ($task['status'] !== 'Assigned') throw new DomainException('只有已派单任务可以退回。');
        if ((int) $task['taker_id'] !== (int) $member['id'] && !$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权退回该任务。');
        Db::update('escort_tasks', ['taker_id' => null, 'status' => 'Open'], 'id = ?', [$task['id']]);
        $this->event($task['id'], (int) $member['id'], '退回', Support::str($this->app->request->input('note', '')));
        return $this->ok(['ok' => true]);
    }

    private function canTake(array $task, array $member): bool
    {
        if ($task['status'] !== 'Open' || $task['required_level'] !== 'Small') return false;
        if ((int) $task['dispatcher_id'] === (int) $member['id']) return false;
        if (!in_array($member['status'], ['Active'], true)) return false;
        return $this->qualified((int) $member['id'], 'Small');
    }

    private function canApply(array $task, array $member): bool
    {
        if ($task['status'] !== 'Open' || $task['required_level'] === 'Small') return false;
        if ((int) $task['dispatcher_id'] === (int) $member['id']) return false;
        if (!in_array($member['status'], ['Active'], true)) return false;
        if (Db::exists('task_events', "task_id = ? AND member_id = ? AND action = 'Applied'", [$task['id'], $member['id']])) return false;
        return $this->qualified((int) $member['id'], (string) $task['required_level']);
    }

    private function canManage(array $task, array $member): bool
    {
        if ((int) $task['dispatcher_id'] === (int) $member['id'] || Auth::isAdmin((int) $member['id'])) return true;
        $creator = Db::one('SELECT org_unit_id FROM members WHERE id = ?', [$task['dispatcher_id']]);
        return $creator && $creator['org_unit_id'] && Auth::canManage((int) $member['id'], (int) $creator['org_unit_id']);
    }

    private function qualified(int $memberId, string $level): bool
    {
        $rank = ['Small' => 1, 'Medium' => 2, 'Large' => 3][$level] ?? 1;
        $row = Db::one("SELECT * FROM qualifications WHERE member_id = ? AND status = 'Approved' ORDER BY id DESC LIMIT 1", [$memberId]);
        if (!$row) return false;
        $held = ['Small' => 1, 'Medium' => 2, 'Large' => 3][$row['level']] ?? 0;
        if ($held < $rank) return false;
        if ($level === 'Large' && $row['deposit_status'] !== '已缴') return false;
        return true;
    }

    private function requireQualified(int $memberId, string $level): void
    {
        if (!$this->qualified($memberId, $level)) throw new DomainException('该会员不具备所需接单资质或押金未缴。');
    }

    private function event(int $taskId, int $memberId, string $action, string $remark): void
    {
        Db::insert('task_events', ['task_id' => $taskId, 'member_id' => $memberId, 'action' => $action, 'remark' => $remark, 'created_at' => Support::now()]);
    }
}
