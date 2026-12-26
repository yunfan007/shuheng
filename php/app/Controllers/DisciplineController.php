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
 * 纪律案件：检举/自诉/公诉 → 调查 → 听证 → 决定 → 申诉 → 结案。
 * 除名不直接生效：先把会员置为封禁，再生成全员表决；表决通过才转为除名，未通过则恢复在册。
 * 申诉由未参与原决定的纪律机关成员复核。
 */
final class DisciplineController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'mine');
        if (!in_array($scope, ['mine', 'all'], true)) $scope = 'mine';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'mine') {
            $where[] = '(d.subject_member_id = ? OR d.complainant_id = ?)';
            array_push($params, $member['id'], $member['id']);
        } elseif ($scope === 'all' && !$this->isAdjudicator((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('只有纪律机关可以查看全部案件。');
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'd.status = ?'; $params[] = $status; }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('discipline_cases d', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT d.*, s.display_name AS subject FROM discipline_cases d LEFT JOIN members s ON s.id = d.subject_member_id
             WHERE {$sqlWhere} ORDER BY d.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['status_label'] = Labels::of($row['status']);
            if ((int) $row['is_anonymous_complainant'] === 1) $row['complainant_handle'] = '匿名';
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->find('discipline_cases', (int) $id, '案件不存在。');
        if (!$this->canView($case, $member)) throw new \Shuheng\ForbiddenException('无权查看该案件。');
        $case['subject'] = $this->memberName((int) $case['subject_member_id']);
        $case['complainant'] = (int) $case['is_anonymous_complainant'] === 1 && !$this->isAdjudicator((int) $member['id'])
            ? '匿名' : $this->memberName((int) $case['complainant_id']);
        $case['status_label'] = Labels::of($case['status']);
        $case['appeals'] = Db::all(
            'SELECT a.*, m.display_name AS member_name FROM appeals a LEFT JOIN members m ON m.id = a.member_id WHERE a.case_id = ? ORDER BY a.id',
            [$case['id']]
        );
        $case['can_adjudicate'] = $this->isAdjudicator((int) $member['id']) && (int) $case['subject_member_id'] !== (int) $member['id'];
        $case['subject_member_id'] = (int) $case['subject_member_id'];
        return $this->ok($case);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $handle = trim(Support::str($data['subjectHandle'] ?? ''));
        $subject = Db::one("SELECT * FROM members WHERE handle = ? AND status = 'Active'", [$handle]);
        if (!$subject) throw new DomainException('未找到该会内称谓对应的在册会员。');
        if ((int) $subject['id'] === (int) $member['id'] && Support::str($data['type'] ?? 'Report') !== 'SelfComplaint') {
            throw new DomainException('检举本人请使用自诉类型。');
        }
        $summary = Support::str($data['summary'] ?? '');
        if ($summary === '') throw new DomainException('事实叙述不能为空。');
        $type = Support::str($data['type'] ?? 'Report');
        if (!in_array($type, ['Report', 'SelfComplaint', 'Prosecution'], true)) throw new DomainException('案件类型无效。');
        $anonymous = Support::bool($data['anonymous'] ?? false);
        $code = Sequence::next('DC', (int) date('Y'));
        $id = Db::insert('discipline_cases', [
            'code' => $code, 'type' => $type, 'subject_member_id' => $subject['id'], 'complainant_id' => $member['id'],
            'complainant_handle' => $anonymous ? '匿名' : $member['handle'], 'summary' => $summary,
            'evidence' => Support::str($data['evidence'] ?? ''), 'status' => 'Filed', 'investigator_id' => null,
            'hearing_at' => '', 'sanction_type' => '', 'decision' => '', 'decision_basis' => '', 'decided_at' => '',
            'is_anonymous_complainant' => $anonymous ? 1 : 0, 'created_at' => Support::now(),
        ]);
        $this->app->audit('立案', 'discipline', "{$code} 被诉人 {$subject['handle']}");
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function investigate(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->find('discipline_cases', (int) $id, '案件不存在。');
        $this->requireAdjudicator($case, $member);
        if (!in_array($case['status'], ['Filed', 'Investigating'], true)) throw new DomainException('当前阶段不能指派调查。');
        $investigator = $this->find('members', Support::int($this->app->request->input('investigatorId', 0)), '调查人不存在。');
        if (!in_array($investigator['status'], ['Active'], true)) throw new DomainException('调查人须为在册会员。');
        Db::update('discipline_cases', ['investigator_id' => $investigator['id'], 'status' => 'Investigating'], 'id = ?', [$case['id']]);
        return $this->ok(['ok' => true]);
    }

    public function hearing(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->find('discipline_cases', (int) $id, '案件不存在。');
        $this->requireAdjudicator($case, $member);
        if (!in_array($case['status'], ['Investigating', 'Hearing'], true)) throw new DomainException('当前阶段不能安排听证。');
        $at = Support::str($this->app->request->input('hearingAt', ''));
        if ($at === '') throw new DomainException('请选择听证时间。');
        Db::update('discipline_cases', ['hearing_at' => $at, 'status' => 'Hearing'], 'id = ?', [$case['id']]);
        return $this->ok(['ok' => true]);
    }

    public function decide(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->find('discipline_cases', (int) $id, '案件不存在。');
        $this->requireAdjudicator($case, $member);
        if (!in_array($case['status'], ['Investigating', 'Hearing'], true)) throw new DomainException('当前阶段不能作出决定。');
        $data = $this->app->request->body;
        $sanction = Support::str($data['sanctionType'] ?? 'Warning');
        if (!in_array($sanction, ['None', 'Warning', 'Fine', 'Suspension', 'Expulsion'], true)) throw new DomainException('处分类型无效。');
        $decision = Support::str($data['decision'] ?? '');
        if ($decision === '') throw new DomainException('决定内容不能为空。');
        if ($sanction === 'Expulsion' && $case['status'] !== 'Hearing') throw new DomainException('除名须先经听证。');
        Db::begin();
        try {
            Db::update('discipline_cases', [
                'sanction_type' => $sanction, 'decision' => $decision,
                'decision_basis' => Support::str($data['basis'] ?? ''), 'decided_at' => Support::now(), 'status' => 'Decided',
            ], 'id = ?', [$case['id']]);
            if ($sanction === 'Suspension') Db::update('members', ['status' => 'Suspended'], 'id = ?', [$case['subject_member_id']]);
            if ($sanction === 'Expulsion') {
                Db::update('members', ['status' => 'Banned'], 'id = ?', [$case['subject_member_id']]);
                $this->createExpulsionVote($case, $decision);
            }
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->notify((int) $case['subject_member_id'], '纪律决定：' . $case['code'], $decision, 'Discipline', 'discipline', (int) $case['id']);
        $this->app->audit('纪律决定', 'discipline', $case['code'] . ' ' . $sanction);
        return $this->ok(['ok' => true]);
    }

    public function close(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->find('discipline_cases', (int) $id, '案件不存在。');
        $this->requireAdjudicator($case, $member);
        if ($case['status'] !== 'Decided') throw new DomainException('当前案件不能结案。');
        Db::update('discipline_cases', ['status' => 'Closed'], 'id = ?', [$case['id']]);
        return $this->ok(['ok' => true]);
    }

    public function appeal(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->find('discipline_cases', (int) $id, '案件不存在。');
        if ((int) $case['subject_member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只有被处分人可以提出申诉。');
        if ($case['status'] !== 'Decided') throw new DomainException('当前案件不能申诉。');
        if ($case['decided_at'] !== '' && strtotime($case['decided_at']) < strtotime('-15 days')) throw new DomainException('申诉期限为决定后十五日，已届满。');
        $content = Support::str($this->app->request->input('content', ''));
        if ($content === '') throw new DomainException('请填写申诉理由。');
        if (Db::exists('appeals', "case_id = ? AND member_id = ? AND status = 'Pending'", [$case['id'], $member['id']])) throw new DomainException('已有待复审申诉。');
        $aid = Db::insert('appeals', [
            'case_id' => $case['id'], 'member_id' => $member['id'], 'content' => $content, 'status' => 'Pending',
            'reviewed_by_member_id' => null, 'decision' => '', 'decided_at' => '', 'created_at' => Support::now(),
        ]);
        Db::update('discipline_cases', ['status' => 'Appealed'], 'id = ?', [$case['id']]);
        return $this->ok(['id' => $aid], 201);
    }

    public function appeals(): Response
    {
        $this->app->requireMember();
        if (!$this->isAdjudicator((int) $this->app->member['id'])) throw new \Shuheng\ForbiddenException('只有纪律机关可以查看申诉。');
        $rows = Db::all(
            "SELECT a.*, d.code AS case_code, d.decision AS original_decision, m.display_name AS member_name
             FROM appeals a JOIN discipline_cases d ON d.id = a.case_id JOIN members m ON m.id = a.member_id
             WHERE a.status = 'Pending' ORDER BY a.id"
        );
        return $this->ok($rows);
    }

    public function reviewAppeal(string $id): Response
    {
        $member = $this->app->requireMember();
        $appeal = $this->find('appeals', (int) $id, '申诉不存在。');
        if (!$this->isAdjudicator((int) $member['id'])) throw new \Shuheng\ForbiddenException('只有纪律机关可以复审。');
        if ((int) $appeal['member_id'] === (int) $member['id']) throw new \Shuheng\ForbiddenException('不能复审自己的申诉。');
        if ($appeal['status'] !== 'Pending') throw new DomainException('该申诉已处理。');
        $accept = Support::bool($this->app->request->input('accept', false));
        $decision = Support::str($this->app->request->input('decision', ''));
        $case = $this->find('discipline_cases', (int) $appeal['case_id'], '案件不存在。');
        if ((int) $case['investigator_id'] === (int) $member['id']) throw new \Shuheng\ForbiddenException('原调查人不得复审本案。');
        Db::begin();
        try {
            Db::update('appeals', [
                'status' => $accept ? 'Accepted' : 'Rejected', 'reviewed_by_member_id' => $member['id'],
                'decision' => $decision, 'decided_at' => Support::now(),
            ], 'id = ?', [$appeal['id']]);
            if ($accept) {
                // 原处分经申诉撤销后，针对本案的除名表决失去依据，必须一并终止，避免事后再被除名。
                Db::update('votes', [
                    'status' => 'Cancelled', 'closed_at' => Support::now(),
                    'result_summary' => '原处分经申诉撤销，除名表决终止。',
                ], "related_type = 'discipline' AND related_id = ? AND status = 'Active'", [$case['id']]);
                Db::update('discipline_cases', ['status' => 'Closed', 'sanction_type' => 'None', 'decision' => $decision ?: '原处分撤销'], 'id = ?', [$case['id']]);
                $subject = Db::one('SELECT status FROM members WHERE id = ?', [$case['subject_member_id']]);
                if ($subject && in_array($subject['status'], ['Suspended', 'Banned', 'Expelled'], true)) {
                    Db::update('members', ['status' => 'Active'], 'id = ?', [$case['subject_member_id']]);
                }
            } else {
                Db::update('discipline_cases', ['status' => 'Closed'], 'id = ?', [$case['id']]);
            }
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        return $this->ok(['ok' => true]);
    }

    private function createExpulsionVote(array $case, string $decision): void
    {
        if (Db::exists('votes', "related_type = 'discipline' AND related_id = ? AND status = 'Active'", [$case['id']])) return;
        $hours = max(1, min(720, (int) Db::val('SELECT value FROM settings WHERE key = ?', ['vote.removal_hours'])));
        if ($hours <= 0) $hours = 168;
        $voteId = Db::insert('votes', [
            'title' => '除名表决：' . $case['code'], 'description' => $decision, 'type' => 'Expulsion',
            'status' => 'Active', 'is_anonymous' => 1, 'threshold' => 'TwoThirds', 'scope' => 'AllMembers',
            'org_unit_id' => null, 'role_code' => '', 'quorum_ratio' => 0.5,
            'initiated_by_member_id' => $this->app->member['id'], 'deadline' => Support::afterMinutes($hours * 60),
            'closed_at' => '', 'related_type' => 'discipline', 'related_id' => $case['id'],
            'total_eligible' => (int) Db::val("SELECT COUNT(*) FROM members WHERE status = 'Active' AND category IN ('Client','Escort','Institutional')"),
            'result_summary' => '', 'created_at' => Support::now(),
        ]);
        Db::insert('vote_options', ['vote_id' => $voteId, 'text' => '同意除名', 'value' => 'Approve', 'sort_order' => 1, 'created_at' => Support::now()]);
        Db::insert('vote_options', ['vote_id' => $voteId, 'text' => '反对除名', 'value' => 'Reject', 'sort_order' => 2, 'created_at' => Support::now()]);
    }

    private function canView(array $case, array $member): bool
    {
        if ($this->isAdjudicator((int) $member['id'])) return true;
        return (int) $case['subject_member_id'] === (int) $member['id'] || (int) $case['complainant_id'] === (int) $member['id'];
    }

    private function isAdjudicator(int $memberId): bool
    {
        if (Auth::isAdmin($memberId)) return true;
        $now = Support::now();
        return (bool) Db::val(
            "SELECT COUNT(*) FROM appointments a JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND o.code IN ('COMMITTEE','AUDIT_BOARD')",
            [$memberId, $now, $now]
        );
    }

    private function requireAdjudicator(array $case, array $member): void
    {
        $this->assertActive($member);
        if (!$this->isAdjudicator((int) $member['id'])) throw new \Shuheng\ForbiddenException('只有纪律机关可以办理。');
        if ((int) $case['subject_member_id'] === (int) $member['id']) throw new \Shuheng\ForbiddenException('被诉人不得办理自己的案件。');
        if ((int) $case['complainant_id'] === (int) $member['id']) throw new \Shuheng\ForbiddenException('举报人不得办理自己的案件。');
    }
}
