<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\ElectionService;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 选举。常委会、审计席等选举机关按固定席位与任期产生；
 * 会长、副会长为终身职位，选举只产生继承人，须原任者发出继承命令后职务方移转。
 */
final class ElectionsController extends Controller
{
    private const KINDS = ['StandingCommittee', 'Auditor', 'PresidentSuccessor', 'ViceSuccessor', 'Other'];

    public function index(): Response
    {
        $this->app->requireMember();
        $rows = Db::all(
            'SELECT e.*, o.name AS org_unit,
                    (SELECT COUNT(*) FROM election_candidates c WHERE c.election_id = e.id) AS candidates
             FROM elections e LEFT JOIN org_units o ON o.id = e.org_unit_id ORDER BY e.year DESC, e.id DESC'
        );
        foreach ($rows as &$row) {
            $result = Support::decodeJson($row['result_json'], []);
            $row['winner'] = $result['winners'][0]['name'] ?? null;
            $row['status_label'] = Labels::of($row['status']);
        }
        return $this->ok($rows);
    }

    public function show(string $id): Response
    {
        $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        $candidates = Db::all(
            'SELECT c.*, m.display_name AS name, m.handle FROM election_candidates c JOIN members m ON m.id = c.member_id WHERE c.election_id = ? ORDER BY c.vote_count DESC, c.id',
            [$election['id']]
        );
        $election['candidates'] = $candidates;
        $election['org_unit'] = $this->orgName((int) $election['org_unit_id']);
        $election['incumbent'] = $this->memberName((int) $election['incumbent_member_id']);
        $election['heir'] = $this->memberName((int) $election['heir_member_id']);
        $election['status_label'] = Labels::of($election['status']);
        $election['result'] = Support::decodeJson($election['result_json'], []);
        return $this->ok($election);
    }

    public function store(): Response
    {
        $member = $this->app->requireAdmin();
        $data = $this->app->request->body;
        $kind = Support::str($data['kind'] ?? 'StandingCommittee');
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('选举名称不可为空。');
        if (!in_array($kind, self::KINDS, true)) throw new DomainException('选举类型无效。');
        $year = Support::int($data['year'] ?? date('Y'), (int) date('Y'));
        $deadline = $this->dateTime($data['deadline'] ?? null);
        if (!$deadline || $deadline <= Support::now()) throw new DomainException('请选择晚于当前时间的投票截止时间。');
        $orgId = null;
        $seatCount = Support::int($data['seatCount'] ?? 1, 1);
        $termMonths = !empty($data['termMonths']) ? (int) $data['termMonths'] : null;
        $maxTerms = !empty($data['maxConsecutiveTerms']) ? (int) $data['maxConsecutiveTerms'] : null;
        $incumbentId = null;
        if ($year < 2000 || $year > 2100) throw new DomainException('年份不合法。');
        if (Db::exists('elections', 'year = ? AND title = ?', [$year, $title])) throw new DomainException('同年度同名选举已存在。');

        if ($kind === 'StandingCommittee') {
            $org = Db::one("SELECT * FROM org_units WHERE code = 'ASSEMBLY_STANDING'");
            if (!$org) throw new DomainException('常委会尚未设立。');
            $orgId = (int) $org['id'];
            $seatCount = 5; $termMonths = 3; $maxTerms = 4;
        } elseif ($kind === 'Auditor') {
            $org = Db::one("SELECT * FROM org_units WHERE code = 'AUDIT_BOARD'");
            if (!$org) throw new DomainException('审计席尚未设立。');
            $orgId = (int) $org['id'];
            $seatCount = 2; $termMonths = 12; $maxTerms = 2;
        } elseif ($kind === 'PresidentSuccessor' || $kind === 'ViceSuccessor') {
            $org = Db::one("SELECT * FROM org_units WHERE code = 'BUREAU'");
            if (!$org) throw new DomainException('中央工作局尚未设立。');
            $orgId = (int) $org['id'];
            $roleCode = $kind === 'PresidentSuccessor' ? 'FOUNDER' : 'VICE_FOUNDER';
            $incumbentId = (int) Db::val(
                "SELECT a.member_id FROM appointments a JOIN roles r ON r.id = a.role_id
                 WHERE r.code = ? AND a.revoked_at IS NULL AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) LIMIT 1",
                [$roleCode, Support::now()]
            );
            if (!$incumbentId) throw new DomainException('该职务当前无人担任，不能发起继承选举。');
            if ($incumbentId !== (int) $member['id']) throw new DomainException('继承选举只能由原任者发起。');
            $seatCount = 1; $termMonths = null; $maxTerms = null;
        } else {
            $orgId = !empty($data['orgUnitId']) ? (int) $data['orgUnitId'] : null;
            if (!$orgId) throw new DomainException('其他选举须选择选举机关。');
            $org = $this->requireOrg($orgId);
            if ($org['selection_mode'] !== 'Elected') throw new DomainException('所选机关不是选举产生的机构。');
            $seatCount = $org['seat_limit'] ? (int) $org['seat_limit'] : $seatCount;
            $termMonths = $termMonths ?: ($org['term_months'] ? (int) $org['term_months'] : null);
            $maxTerms = $maxTerms ?: ($org['max_consecutive_terms'] ? (int) $org['max_consecutive_terms'] : null);
        }
        if ($seatCount < 1 || $seatCount > 20) throw new DomainException('应选席位应在 1 至 20 之间。');
        $id = Db::insert('elections', [
            'year' => $year, 'title' => $title, 'kind' => $kind, 'org_unit_id' => $orgId,
            'seat_count' => $seatCount, 'term_months' => $termMonths, 'max_consecutive_terms' => $maxTerms,
            'status' => 'Preparation', 'vote_id' => null, 'start_at' => $this->dateTime($data['startAt'] ?? null),
            'deadline' => $deadline, 'result_json' => '', 'result_applied_at' => null,
            'incumbent_member_id' => $incumbentId, 'heir_member_id' => null, 'is_inherited' => 0,
            'inherited_at' => null, 'created_at' => Support::now(),
        ]);
        $this->app->audit('设立选举', 'election', $title);
        return $this->ok(['id' => $id], 201);
    }

    public function candidate(string $id): Response
    {
        $member = $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['status'], ['Preparation', 'Candidates'], true)) throw new DomainException('当前不在候选人登记阶段。');
        $memberId = $this->app->request->int('memberId', 0);
        $candidate = $this->find('members', $memberId, '候选人不存在。');
        $error = ElectionService::canBeCandidate($candidate);
        if ($error) throw new DomainException($error);
        $isNomination = Support::bool($this->app->request->input('isNominated', false));
        $isSuccession = in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true);
        if ($isSuccession) {
            if ((int) $election['incumbent_member_id'] !== (int) $member['id']) throw new DomainException('继承选举的候选人只能由原任者指定。');
            if (!$isNomination) throw new DomainException('继承候选人须由原任者提名。');
            if ((int) $candidate['id'] === (int) $election['incumbent_member_id']) throw new DomainException('原任者不得列为自己的继承候选人。');
        } elseif ((int) $candidate['id'] !== (int) $member['id'] && !Auth::isAdmin((int) $member['id'])) {
            throw new DomainException('只能自荐，或由管理员提名他人。');
        }
        if (Db::exists('election_candidates', 'election_id = ? AND member_id = ?', [$election['id'], $candidate['id']])) {
            throw new DomainException('该会员已在候选人名单中。');
        }
        $prior = (int) Db::val(
            'SELECT COUNT(*) FROM appointments a JOIN roles r ON r.id = a.role_id WHERE a.member_id = ? AND r.code = ?',
            [$candidate['id'], $this->roleCodeFor($election)]
        );
        if (!empty($election['max_consecutive_terms']) && $prior >= (int) $election['max_consecutive_terms']) {
            throw new DomainException('该会员已达到本机构连续任职届数上限。');
        }
        $cid = Db::insert('election_candidates', [
            'election_id' => $election['id'], 'member_id' => $candidate['id'], 'is_nominated' => $isNomination ? 1 : 0,
            'vote_count' => 0, 'prior_terms' => $prior, 'platform' => Support::str($this->app->request->input('platform')), 'created_at' => Support::now(),
        ]);
        Db::update('elections', ['status' => 'Candidates'], 'id = ?', [$election['id']]);
        return $this->ok(['id' => $cid], 201);
    }

    public function removeCandidate(string $id, string $candidateId): Response
    {
        $member = $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['status'], ['Preparation', 'Candidates'], true)) throw new DomainException('当前不能删改候选人。');
        $isSuccession = in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true);
        if ($isSuccession && (int) $election['incumbent_member_id'] !== (int) $member['id']) throw new DomainException('继承候选人只能由原任者删改。');
        if (!$isSuccession && !Auth::isAdmin((int) $member['id'])) throw new DomainException('只有管理员可以删改候选人。');
        Db::delete('election_candidates', 'id = ? AND election_id = ?', [(int) $candidateId, $election['id']]);
        return $this->ok(['ok' => true]);
    }

    public function start(string $id): Response
    {
        $this->app->requireAdmin();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['status'], ['Preparation', 'Candidates'], true)) throw new DomainException('该选举当前不能开始投票。');
        if (!empty($election['start_at']) && $election['start_at'] > Support::now()) {
            throw new DomainException('尚未到选举公告所定的投票开始时间。');
        }
        $candidates = Db::all('SELECT * FROM election_candidates WHERE election_id = ?', [$election['id']]);
        $minimum = in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true)
            ? 3 : max(2, (int) $election['seat_count']);
        if (count($candidates) < $minimum) throw new DomainException("候选人不足，至少需要 {$minimum} 名。");
        foreach ($candidates as $candidate) {
            $status = Db::val('SELECT status FROM members WHERE id = ?', [$candidate['member_id']]);
            if ($status !== 'Active') throw new DomainException('候选人中有人已非现任会员，请先调整名单。');
        }
        $data = $this->app->request->body;
        $deadline = $this->dateTime($data['deadline'] ?? null);
        if (!$deadline || $deadline <= Support::now()) throw new DomainException('请选择晚于当前时间的投票截止时间。');
        // Article 185 fixes elections to a secret, all-member ballot with a
        // strict-majority turnout; request fields cannot narrow that franchise.
        $scope = 'AllMembers';
        $threshold = 'SimpleMajority';
        $orgId = null;
        $quorum = 0.5;
        $eligible = count(Auth::eligibleIds(['scope' => $scope, 'org_unit_id' => null, 'role_code' => '']));
        Db::begin();
        try {
            $voteId = Db::insert('votes', [
                'title' => $election['title'], 'description' => '选举表决：' . $election['title'],
                'type' => 'Election', 'status' => 'Active', 'is_anonymous' => 1,
                'threshold' => $threshold,
                'scope' => $scope, 'org_unit_id' => $orgId, 'role_code' => '',
                'quorum_ratio' => $quorum, 'initiated_by_member_id' => $this->app->member['id'],
                'deadline' => $deadline, 'closed_at' => null, 'related_type' => 'election', 'related_id' => $election['id'],
                'total_eligible' => $eligible, 'result_summary' => '', 'created_at' => Support::now(),
            ]);
            foreach (array_values($candidates) as $i => $candidate) {
                Db::insert('vote_options', [
                    'vote_id' => $voteId, 'text' => $this->memberName((int) $candidate['member_id']) ?: ('候选人 ' . ($i + 1)),
                    'value' => 'candidate:' . $candidate['id'], 'sort_order' => $i + 1, 'created_at' => Support::now(),
                ]);
            }
            Db::update('elections', ['status' => 'Voting', 'vote_id' => $voteId, 'start_at' => Support::now(), 'deadline' => $deadline], 'id = ?', [$election['id']]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->audit('开始选举投票', 'election', $election['title']);
        return $this->ok(['voteId' => $voteId]);
    }

    public function cancel(string $id): Response
    {
        $this->app->requireAdmin();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (in_array($election['status'], ['Completed', 'Cancelled'], true)) throw new DomainException('该选举已结束。');
        if ($election['vote_id']) {
            Db::update('votes', ['status' => 'Cancelled', 'closed_at' => Support::now(), 'result_summary' => '选举已取消。'], 'id = ?', [$election['vote_id']]);
        }
        Db::update('elections', ['status' => 'Cancelled'], 'id = ?', [$election['id']]);
        $this->app->audit('取消选举', 'election', $election['title']);
        return $this->ok(['ok' => true]);
    }

    public function inheritCommand(string $id): Response
    {
        $member = $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true)) throw new DomainException('该选举不是继承选举。');
        if ((int) $election['incumbent_member_id'] !== (int) $member['id']) throw new DomainException('只有原任者可以发出继承命令。');
        if ($election['status'] !== 'Completed') throw new DomainException('选举尚未结束。');
        if (!$election['heir_member_id']) throw new DomainException('尚未选出继承人。');
        if (!empty($election['is_inherited'])) throw new DomainException('继承命令已发出。');
        $roleCode = $election['kind'] === 'PresidentSuccessor' ? 'FOUNDER' : 'VICE_FOUNDER';
        $role = Db::one('SELECT * FROM roles WHERE code = ?', [$roleCode]);
        $orgId = (int) $election['org_unit_id'];
        $now = Support::now();
        Db::begin();
        try {
            Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], "member_id = ? AND role_id = ? AND org_unit_id = ? AND revoked_at IS NULL", [$member['id'], $role['id'], $orgId]);
            Db::insert('appointments', [
                'member_id' => $election['heir_member_id'], 'role_id' => $role['id'], 'org_unit_id' => $orgId,
                'appointed_by_member_id' => $member['id'], 'start_at' => $now, 'end_at' => null,
                'term_no' => 1, 'revoked_at' => null, 'note' => '继承命令', 'created_at' => $now,
            ]);
            Db::update('elections', ['is_inherited' => 1, 'inherited_at' => $now], 'id = ?', [$election['id']]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->notify((int) $election['heir_member_id'], '继承命令', "您已依继承程序就任{$election['title']}。", 'Account');
        $this->app->audit('发出继承命令', 'election', $election['title']);
        return $this->ok(['ok' => true]);
    }

    public function inheritRevoke(string $id): Response
    {
        $member = $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (empty($election['is_inherited'])) throw new DomainException('该继承尚未生效。');
        if ((int) $election['incumbent_member_id'] !== (int) $member['id'] && !Auth::isFounder((int) $member['id'])) {
            throw new DomainException('只有原任者可以撤销继承。');
        }
        $roleCode = $election['kind'] === 'PresidentSuccessor' ? 'FOUNDER' : 'VICE_FOUNDER';
        $role = Db::one('SELECT * FROM roles WHERE code = ?', [$roleCode]);
        $orgId = (int) $election['org_unit_id'];
        $now = Support::now();
        Db::begin();
        try {
            Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], "member_id = ? AND role_id = ? AND org_unit_id = ? AND revoked_at IS NULL", [$election['heir_member_id'], $role['id'], $orgId]);
            Db::insert('appointments', [
                'member_id' => $election['incumbent_member_id'], 'role_id' => $role['id'], 'org_unit_id' => $orgId,
                'appointed_by_member_id' => $member['id'], 'start_at' => $now, 'end_at' => null,
                'term_no' => 1, 'revoked_at' => null, 'note' => '撤销继承后复职', 'created_at' => $now,
            ]);
            Db::update('elections', ['is_inherited' => 0, 'inherited_at' => null], 'id = ?', [$election['id']]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->audit('撤销继承', 'election', $election['title']);
        return $this->ok(['ok' => true]);
    }

    private function roleCodeFor(array $election): string
    {
        return match ($election['kind']) {
            'StandingCommittee' => 'STANDING_COMMITTEE_MEMBER',
            'Auditor' => 'AUDITOR',
            'PresidentSuccessor' => 'FOUNDER',
            'ViceSuccessor' => 'VICE_FOUNDER',
            default => 'MEMBER',
        };
    }

    private function dateTime(mixed $value): ?string
    {
        if (!$value) return null;
        $ts = strtotime((string) $value);
        return $ts ? gmdate(Support::DATE_FORMAT, $ts) : null;
    }
}
