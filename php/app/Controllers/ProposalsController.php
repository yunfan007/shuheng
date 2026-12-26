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
 * 提案：修正、创制、驳回、罢免、处分、合作、资质、预算。
 * 提案可先审议，再付诸全员或机关表决；表决通过后才执行对象处分或任职变动。
 */
final class ProposalsController extends Controller
{
    private const TYPES = ['Amendment', 'Initiative', 'Rejection', 'Recall', 'Sanction', 'Cooperation', 'Qualification', 'Budget', 'Other'];

    public function index(): Response
    {
        $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $where = ['1=1'];
        $params = [];
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'p.status = ?'; $params[] = $status; }
        $whereSql = implode(' AND ', $where);
        $total = Db::count('proposals p', $whereSql, $params);
        $rows = Db::all(
            "SELECT p.*, m.display_name AS proposer, t.display_name AS target_member
             FROM proposals p LEFT JOIN members m ON m.id = p.proposer_id LEFT JOIN members t ON t.id = p.target_member_id
             WHERE {$whereSql} ORDER BY p.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['status_label'] = Labels::of($row['status']);
            $row['mine'] = (int) $row['proposer_id'] === (int) $this->app->member['id'];
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $this->app->requireMember();
        $row = $this->find('proposals', (int) $id, '提案不存在。');
        $row['proposer_name'] = $this->memberName((int) $row['proposer_id']);
        $row['target_member_name'] = $this->memberName((int) $row['target_member_id']);
        $row['status_label'] = Labels::of($row['status']);
        $row['mine'] = (int) $row['proposer_id'] === (int) $this->app->member['id'];
        return $this->ok($row);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        $body = Support::str($data['body'] ?? '');
        $type = Support::str($data['type'] ?? 'Other');
        if ($title === '' || $body === '') throw new DomainException('提案标题与正文不可为空。');
        if (!in_array($type, self::TYPES, true)) throw new DomainException('提案类型无效。');
        $targetId = !empty($data['targetMemberId']) ? (int) $data['targetMemberId'] : null;
        if (in_array($type, ['Sanction', 'Recall'], true)) {
            if (!$targetId) throw new DomainException('处分或罢免提案必须锁定所针对之会员。');
            $target = $this->find('members', $targetId, '所针对之会员不存在。');
            if ($target['status'] !== 'Active') throw new DomainException('所针对之会员已不在册。');
            if ($type === 'Sanction' && !in_array(Support::str($data['targetSanction'] ?? ''), ['Suspension', 'Expulsion'], true)) {
                throw new DomainException('处分提案须选择停权或除名。');
            }
            if ($type === 'Recall' && !empty($data['targetSanction'])) {
                throw new DomainException('罢免提案不应附带处分种类。');
            }
        }
        $id = Db::insert('proposals', [
            'code' => Sequence::next('P', (int) date('Y')), 'title' => $title, 'body' => $body, 'type' => $type,
            'status' => 'Review', 'proposer_id' => $member['id'],
            'org_unit_id' => !empty($data['orgUnitId']) ? (int) $data['orgUnitId'] : null,
            'target_member_id' => $targetId,
            'target_sanction' => $type === 'Sanction' ? Support::str($data['targetSanction'] ?? 'Suspension') : null,
            'requires_assent' => Support::bool($data['requiresAssent'] ?? false) ? 1 : 0,
            'vote_id' => null, 'decision_note' => '', 'decided_at' => null, 'created_at' => Support::now(),
        ]);
        $this->app->audit('提出提案', 'proposal', $title);
        return $this->ok(['id' => $id], 201);
    }

    public function openVote(string $id): Response
    {
        $member = $this->app->requireMember();
        $proposal = $this->find('proposals', (int) $id, '提案不存在。');
        if (!in_array($proposal['status'], ['Draft', 'Review'], true)) throw new DomainException('该提案当前不能付诸表决。');
        if ($proposal['vote_id']) throw new DomainException('该提案已有关联表决。');
        // 全体会员大会议案由会员提出，提案人可自行将其交付全员表决，无须机关批准。
        if ((int) $proposal['proposer_id'] !== (int) $member['id'] && !Auth::isAdmin((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('只有提案人或管理员可以发起表决。');
        }
        $data = $this->app->request->body;
        $deadline = $this->dateTime($data['deadline'] ?? null);
        if (!$deadline) {
            $hours = max(1, min(720, (int) Db::val('SELECT value FROM settings WHERE key = ?', ['vote.default_hours'])));
            $deadline = Support::afterMinutes(($hours > 0 ? $hours : 72) * 60);
        }
        if ($deadline <= Support::now()) throw new DomainException('截止时间应晚于当前时间。');
        $scope = Support::str($data['scope'] ?? 'AllMembers');
        $threshold = Support::str($data['threshold'] ?? 'SimpleMajority');
        $orgId = !empty($data['orgUnitId']) ? (int) $data['orgUnitId'] : null;
        if (!in_array($scope, ['AllMembers', 'OrgUnit', 'OrgUnitTree', 'RoleCode'], true)) throw new DomainException('投票范围无效。');
        if (!in_array($threshold, ['SimpleMajority', 'TwoThirds', 'Unanimous'], true)) throw new DomainException('表决门槛无效。');
        // 提案人可把自己的提案交付全员线上表决；机关/职务范围票箱仍由管理员发起，防止借提案控制特定机关。
        if (!Auth::isAdmin((int) $member['id']) && $scope !== 'AllMembers') {
            throw new \Shuheng\ForbiddenException('提案人只能发起全体会员线上表决；机关或职务范围表决须由管理员办理。');
        }
        $allMemberTypes = ['Amendment', 'Initiative', 'Rejection', 'Recall', 'Sanction'];
        if (in_array($proposal['type'], $allMemberTypes, true) || !empty($proposal['requires_assent'])) {
            if ($scope !== 'AllMembers' || $orgId !== null) throw new DomainException('该类提案必须提交全体会员大会全员表决。');
        }
        $roleCode = $scope === 'RoleCode' ? Support::str($data['roleCode'] ?? '') : '';
        if ($scope === 'RoleCode' && ($roleCode === '' || !Db::exists('roles', 'code = ?', [$roleCode]))) {
            throw new DomainException('请选择有效的投票职务范围。');
        }
        $quorum = Support::float($data['quorumRatio'] ?? 0.5, 0.5);
        if ($quorum < 0 || $quorum > 1) throw new DomainException('法定人数比例应在 0 至 1 之间。');
        if ($scope === 'AllMembers' && $orgId !== null) throw new DomainException('全员投票不隶属于某一机关。');
        if (in_array($scope, ['OrgUnit', 'OrgUnitTree'], true)) {
            $org = Db::one('SELECT * FROM org_units WHERE id = ? AND is_active = 1', [$orgId]);
            if (!$org || in_array($org['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) {
                throw new DomainException('请选择有效的常设业务机关；大会、常委会与审计席请使用全员投票。');
            }
        }
        $eligible = count(Auth::eligibleIds(['scope' => $scope, 'org_unit_id' => $orgId, 'role_code' => $roleCode]));
        Db::begin();
        try {
            $voteId = Db::insert('votes', [
                'title' => '提案表决：' . $proposal['title'], 'description' => mb_substr($proposal['body'], 0, 500),
                'type' => !empty($proposal['requires_assent']) ? 'Assent' : ($proposal['type'] === 'Recall' ? 'Recall' : 'Proposal'),
                'status' => 'Active', 'is_anonymous' => 0, 'threshold' => $threshold,
                'scope' => $scope, 'org_unit_id' => $orgId, 'role_code' => $roleCode, 'quorum_ratio' => $quorum,
                'initiated_by_member_id' => $this->app->member['id'], 'deadline' => $deadline, 'closed_at' => null,
                'related_type' => 'proposal', 'related_id' => (int) $proposal['id'],
                'total_eligible' => $eligible, 'result_summary' => '', 'created_at' => Support::now(),
            ]);
            foreach ([['赞成', 'yes'], ['反对', 'no'], ['弃权', 'abstain']] as $i => $option) {
                Db::insert('vote_options', ['vote_id' => $voteId, 'text' => $option[0], 'value' => $option[1], 'sort_order' => $i + 1, 'created_at' => Support::now()]);
            }
            Db::update('proposals', ['status' => 'Voting', 'vote_id' => $voteId], 'id = ?', [$proposal['id']]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->audit('提案付诸表决', 'proposal', $proposal['title']);
        return $this->ok(['voteId' => $voteId]);
    }

    /**
     * 统一决定入口（与 ASP.NET 版的 POST /proposals/{id}/decide 对齐）。
     * 由 adopt 参数决定通过或否决；拒绝绕过进行中的表决与须经全员表决的提案。
     */
    public function decide(string $id): Response
    {
        $this->app->requireAdmin();
        $proposal = $this->find('proposals', (int) $id, '提案不存在。');
        if (in_array($proposal['status'], ['Adopted', 'Rejected', 'Withdrawn'], true)) {
            throw new DomainException('该提案已有结论。');
        }
        if ($proposal['status'] === 'Voting') {
            throw new DomainException('提案正在表决，须待表决结束，不能直接作出结论。');
        }
        if ($proposal['vote_id']) {
            throw new DomainException('该提案已付诸表决，请等待开票结果自动生效。');
        }
        if (!empty($proposal['requires_assent']) || in_array($proposal['type'], ['Amendment', 'Initiative', 'Rejection', 'Recall', 'Sanction'], true)) {
            throw new DomainException('该类提案须经全体会员大会表决，不能由管理员直接作出结论。');
        }
        $adopt = $this->app->request->bool('adopt', false);
        $note = Support::str($this->app->request->input('note'));
        if ($adopt) $this->applyProposal($proposal);
        Db::update('proposals', [
            'status' => $adopt ? 'Adopted' : 'Rejected',
            'decision_note' => $note,
            'decided_at' => Support::now(),
        ], 'id = ?', [$proposal['id']]);
        $this->app->audit($adopt ? '通过提案' : '否决提案', 'proposal', $proposal['title']);
        return $this->ok(['ok' => true]);
    }

    public function adopt(string $id): Response
    {
        $this->app->requireAdmin();
        $proposal = $this->find('proposals', (int) $id, '提案不存在。');
        if (!in_array($proposal['status'], ['Review', 'Voting'], true)) throw new DomainException('该提案当前不能通过。');
        // 已付诸全员表决的提案只能由开票结果落地，管理员不得绕过表决直接通过。
        if ($proposal['vote_id']) throw new DomainException('该提案已付诸表决，请等待开票结果自动生效。');
        if (!empty($proposal['requires_assent']) || in_array($proposal['type'], ['Amendment', 'Initiative', 'Rejection', 'Recall', 'Sanction'], true)) {
            throw new DomainException('该类提案须经全体会员大会表决，不能由管理员直接通过。');
        }
        $note = Support::str($this->app->request->input('note'));
        $this->applyProposal($proposal);
        Db::update('proposals', ['status' => 'Adopted', 'decision_note' => $note, 'decided_at' => Support::now()], 'id = ?', [$proposal['id']]);
        $this->app->audit('通过提案', 'proposal', $proposal['title']);
        return $this->ok(['ok' => true]);
    }

    public function reject(string $id): Response
    {
        $this->app->requireAdmin();
        $proposal = $this->find('proposals', (int) $id, '提案不存在。');
        if (!in_array($proposal['status'], ['Review', 'Voting'], true)) throw new DomainException('该提案当前不能否决。');
        if ($proposal['vote_id']) throw new DomainException('该提案已付诸表决，请等待开票结果自动生效。');
        if (!empty($proposal['requires_assent']) || in_array($proposal['type'], ['Amendment', 'Initiative', 'Rejection', 'Recall', 'Sanction'], true)) {
            throw new DomainException('该类提案须经全体会员大会表决，不能由管理员直接否决。');
        }
        Db::update('proposals', ['status' => 'Rejected', 'decision_note' => Support::str($this->app->request->input('note')), 'decided_at' => Support::now()], 'id = ?', [$proposal['id']]);
        $this->app->audit('否决提案', 'proposal', $proposal['title']);
        return $this->ok(['ok' => true]);
    }

    public function withdraw(string $id): Response
    {
        $member = $this->app->requireMember();
        $proposal = $this->find('proposals', (int) $id, '提案不存在。');
        if ((int) $proposal['proposer_id'] !== (int) $member['id'] && !Auth::isAdmin((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('只能撤回本人提出的提案。');
        }
        if (!in_array($proposal['status'], ['Draft', 'Review'], true)) throw new DomainException('已付诸表决或已结束的提案不能直接撤回。');
        Db::update('proposals', ['status' => 'Withdrawn', 'decided_at' => Support::now()], 'id = ?', [$proposal['id']]);
        $this->app->audit('撤回提案', 'proposal', $proposal['title']);
        return $this->ok(['ok' => true]);
    }

    private function applyProposal(array $proposal): void
    {
        $targetId = $proposal['target_member_id'] ? (int) $proposal['target_member_id'] : 0;
        if (!$targetId) return;
        if ($proposal['type'] === 'Sanction') {
            $status = $proposal['target_sanction'] === 'Expulsion' ? 'Expelled' : 'Suspended';
            Db::update('members', ['status' => $status], 'id = ?', [$targetId]);
            if ($status === 'Expelled') {
                // 正式除名后同步撤销全部在任职务，避免除名者仍显示为在任。
                $now = Support::now();
                Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], 'member_id = ? AND revoked_at IS NULL', [$targetId]);
            }
            $this->app->notify($targetId, '纪律处分', '依提案表决结果，您的会员状态变更为：' . Labels::of($status), 'Finance');
        } elseif ($proposal['type'] === 'Recall') {
            // 罢免只解除职务，不等于停权；是否停权须另经纪律程序。
            Db::update('appointments', ['revoked_at' => Support::now(), 'end_at' => Support::now()], 'member_id = ? AND revoked_at IS NULL', [$targetId]);
            $this->app->notify($targetId, '罢免决定', '依提案表决结果，您的现任职务已被解除。', 'Account');
        }
    }

    private function dateTime(mixed $value): ?string
    {
        if (!$value) return null;
        $ts = strtotime((string) $value);
        return $ts ? gmdate(Support::DATE_FORMAT, $ts) : null;
    }
}
