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
        // 每次进入任务台先收敛已超期的未完成任务，避免“待接单/进行中”永久悬挂。
        $this->expireOverdue();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'open');
        if (!in_array($scope, ['open', 'mine'], true)) $scope = 'open';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'open') $where[] = "t.status = 'Open'";
        elseif ($scope === 'mine') {
            $where[] = '(t.taker_id = ? OR t.dispatcher_id = ? OR EXISTS (SELECT 1 FROM task_events e WHERE e.task_id = t.id AND e.member_id = ? AND e.action IN (?, ?)))';
            array_push($params, $member['id'], $member['id'], $member['id'], 'Applied', '报名接单');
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
            $row['status_label'] = $this->taskStatusLabel((string) $row['status']);
            $row['can_take'] = $this->canTake($row, $member);
            $row['can_apply'] = $this->canApply($row, $member);
            $row['can_manage'] = $this->canManage($row, $member);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        $task['taker'] = $this->memberName((int) $task['taker_id']);
        $task['dispatcher'] = $this->memberName((int) $task['dispatcher_id']);
        $task['status_label'] = $this->taskStatusLabel((string) $task['status']);
        $task['events'] = Db::all(
            'SELECT e.*, m.display_name AS by_name FROM task_events e LEFT JOIN members m ON m.id = e.member_id WHERE e.task_id = ? ORDER BY e.id',
            [$task['id']]
        );
        foreach ($task['events'] as &$event) $event['by'] = $event['by_name'];
        $task['applicants'] = Db::all(
            "SELECT e.member_id, m.display_name AS name, e.remark, e.created_at FROM task_events e JOIN members m ON m.id = e.member_id
             WHERE e.task_id = ? AND e.action IN ('Applied', '报名接单') ORDER BY e.id",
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
        $this->assertActive($member);
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('任务名称不能为空。');
        if (mb_strlen($title) > 120) throw new DomainException('任务名称不能超过 120 个字符。');
        $game = Support::str($data['game'] ?? '');
        if ($game === '') throw new DomainException('游戏名称不能为空。');
        if (mb_strlen($game) > 80) throw new DomainException('游戏名称不能超过 80 个字符。');
        $reward = Support::float($data['reward'] ?? 0);
        if (!is_finite($reward) || $reward < 0) throw new DomainException('酬金必须为不小于零的有效金额。');
        $level = Support::str($data['requiredLevel'] ?? '');
        $expectedLevel = $this->levelForReward($reward);
        if ($level !== $expectedLevel) {
            throw new DomainException("按酬金 {$reward} 元，任务应归类为 {$expectedLevel} 级；请同步调整所需资质。");
        }
        $deadline = $this->normalizeDeadline(Support::str($data['deadline'] ?? ''));
        $expectedDeposit = $this->depositFor($reward, $level);
        $requestedDeposit = array_key_exists('deposit', $data) ? Support::float($data['deposit']) : $expectedDeposit;
        if (!is_finite($requestedDeposit) || $requestedDeposit < 0 || abs($requestedDeposit - $expectedDeposit) > 0.01) {
            throw new DomainException("{$level}任务押金应为 {$expectedDeposit} 元（大单按酬金10%且最高300元）。");
        }
        $code = Sequence::next('TSK', (int) date('Y'));
        $id = Db::insert('escort_tasks', [
            'code' => $code, 'title' => $title, 'game' => $game,
            'category' => Support::str($data['category'] ?? ''), 'description' => Support::str($data['description'] ?? ''),
            'client_name' => Support::str($data['clientName'] ?? ''), 'required_level' => $level,
            'reward' => $reward, 'deposit' => $expectedDeposit,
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
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canTake($task, $member)) throw new \Shuheng\ForbiddenException('当前不能承接该任务。');
        $changed = Db::update('escort_tasks', ['taker_id' => $member['id'], 'status' => 'Assigned'], 'id = ? AND status = \'Open\' AND taker_id IS NULL', [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务刚刚被其他人承接或已关闭，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '承接', '小单直接承接');
        $this->app->notify((int) $task['dispatcher_id'], '任务已被承接：' . $task['title'], $member['display_name'] . ' 承接了任务。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function apply(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canApply($task, $member)) throw new \Shuheng\ForbiddenException('当前不能报名该任务。');
        if ($this->wasApplied((int) $task['id'], (int) $member['id'])) throw new DomainException('您已报名该任务。');
        $this->event($task['id'], (int) $member['id'], '报名接单', Support::str($this->app->request->input('note', '')) ?: '报名待选');
        $this->app->notify((int) $task['dispatcher_id'], '任务有新报名：' . $task['title'], $member['display_name'] . ' 报名。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function assign(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权派单。');
        if ($task['status'] !== 'Open') throw new DomainException('只有待接单任务可以派单。');
        $target = $this->find('members', Support::int($this->app->request->input('memberId', 0)), '承接人不存在。');
        if (!in_array($target['status'], ['Active'], true)) throw new DomainException('承接人不是在册会员。');
        $this->requireQualified((int) $target['id'], (string) $task['required_level']);
        if ($task['required_level'] !== 'Small' && !$this->wasApplied((int) $task['id'], (int) $target['id'])) {
            throw new DomainException('中单、大单只能从已报名的候选人中派单。');
        }
        $changed = Db::update('escort_tasks', ['taker_id' => $target['id'], 'status' => 'Assigned'], 'id = ? AND status = \'Open\' AND taker_id IS NULL', [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务刚刚被其他人承接或已关闭，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '派单', '派单给 ' . $target['display_name'] . '：' . Support::str($this->app->request->input('note', '')));
        $this->app->notify((int) $target['id'], '任务派单：' . $task['title'], '您已被派单，请确认后开工。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function start(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ((int) $task['taker_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只有承接人可以开工。');
        if ($task['status'] !== 'Assigned') throw new DomainException('当前状态不能开工。');
        if ($this->isPastDeadline((string) $task['deadline'])) throw new DomainException('任务已过截止时间，不能开工。');
        $this->requireQualified((int) $member['id'], (string) $task['required_level']);
        $changed = Db::update('escort_tasks', ['status' => 'InProgress', 'started_at' => Support::now()], "id = ? AND status = 'Assigned'", [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务状态已变化，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '开工', '任务开始');
        return $this->ok(['ok' => true]);
    }

    public function submit(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ((int) $task['taker_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只有承接人可以提交验收。');
        if ($task['status'] !== 'InProgress') throw new DomainException('只有进行中任务可以提交验收。');
        $note = Support::str($this->app->request->input('note', ''));
        if ($note === '') throw new DomainException('提交验收时请填写完成说明或凭证摘要。');
        $changed = Db::update('escort_tasks', ['status' => 'Submitted'], 'id = ? AND status = \'InProgress\'', [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务状态已变化，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '提交验收', $note);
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
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权验收。');
        if (!in_array($task['status'], ['Submitted', 'Disputed'], true)) throw new DomainException('当前状态不能验收。');
        $rating = Support::int($this->app->request->input('rating', 5), 5);
        if ($rating < 0 || $rating > 5) throw new DomainException('评分应为 0 至 5。');
        $note = Support::str($this->app->request->input('note', ''));
        if ($note === '') throw new DomainException('验收时请填写验收意见。');
        $changed = Db::update('escort_tasks', [
            'status' => 'Accepted', 'completed_at' => Support::now(), 'rating' => $rating,
            'acceptance_note' => $note,
        ], 'id = ? AND status IN (\'Submitted\', \'Disputed\')', [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务状态已变化，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '验收', '评分 ' . $rating . '：' . $note);
        if ($task['taker_id']) $this->app->notify((int) $task['taker_id'], '任务已验收：' . $task['title'], '评分 ' . $rating . '。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function dispute(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ((int) $task['taker_id'] !== (int) $member['id'] && !$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权提出争议。');
        if (!in_array($task['status'], ['Assigned', 'InProgress', 'Submitted'], true)) throw new DomainException('当前状态不能提出争议。');
        $note = Support::str($this->app->request->input('note', ''));
        if ($note === '') throw new DomainException('请填写争议说明。');
        $changed = Db::update('escort_tasks', ['status' => 'Disputed'], "id = ? AND status IN ('Assigned', 'InProgress', 'Submitted')", [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务状态已变化，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '争议', $note);
        foreach (array_unique(array_filter([(int) $task['dispatcher_id'], (int) $task['taker_id']], fn ($id) => $id > 0 && $id !== (int) $member['id'])) as $targetId) {
            $this->app->notify($targetId, '任务进入争议：' . $task['title'], $member['display_name'] . ' 提出了任务争议。', 'Task', 'task', (int) $task['id']);
        }
        return $this->ok(['ok' => true]);
    }

    public function cancel(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if (!$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权中止任务。');
        if (in_array($task['status'], ['Accepted', 'Cancelled', 'Expired'], true)) throw new DomainException('该任务已结束。');
        $note = Support::str($this->app->request->input('note', ''));
        if ($note === '') throw new DomainException('中止任务必须说明事由。');
        $changed = Db::update('escort_tasks', ['status' => 'Cancelled'], 'id = ? AND status NOT IN (\'Accepted\', \'Cancelled\', \'Expired\')', [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务状态已变化，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '中止', $note);
        if ($task['taker_id']) $this->app->notify((int) $task['taker_id'], '任务已中止：' . $task['title'], '发布人中止了任务。', 'Task', 'task', (int) $task['id']);
        return $this->ok(['ok' => true]);
    }

    public function release(string $id): \Shuheng\Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $this->expireOverdue();
        $task = $this->find('escort_tasks', (int) $id, '任务不存在。');
        if ($task['status'] !== 'Assigned') throw new DomainException('只有已派单任务可以退回。');
        if ((int) $task['taker_id'] !== (int) $member['id'] && !$this->canManage($task, $member)) throw new \Shuheng\ForbiddenException('无权退回该任务。');
        $changed = Db::update('escort_tasks', ['taker_id' => null, 'status' => 'Open'], 'id = ? AND status = \'Assigned\'', [$task['id']]);
        if ($changed !== 1) throw new DomainException('任务状态已变化，请刷新后重试。');
        $this->event($task['id'], (int) $member['id'], '退回', Support::str($this->app->request->input('note', '')));
        // 退回后任务重新开放，通知发布人与原承接人（排除操作者本人），避免对方不知道任务已回到待接单。
        foreach (array_unique(array_filter([(int) $task['dispatcher_id'], (int) $task['taker_id']], fn ($id) => $id > 0 && $id !== (int) $member['id'])) as $targetId) {
            $this->app->notify($targetId, '任务已退回待接单：' . $task['title'], $member['display_name'] . ' 退回了该任务，任务重新开放承接。', 'Task', 'task', (int) $task['id']);
        }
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
        if ($this->wasApplied((int) $task['id'], (int) $member['id'])) return false;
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

    /** 纲要按订单单价分类；一千元同时出现在中/大单边界时，采用更高等级保护规则。 */
    private function levelForReward(float $reward): string
    {
        return $reward < 300 ? 'Small' : ($reward < 1000 ? 'Medium' : 'Large');
    }

    /** 大单押金为订单价 10%，最高 300 元；其余等级不收订单押金。 */
    private function depositFor(float $reward, string $level): float
    {
        return $level === 'Large' ? round(min($reward * 0.10, 300), 2) : 0.0;
    }

    private function normalizeDeadline(string $value): string
    {
        if ($value === '') throw new DomainException('截止时间不能为空。');
        try {
            $date = new \DateTimeImmutable($value);
        } catch (\Throwable) {
            throw new DomainException('截止时间格式无效。');
        }
        if ($date->getTimestamp() <= time()) throw new DomainException('截止时间必须晚于当前时间。');
        return $date->setTimezone(new \DateTimeZone('UTC'))->format(Support::DATE_FORMAT);
    }

    private function isPastDeadline(string $value): bool
    {
        $ts = strtotime($value);
        return $ts === false || $ts <= time();
    }

    private function taskStatusLabel(string $status): string
    {
        return [
            'Open' => '待接单', 'Assigned' => '已派单', 'InProgress' => '进行中',
            'Submitted' => '待验收', 'Accepted' => '已验收', 'Disputed' => '有争议',
            'Cancelled' => '已中止', 'Expired' => '已过期',
        ][$status] ?? Labels::of($status);
    }

    private function wasApplied(int $taskId, int $memberId): bool
    {
        return Db::exists('task_events', "task_id = ? AND member_id = ? AND action IN ('Applied', '报名接单')", [$taskId, $memberId]);
    }

    /** 将未在截止时间前提交验收的任务一次性置为过期；已提交者仍可正常验收。 */
    private function expireOverdue(): void
    {
        $now = Support::now();
        $rows = Db::all(
            "SELECT id, title, dispatcher_id, taker_id, status FROM escort_tasks
             WHERE deadline <> '' AND deadline < ? AND status IN ('Open', 'Assigned', 'InProgress')",
            [$now]
        );
        foreach ($rows as $task) {
            $changed = Db::update(
                'escort_tasks', ['status' => 'Expired'],
                "id = ? AND status IN ('Open', 'Assigned', 'InProgress')", [(int) $task['id']]
            );
            if ($changed !== 1) continue;
            $actorId = (int) ($task['dispatcher_id'] ?: $task['taker_id']);
            if ($actorId > 0) $this->event((int) $task['id'], $actorId, '系统置为过期', '已过截止时间且未提交验收，系统自动置为过期。');
            foreach (array_unique(array_filter([(int) $task['dispatcher_id'], (int) $task['taker_id']], fn ($id) => $id > 0)) as $targetId) {
                $this->app->notify($targetId, '任务已过期：' . $task['title'], '任务已超过截止时间且未提交验收。', 'Task', 'task', (int) $task['id']);
            }
        }
    }
}
