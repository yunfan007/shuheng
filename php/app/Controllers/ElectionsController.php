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
        $startAt = $this->dateTime($data['startAt'] ?? null);
        $deadline = $this->dateTime($data['deadline'] ?? null);
        if (!$deadline || $deadline <= Support::now()) throw new DomainException('请选择晚于当前时间的投票截止时间。');
        if ($startAt && $startAt >= $deadline) throw new DomainException('投票开始时间应早于截止时间。');
        if ($year < 2000 || $year > 2100) throw new DomainException('年份不合法。');
        if (Db::exists('elections', 'year = ? AND title = ?', [$year, $title])) throw new DomainException('同年度同名选举已存在。');

        $isSuccession = in_array($kind, ['PresidentSuccessor', 'ViceSuccessor'], true);
        $org = null;
        if ($kind === 'StandingCommittee') {
            $org = Db::one("SELECT * FROM org_units WHERE code = 'ASSEMBLY_STANDING'");
            if (!$org || empty($org['is_active'])) throw new DomainException('常委会尚未设立或已停用。');
        } elseif ($kind === 'Auditor') {
            $org = Db::one("SELECT * FROM org_units WHERE code = 'AUDIT_BOARD'");
            if (!$org || empty($org['is_active'])) throw new DomainException('审计席尚未设立或已停用。');
        } elseif ($isSuccession) {
            $org = Db::one("SELECT * FROM org_units WHERE code = 'BUREAU'");
            if (!$org || empty($org['is_active'])) throw new DomainException('中央工作局尚未设立或已停用。');
        } else {
            $orgId = !empty($data['orgUnitId']) ? (int) $data['orgUnitId'] : 0;
            if (!$orgId) throw new DomainException('其他选举须选择选举机关。');
            $org = Db::one('SELECT * FROM org_units WHERE id = ?', [$orgId]);
            if (!$org || empty($org['is_active'])) throw new DomainException('所选选举机关不存在或已停用。');
            if ($org['selection_mode'] !== 'Elected') throw new DomainException('所选机关不是选举产生的机构。');
        }
        $orgId = (int) $org['id'];
        // 同一机关同一类型不得同时存在两场未结束的选举，否则会产生相互覆盖的任职。
        if (Db::exists('elections', "org_unit_id = ? AND kind = ? AND status NOT IN ('Completed','Cancelled')", [$orgId, $kind])) {
            throw new DomainException("「{$org['name']}」已有未结束的选举。");
        }

        $seatLimit = ($org['seat_limit'] !== null && (int) $org['seat_limit'] > 0) ? (int) $org['seat_limit'] : null;
        $requestedSeat = Support::int($data['seatCount'] ?? 0, 0);
        $requestedTerm = !empty($data['termMonths']) ? (int) $data['termMonths'] : null;
        $requestedMax = !empty($data['maxConsecutiveTerms']) ? (int) $data['maxConsecutiveTerms'] : null;
        $incumbentId = null;

        if ($kind === 'StandingCommittee') {
            $seatCount = 5; $termMonths = 3; $maxTerms = 4;
        } elseif ($kind === 'Auditor') {
            $seatCount = 2; $termMonths = 12; $maxTerms = 2;
        } elseif ($isSuccession) {
            $roleCode = $kind === 'PresidentSuccessor' ? 'FOUNDER' : 'VICE_FOUNDER';
            $now = Support::now();
            $incumbentId = (int) Db::val(
                "SELECT a.member_id FROM appointments a JOIN roles r ON r.id = a.role_id
                 WHERE a.org_unit_id = ? AND r.code = ? AND a.revoked_at IS NULL
                   AND (a.start_at IS NULL OR a.start_at <= ?)
                   AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) LIMIT 1",
                [$orgId, $roleCode, $now, $now]
            );
            if (!$incumbentId) throw new DomainException('该职务当前无人担任，不能发起继承选举。');
            if ($incumbentId !== (int) $member['id']) throw new DomainException('继承选举只能由原任者发起。');
            $seatCount = 1; $termMonths = null; $maxTerms = null;
        } else {
            $seatCount = $requestedSeat > 0 ? $requestedSeat : ($seatLimit ?? 1);
            $termMonths = $requestedTerm ?: ($org['term_months'] ? (int) $org['term_months'] : null);
            $maxTerms = $requestedMax ?: ($org['max_consecutive_terms'] ? (int) $org['max_consecutive_terms'] : null);
        }
        if ($seatCount < 1 || $seatCount > 20) throw new DomainException('应选席位应在 1 至 20 之间。');
        if (!$isSuccession) {
            if ($seatLimit !== null && $seatCount > $seatLimit) {
                throw new DomainException("「{$org['name']}」最多 {$seatLimit} 席，不能设 {$seatCount} 席。");
            }
            if ($org['seat_policy'] === 'Fixed' && $seatLimit !== null && $seatCount !== $seatLimit) {
                throw new DomainException("「{$org['name']}」为固定 {$seatLimit} 席，应选席位不可增减。");
            }
            if ($org['term_months'] && $termMonths !== (int) $org['term_months']) {
                throw new DomainException("「{$org['name']}」每届任期由纲要固定为 {$org['term_months']} 个月。");
            }
            if ($org['max_consecutive_terms'] && $maxTerms !== (int) $org['max_consecutive_terms']) {
                throw new DomainException("「{$org['name']}」最多连任 {$org['max_consecutive_terms']} 届。");
            }
            if ($termMonths !== null && $termMonths <= 0) throw new DomainException('任期月数应为正数。');
            if ($maxTerms !== null && $maxTerms <= 0) throw new DomainException('最多连任届数应为正数。');
        }
        $id = Db::insert('elections', [
            'year' => $year, 'title' => $title, 'kind' => $kind, 'org_unit_id' => $orgId,
            'seat_count' => $seatCount, 'term_months' => $termMonths, 'max_consecutive_terms' => $maxTerms,
            'status' => 'Preparation', 'vote_id' => null, 'start_at' => $startAt,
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
        // 届数按该选举所对应机构的同一职务统计；其他选举应使用机构配置的席位职务，
        // 不能一律拿 MEMBER 职务充数，否则连任上限会失效。
        [$roleCode, $roleOrgId] = $this->roleContext($election);
        $prior = (int) Db::val(
            'SELECT COUNT(*) FROM appointments a JOIN roles r ON r.id = a.role_id
             WHERE a.member_id = ? AND r.code = ? AND a.org_unit_id = ?',
            [$candidate['id'], $roleCode, $roleOrgId]
        );
        if (!empty($election['max_consecutive_terms']) && $prior >= (int) $election['max_consecutive_terms']) {
            throw new DomainException("该会员已达到本机构连续任职届数上限（{$election['max_consecutive_terms']} 届）。");
        }
        $cid = Db::insert('election_candidates', [
            'election_id' => $election['id'], 'member_id' => $candidate['id'], 'is_nominated' => $isNomination ? 1 : 0,
            'vote_count' => 0, 'prior_terms' => $prior, 'platform' => Support::str($this->app->request->input('platform')), 'created_at' => Support::now(),
        ]);
        Db::update('elections', ['status' => 'Candidates'], 'id = ?', [$election['id']]);
        $this->app->audit('增列候选人', 'election', "{$election['title']}：{$candidate['display_name']}");
        return $this->ok(['id' => $cid], 201);
    }

    public function removeCandidate(string $id, string $candidateId): Response
    {
        $member = $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['status'], ['Preparation', 'Candidates'], true)) throw new DomainException('当前不能删改候选人。');
        $candidate = $this->find('election_candidates', (int) $candidateId, '候选人不存在。');
        if ((int) $candidate['election_id'] !== (int) $election['id']) throw new DomainException('该候选人不在本次选举名单中。');
        $isSuccession = in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true);
        $isSelf = (int) $candidate['member_id'] === (int) $member['id'];
        // 候选人可以主动退出；管理员可以调整名单；继承选举只能由原任者调整。
        if ($isSuccession) {
            if ((int) $election['incumbent_member_id'] !== (int) $member['id'] && !$isSelf) {
                throw new DomainException('继承候选人名单只能由原任者或候选人本人调整。');
            }
        } elseif (!$isSelf && !Auth::isAdmin((int) $member['id'])) {
            throw new DomainException('候选人可退出本人候选资格；他人候选资格须由管理员处理。');
        }
        Db::delete('election_candidates', 'id = ? AND election_id = ?', [$candidate['id'], $election['id']]);
        $this->app->audit('删除候选人', 'election', "{$election['title']}：会员 #{$candidate['member_id']}");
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
        if ($eligible === 0) throw new DomainException('该选举范围内没有在册会员。');
        [$candidateRoleCode] = $this->roleContext($election);
        Db::begin();
        try {
            $voteId = Db::insert('votes', [
                'title' => $election['year'] . ' ' . $election['title'],
                'description' => '选举表决：' . $election['title'],
                'type' => 'Election', 'status' => 'Active', 'is_anonymous' => 1,
                'threshold' => $threshold,
                'scope' => $scope, 'org_unit_id' => $orgId, 'role_code' => $candidateRoleCode,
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
        $this->assertActive($member);
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true)) throw new DomainException('该选举不是继承选举。');
        if ((int) $election['incumbent_member_id'] !== (int) $member['id']) throw new DomainException('只有原任者可以发出继承命令。');
        if ($election['status'] !== 'Completed') throw new DomainException('选举尚未结束。');
        if (!$election['heir_member_id']) throw new DomainException('尚未选出继承人。');
        if (!empty($election['is_inherited'])) throw new DomainException('继承命令已发出。');
        $heir = $this->find('members', (int) $election['heir_member_id'], '继承人不存在。');
        if ($heir['status'] !== 'Active') throw new DomainException('继承人已非现任会员，不能继承。');
        $roleCode = $election['kind'] === 'PresidentSuccessor' ? 'FOUNDER' : 'VICE_FOUNDER';
        $role = Db::one('SELECT * FROM roles WHERE code = ?', [$roleCode]);
        if (!$role) throw new DomainException('继承职位尚未配置。');
        $orgId = (int) $election['org_unit_id'];
        $now = Support::now();
        Db::begin();
        try {
            Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], "member_id = ? AND role_id = ? AND org_unit_id = ? AND revoked_at IS NULL", [$member['id'], $role['id'], $orgId]);
            Db::insert('appointments', [
                'member_id' => $heir['id'], 'role_id' => $role['id'], 'org_unit_id' => $orgId,
                'appointed_by_member_id' => $member['id'], 'start_at' => $now, 'end_at' => null,
                'term_no' => 1, 'revoked_at' => null, 'note' => $election['title'] . ' 继承命令', 'created_at' => $now,
            ]);
            // 会长、副会长属于中央工作局机构成员；非机构会员继承后必须补登机构归属。
            Db::update('members', [
                'category' => 'Institutional',
                'org_unit_id' => $heir['org_unit_id'] ?: $orgId,
            ], 'id = ?', [$heir['id']]);
            Db::update('elections', ['is_inherited' => 1, 'inherited_at' => $now, 'result_applied_at' => $now], 'id = ?', [$election['id']]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->notify((int) $election['heir_member_id'], '继承命令已生效', "您已依「{$election['title']}」继承{$role['name']}职位。", 'Vote', 'election', (int) $election['id']);
        $this->app->audit('发出继承命令', 'election', "{$election['title']}：{$heir['display_name']} 继承 {$role['name']}");
        return $this->ok(['ok' => true, 'heir' => $heir['display_name'], 'role' => $role['name']]);
    }

    public function inheritRevoke(string $id): Response
    {
        $member = $this->app->requireMember();
        $election = $this->find('elections', (int) $id, '选举不存在。');
        if (!in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true)) throw new DomainException('该选举不是继承选举。');
        if (empty($election['is_inherited'])) throw new DomainException('该继承尚未生效。');
        // 撤销继承只能由原任者发出；现任继承人不得自行撤销并把职位交回。
        if ((int) $election['incumbent_member_id'] !== (int) $member['id']) {
            throw new DomainException('只有原任者可以撤销继承。');
        }
        $roleCode = $election['kind'] === 'PresidentSuccessor' ? 'FOUNDER' : 'VICE_FOUNDER';
        $role = Db::one('SELECT * FROM roles WHERE code = ?', [$roleCode]);
        if (!$role) throw new DomainException('继承职位尚未配置。');
        $orgId = (int) $election['org_unit_id'];
        $now = Support::now();
        Db::begin();
        try {
            Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], "member_id = ? AND role_id = ? AND org_unit_id = ? AND revoked_at IS NULL", [$election['heir_member_id'], $role['id'], $orgId]);
            Db::insert('appointments', [
                'member_id' => $election['incumbent_member_id'], 'role_id' => $role['id'], 'org_unit_id' => $orgId,
                'appointed_by_member_id' => $member['id'], 'start_at' => $now, 'end_at' => null,
                'term_no' => 1, 'revoked_at' => null, 'note' => $election['title'] . ' 撤销继承复职', 'created_at' => $now,
            ]);
            Db::update('members', [
                'category' => 'Institutional',
                'org_unit_id' => $member['org_unit_id'] ?: $orgId,
            ], 'id = ?', [$member['id']]);
            Db::update('elections', ['is_inherited' => 0, 'inherited_at' => null, 'result_applied_at' => null], 'id = ?', [$election['id']]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        if ($election['heir_member_id'] && (int) $election['heir_member_id'] !== (int) $member['id']) {
            $this->app->notify((int) $election['heir_member_id'], '继承已撤销', "「{$election['title']}」之继承已由原任者撤销，您仍保留于继承候选名单。", 'Vote', 'election', (int) $election['id']);
        }
        $this->app->audit('撤销继承', 'election', $election['title']);
        return $this->ok(['ok' => true]);
    }

    /**
     * 解析本次选举对应机构的职务代码与机关编号，用于统计历届任职。
     */
    private function roleContext(array $election): array
    {
        if ($election['kind'] === 'StandingCommittee') {
            return ['STANDING_COMMITTEE_MEMBER', (int) (Db::val("SELECT id FROM org_units WHERE code = 'ASSEMBLY_STANDING'") ?: $election['org_unit_id'])];
        }
        if ($election['kind'] === 'Auditor') {
            return ['AUDITOR', (int) (Db::val("SELECT id FROM org_units WHERE code = 'AUDIT_BOARD'") ?: $election['org_unit_id'])];
        }
        if ($election['kind'] === 'PresidentSuccessor') {
            return ['FOUNDER', (int) $election['org_unit_id']];
        }
        if ($election['kind'] === 'ViceSuccessor') {
            return ['VICE_FOUNDER', (int) $election['org_unit_id']];
        }
        $org = $election['org_unit_id'] ? Db::one('SELECT * FROM org_units WHERE id = ?', [(int) $election['org_unit_id']]) : null;
        return [$org ? (\Shuheng\OrgRules::seatRoleCodes($org)[0] ?? 'MEMBER') : 'MEMBER', (int) ($election['org_unit_id'] ?? 0)];
    }

    private function dateTime(mixed $value): ?string
    {
        if (!$value) return null;
        $ts = strtotime((string) $value);
        return $ts ? gmdate(Support::DATE_FORMAT, $ts) : null;
    }
}
