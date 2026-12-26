<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 线上会议室。会议有召集人、参会人、发言与纪要四个要素；
 * 状态按“待召开 → 进行中 → 已结束”推进，取消是终态。停权或封禁会员不能签到和发言。
 */
final class MeetingsController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $where = ['1=1'];
        $params = [];
        // 与 ASP.NET 一致：仅可见本人召集、本机关、管辖机关或受邀/已参加的会议，避免会议列表泄露到无关会员。
        $managedIds = Auth::managedScope((int) $member['id']);
        $visible = ['m.host_id = ?', 'EXISTS (SELECT 1 FROM meeting_participants mp WHERE mp.meeting_id = m.id AND mp.member_id = ?)'];
        $params[] = (int) $member['id'];
        $params[] = (int) $member['id'];
        if (!empty($member['org_unit_id'])) {
            $visible[] = 'm.org_unit_id = ?';
            $params[] = (int) $member['org_unit_id'];
        }
        if ($managedIds) {
            $visible[] = 'm.org_unit_id IN (' . implode(',', array_fill(0, count($managedIds), '?')) . ')';
            array_push($params, ...array_map('intval', $managedIds));
        }
        $where[] = '(' . implode(' OR ', $visible) . ')';
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'm.status = ?'; $params[] = $status; }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') { $where[] = '(m.title LIKE ? OR m.agenda LIKE ?)'; array_push($params, "%{$q}%", "%{$q}%"); }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('meetings m', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT m.*, o.name AS org_unit, h.display_name AS host,
                    (SELECT COUNT(*) FROM meeting_participants p WHERE p.meeting_id = m.id AND p.left_at = '') AS participants
             FROM meetings m LEFT JOIN org_units o ON o.id = m.org_unit_id LEFT JOIN members h ON h.id = m.host_id
             WHERE {$sqlWhere} ORDER BY m.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['status_label'] = Labels::of($row['status']);
            $row['can_host'] = $this->canHost($row, $member);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canView($meeting, $member)) throw new \Shuheng\ForbiddenException('您无权查看该会议。');
        $after = $this->app->request->int('afterMessageId', 0);
        $meeting['org_unit'] = $this->orgName((int) $meeting['org_unit_id']);
        $meeting['host'] = $this->memberName((int) $meeting['host_id']);
        $meeting['status_label'] = Labels::of($meeting['status']);
        $meeting['participants'] = Db::all(
            'SELECT p.*, m.display_name AS name FROM meeting_participants p JOIN members m ON m.id = p.member_id
             WHERE p.meeting_id = ? AND p.left_at = ? ORDER BY p.is_host DESC, p.id',
            [$meeting['id'], '']
        );
        $sql = 'SELECT mm.*, m.display_name AS by_name FROM meeting_messages mm JOIN members m ON m.id = mm.member_id WHERE mm.meeting_id = ?';
        $params = [$meeting['id']];
        if ($after > 0) { $sql .= ' AND mm.id > ?'; $params[] = $after; }
        $sql .= ' ORDER BY mm.id LIMIT 300';
        $meeting['messages'] = Db::all($sql, $params);
        foreach ($meeting['messages'] as &$message) $message['by'] = $message['by_name'];
        $meeting['can_host'] = $this->canHost($meeting, $member);
        $meeting['can_post'] = $this->canPost($meeting, $member);
        $meeting['joined'] = (bool) Db::exists('meeting_participants', 'meeting_id = ? AND member_id = ? AND left_at = ?', [$meeting['id'], $member['id'], '']);
        return $this->ok($meeting);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('会议标题不能为空。');
        $orgId = Support::int($data['orgUnitId'] ?? 0);
        if (!$orgId) throw new DomainException('会议必须指定所属机关。');
        $org = $this->requireOrg($orgId);
        if (empty($org['is_active'])) throw new DomainException('会议机关不存在或已停用。');
        if (in_array($org['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) {
            throw new DomainException('大会、常委会与审计席不设日常会议场所；大会职权请使用全员表决。');
        }
        if (!Auth::canManage((int) $member['id'], $orgId)) throw new \Shuheng\ForbiddenException('仅机关管理员可召集会议。');
        $scheduled = Support::str($data['scheduledAt'] ?? '') ?: Support::now();
        if ($scheduled < Support::now()) throw new DomainException('会议时间不得早于当前时间。');
        $id = Db::insert('meetings', [
            'title' => $title, 'description' => Support::str($data['description'] ?? ''),
            'org_unit_id' => $orgId ?: null, 'host_id' => $member['id'], 'status' => 'Scheduled',
            'scheduled_at' => $scheduled, 'started_at' => '', 'ended_at' => '',
            'agenda' => Support::str($data['agenda'] ?? ''), 'minutes' => '', 'created_at' => Support::now(),
        ]);
        Db::insert('meeting_participants', ['meeting_id' => $id, 'member_id' => $member['id'], 'is_host' => 1, 'is_muted' => 0, 'joined_at' => Support::now(), 'left_at' => '', 'created_at' => Support::now()]);
        $now = Support::now();
        $invited = $data['participantIds'] ?? [];
        if (is_array($invited)) {
            foreach (array_unique(array_map('intval', $invited)) as $mid) {
                if ($mid <= 0 || $mid === (int) $member['id']) continue;
                if (!Db::exists('members', "id = ? AND status = 'Active'", [$mid])) continue;
                // 受邀者先登记为“尚未签到”（left_at 记为当前），从而可以查看会议详情并在签到后入场；
                // 未签到前不会出现在“在场人员”列表中，也不具备发言资格。
                Db::insert('meeting_participants', [
                    'meeting_id' => $id, 'member_id' => $mid, 'is_host' => 0, 'is_muted' => 0,
                    'joined_at' => $now, 'left_at' => $now, 'created_at' => $now,
                ]);
                $this->app->notify($mid, '会议邀请：' . $title, '时间：' . $scheduled . '；召集人：' . $member['display_name'], 'Meeting', 'meeting', $id);
            }
        }
        $this->app->audit('召集会议', 'meeting', $title);
        return $this->ok(['id' => $id], 201);
    }

    public function join(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!in_array($meeting['status'], ['Scheduled', 'Active'], true)) throw new DomainException('该会议当前不可签到。');
        if (!in_array($member['status'], ['Active'], true)) throw new \Shuheng\ForbiddenException('停权、封禁或待审批会员不能参会。');
        $orgId = $meeting['org_unit_id'] ? (int) $meeting['org_unit_id'] : 0;
        $allowed = (int) $meeting['host_id'] === (int) $member['id']
            || ($orgId > 0 && !empty($member['org_unit_id']) && (int) $member['org_unit_id'] === $orgId)
            || ($orgId > 0 && in_array($orgId, Auth::managedScope((int) $member['id']), true))
            || Db::exists('meeting_participants', 'meeting_id = ? AND member_id = ?', [$meeting['id'], $member['id']]);
        if (!$allowed) throw new \Shuheng\ForbiddenException('该会议不面向您所在机关，无法签到。');
        $existing = Db::one('SELECT * FROM meeting_participants WHERE meeting_id = ? AND member_id = ?', [$meeting['id'], $member['id']]);
        if ($existing) {
            Db::update('meeting_participants', ['left_at' => '', 'joined_at' => Support::now()], 'id = ?', [$existing['id']]);
        } else {
            Db::insert('meeting_participants', ['meeting_id' => $meeting['id'], 'member_id' => $member['id'], 'is_host' => 0, 'is_muted' => 0, 'joined_at' => Support::now(), 'left_at' => '', 'created_at' => Support::now()]);
        }
        return $this->ok(['ok' => true]);
    }

    /**
     * 离开会议。记录离开时间后，本次离会期间不再允许发言，重新签到可再次入场。
     */
    public function leave(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        $participant = Db::one(
            'SELECT * FROM meeting_participants WHERE meeting_id = ? AND member_id = ?',
            [$meeting['id'], $member['id']]
        );
        if (!$participant) throw new \Shuheng\NotFoundException('未参加该会议。');
        Db::update('meeting_participants', ['left_at' => Support::now()], 'id = ?', [$participant['id']]);
        return $this->ok(['ok' => true]);
    }

    public function start(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canHost($meeting, $member)) throw new \Shuheng\ForbiddenException('只有召集人可以宣布开会。');
        if ($meeting['status'] !== 'Scheduled') throw new DomainException('只有待召开会议可以开始。');
        if ($meeting['scheduled_at'] > Support::now()) throw new DomainException('会议尚未到预定时间，不能提前召开。');
        Db::update('meetings', ['status' => 'Active', 'started_at' => Support::now()], 'id = ?', [$meeting['id']]);
        $this->app->audit('宣布开会', 'meeting', $meeting['title']);
        return $this->ok(['ok' => true]);
    }

    public function end(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canHost($meeting, $member)) throw new \Shuheng\ForbiddenException('只有召集人可以宣布闭会。');
        if ($meeting['status'] !== 'Active') throw new DomainException('只有进行中的会议可以闭会。');
        $minutes = Support::str($this->app->request->input('minutes', ''));
        Db::update('meetings', ['status' => 'Ended', 'ended_at' => Support::now(), 'minutes' => $minutes], 'id = ?', [$meeting['id']]);
        Db::update('meeting_participants', ['left_at' => Support::now()], 'meeting_id = ? AND left_at = ?', [$meeting['id'], '']);
        $this->app->audit('宣布闭会', 'meeting', $meeting['title']);
        return $this->ok(['ok' => true]);
    }

    public function cancel(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canHost($meeting, $member)) throw new \Shuheng\ForbiddenException('只有召集人可以取消会议。');
        if ($meeting['status'] !== 'Scheduled') throw new DomainException('只有待召开会议可以取消。');
        Db::update('meetings', ['status' => 'Cancelled', 'ended_at' => Support::now()], 'id = ?', [$meeting['id']]);
        Db::update('meeting_participants', ['left_at' => Support::now()], 'meeting_id = ? AND left_at = ?', [$meeting['id'], '']);
        $this->app->audit('取消会议', 'meeting', $meeting['title']);
        return $this->ok(['ok' => true]);
    }

    public function message(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canPost($meeting, $member)) throw new \Shuheng\ForbiddenException('您当前不能在该会议发言。');
        $content = Support::str($this->app->request->input('content'));
        if ($content === '') throw new DomainException('发言不能为空。');
        if (mb_strlen($content) > 2000) throw new DomainException('单次发言不得超过 2000 字。');
        $mid = Db::insert('meeting_messages', ['meeting_id' => $meeting['id'], 'member_id' => $member['id'], 'content' => $content, 'created_at' => Support::now()]);
        return $this->ok(['id' => $mid], 201);
    }

    public function mute(string $id, string $memberId): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canHost($meeting, $member)) throw new \Shuheng\ForbiddenException('只有召集人可以管理禁言。');
        if ($meeting['status'] !== 'Active') throw new DomainException('会议未在进行中，不能管理发言秩序。');
        $participant = Db::one('SELECT * FROM meeting_participants WHERE meeting_id = ? AND member_id = ?', [$meeting['id'], (int) $memberId]);
        if (!$participant) throw new \Shuheng\NotFoundException('该会员不在会议中。');
        if ((int) $participant['is_host'] === 1) throw new DomainException('不能禁言召集人。');
        $muted = Support::bool($this->app->request->input('muted', false)) ? 1 : 0;
        Db::update('meeting_participants', ['is_muted' => $muted], 'id = ?', [$participant['id']]);
        return $this->ok(['ok' => true, 'isMuted' => (bool) $muted]);
    }

    public function minutes(string $id): Response
    {
        $member = $this->app->requireMember();
        $meeting = $this->find('meetings', (int) $id, '会议不存在。');
        if (!$this->canHost($meeting, $member)) throw new \Shuheng\ForbiddenException('只有召集人可以录入纪要。');
        if ($meeting['status'] !== 'Ended') throw new DomainException('只有已结束会议可以录入纪要。');
        Db::update('meetings', ['minutes' => Support::str($this->app->request->input('minutes', ''))], 'id = ?', [$meeting['id']]);
        return $this->ok(['ok' => true]);
    }

    private function canView(array $meeting, array $member): bool
    {
        if ((int) $meeting['host_id'] === (int) $member['id']) return true;
        if (Db::exists('meeting_participants', 'meeting_id = ? AND member_id = ?', [$meeting['id'], $member['id']])) return true;
        if (!$meeting['org_unit_id']) return true;
        return in_array((int) $meeting['org_unit_id'], Auth::managedScope((int) $member['id']), true)
            || (int) $member['org_unit_id'] === (int) $meeting['org_unit_id'];
    }

    private function canHost(array $meeting, array $member): bool
    {
        if (($member['status'] ?? '') !== 'Active') return false;
        if ((int) $meeting['host_id'] === (int) $member['id']) return true;
        return $meeting['org_unit_id'] && Auth::canManage((int) $member['id'], (int) $meeting['org_unit_id']);
    }

    private function canPost(array $meeting, array $member): bool
    {
        if ($meeting['status'] !== 'Active') return false;
        if (!in_array($member['status'], ['Active'], true)) return false;
        $participant = Db::one('SELECT * FROM meeting_participants WHERE meeting_id = ? AND member_id = ? AND left_at = ?', [$meeting['id'], $member['id'], '']);
        return $participant && !(int) $participant['is_muted'];
    }
}
