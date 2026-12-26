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
use Shuheng\VoteRules;

/**
 * 表决。全体会员大会以线上全员投票行使选举、驳回、创制、协赞四权；
 * 普通会员和护航人员同样计入应投票基数。选举表决结束后由 ElectionService 写任职。
 */
final class VotesController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $where = ['1=1'];
        $params = [];
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'v.status = ?'; $params[] = $status; }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('votes v', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT v.*, (SELECT COUNT(*) FROM vote_ballots b WHERE b.vote_id = v.id) AS cast
             FROM votes v WHERE {$sqlWhere} ORDER BY v.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['status_label'] = Labels::of($row['status']);
            $row['my_option_id'] = Db::val('SELECT option_id FROM vote_ballots WHERE vote_id = ? AND member_id = ?', [$row['id'], $member['id']]);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $vote = $this->find('votes', (int) $id, '表决不存在。');
        if ($vote['status'] === 'Active' && $vote['deadline'] !== '' && $vote['deadline'] <= Support::now()) {
            $this->closeInternal($vote, null);
            $vote = $this->find('votes', (int) $id, '表决不存在。');
        }
        $options = Db::all(
            'SELECT o.*, (SELECT COUNT(*) FROM vote_ballots b WHERE b.vote_id = o.vote_id AND b.option_id = o.id) AS count
             FROM vote_options o WHERE o.vote_id = ? ORDER BY o.sort_order, o.id',
            [$vote['id']]
        );
        $eligible = $vote['status'] === 'Active' ? Auth::eligibleIds($vote) : [];
        $eligibleCount = count($eligible) ?: (int) $vote['total_eligible'];
        $vote['options'] = $options;
        $vote['eligible_count'] = $eligibleCount;
        $vote['total_eligible'] = (int) $vote['total_eligible'] ?: $eligibleCount;
        $vote['cast'] = array_sum(array_map(fn ($o) => (int) $o['count'], $options));
        $vote['my_option_id'] = Db::val('SELECT option_id FROM vote_ballots WHERE vote_id = ? AND member_id = ?', [$vote['id'], $member['id']]);
        $vote['can_vote'] = $vote['status'] === 'Active'
            && in_array((int) $member['id'], $eligible, true)
            && $vote['my_option_id'] === null;
        $vote['status_label'] = Labels::of($vote['status']);
        return $this->ok($vote);
    }

    public function store(): Response
    {
        $member = $this->app->requireAdmin();
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        $type = Support::str($data['type'] ?? 'Assembly');
        $scope = Support::str($data['scope'] ?? 'AllMembers');
        $threshold = Support::str($data['threshold'] ?? 'SimpleMajority');
        $deadline = $this->dateTime($data['deadline'] ?? null);
        if ($title === '') throw new DomainException('表决题目不可为空。');
        if (!$deadline) {
            $hours = max(1, min(720, (int) Db::val('SELECT value FROM settings WHERE key = ?', ['vote.default_hours'])));
            $deadline = Support::afterMinutes(($hours > 0 ? $hours : 72) * 60);
        }
        if (!in_array($type, ['Assembly', 'OrgUnit', 'Recall', 'Assent', 'Confidence', 'Proposal'], true)) {
            throw new DomainException('表决类型无效；选举须从选举模块发起。');
        }
        if ($deadline <= Support::now()) throw new DomainException('截止时间应晚于当前时间。');
        if (!in_array($threshold, ['SimpleMajority', 'TwoThirds', 'Unanimous'], true)) throw new DomainException('表决门槛无效。');
        if (!in_array($scope, ['AllMembers', 'OrgUnit', 'OrgUnitTree', 'RoleCode'], true)) throw new DomainException('投票范围无效。');
        if ($type === 'Assembly' && $scope !== 'AllMembers') throw new DomainException('全体会员大会表决必须是线上全员投票。');
        $orgId = !empty($data['orgUnitId']) ? (int) $data['orgUnitId'] : null;
        $roleCode = Support::str($data['roleCode'] ?? '');
        if ($scope === 'AllMembers' && $orgId !== null) throw new DomainException('全员投票不隶属于某一机关。');
        if (in_array($scope, ['OrgUnit', 'OrgUnitTree'], true) && !$orgId) throw new DomainException('请选择投票机关。');
        if ($scope === 'RoleCode' && $roleCode === '') throw new DomainException('请选择投票职务。');
        $quorum = Support::float($data['quorumRatio'] ?? 0, 0);
        if ($quorum < 0 || $quorum > 1) throw new DomainException('法定人数比例应在 0 至 1 之间。');
        if (in_array($scope, ['OrgUnit', 'OrgUnitTree'], true)) {
            $org = Db::one('SELECT * FROM org_units WHERE id = ? AND is_active = 1', [$orgId]);
            if (!$org || in_array($org['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) {
                throw new DomainException('请选择有效的常设业务机关；大会、常委会与审计席请使用全员投票。');
            }
        }
        if ($scope === 'RoleCode' && !Db::exists('roles', 'code = ?', [$roleCode])) {
            throw new DomainException('请选择有效的投票职务范围。');
        }
        $totalEligible = count(Auth::eligibleIds(['scope' => $scope, 'org_unit_id' => $orgId, 'role_code' => $roleCode]));
        if ($totalEligible === 0) throw new DomainException('该投票范围内没有在册会员，无法发起表决。');
        $options = $data['options'] ?? null;
        if (!is_array($options) || !$options) {
            $options = [['text' => '赞成', 'value' => 'yes'], ['text' => '反对', 'value' => 'no'], ['text' => '弃权', 'value' => 'abstain']];
        }
        if (count($options) > 20) throw new DomainException('表决选项最多二十项。');
        $cleanOptions = [];
        foreach ($options as $option) {
            if (!is_array($option)) throw new DomainException('表决选项格式不正确。');
            $text = Support::str($option['text'] ?? '');
            $value = Support::str($option['value'] ?? '');
            if ($text === '' || $value === '') throw new DomainException('表决选项的名称与取值不可为空。');
            $cleanOptions[] = ['text' => $text, 'value' => $value];
        }
        $voteId = Db::transaction(function () use ($title, $data, $type, $scope, $threshold, $member, $deadline, $orgId, $roleCode, $quorum, $totalEligible, $cleanOptions) {
            $voteId = Db::insert('votes', [
                'title' => $title, 'description' => Support::str($data['description'] ?? ''), 'type' => $type,
                'status' => 'Active', 'is_anonymous' => Support::bool($data['isAnonymous'] ?? false) ? 1 : 0,
                'threshold' => $threshold, 'scope' => $scope, 'org_unit_id' => $orgId, 'role_code' => $roleCode,
                'quorum_ratio' => $quorum, 'initiated_by_member_id' => $member['id'], 'deadline' => $deadline,
                'closed_at' => null, 'related_type' => '', 'related_id' => null,
                'total_eligible' => $totalEligible, 'result_summary' => '', 'created_at' => Support::now(),
            ]);
            foreach ($cleanOptions as $i => $option) {
                Db::insert('vote_options', [
                    'vote_id' => $voteId, 'text' => $option['text'], 'value' => $option['value'],
                    'sort_order' => $i + 1, 'created_at' => Support::now(),
                ]);
            }
            return $voteId;
        });
        $this->app->audit('发起表决', 'vote', $title);
        return $this->ok(['id' => $voteId], 201);
    }

    public function ballot(string $id): Response
    {
        $member = $this->app->requireMember();
        $vote = $this->find('votes', (int) $id, '表决不存在。');
        if ($vote['status'] !== 'Active') throw new DomainException('表决已结束，不能投票。');
        if ($vote['deadline'] !== '' && $vote['deadline'] <= Support::now()) throw new DomainException('表决已截止。');
        if (!in_array((int) $member['id'], Auth::eligibleIds($vote), true)) throw new DomainException('您不在本次表决的投票范围之内。');
        if (Db::exists('vote_ballots', 'vote_id = ? AND member_id = ?', [$vote['id'], $member['id']])) {
            throw new DomainException('您已投出选票，不可重复投票。');
        }
        $optionId = $this->app->request->int('optionId', 0);
        $option = Db::one('SELECT * FROM vote_options WHERE id = ? AND vote_id = ?', [$optionId, $vote['id']]);
        if (!$option) throw new DomainException('选项不存在。');
        Db::insert('vote_ballots', [
            'vote_id' => $vote['id'], 'member_id' => $member['id'], 'option_id' => $optionId,
            'cast_at' => Support::now(), 'created_at' => Support::now(),
        ]);
        $this->app->audit('投出选票', 'vote', "表决 #{$vote['id']}；选项 {$option['text']}");
        return $this->ok(['ok' => true]);
    }

    public function close(string $id): Response
    {
        $member = $this->app->requireAdmin();
        $vote = $this->find('votes', (int) $id, '表决不存在。');
        if ($vote['status'] !== 'Active') throw new DomainException('只有进行中的表决可以结束。');
        $result = $this->closeInternal($vote, $member);
        if ($result === null) throw new DomainException('只有进行中的表决可以结束。');
        return $this->ok(['ok' => true]);
    }

    public function cancel(string $id): Response
    {
        $this->app->requireAdmin();
        $vote = $this->find('votes', (int) $id, '表决不存在。');
        if (!in_array($vote['status'], ['Draft', 'Active'], true)) throw new DomainException('该表决不能撤销。');
        Db::update('votes', ['status' => 'Cancelled', 'closed_at' => Support::now(), 'result_summary' => '表决已撤销。'], 'id = ?', [$vote['id']]);
        if ($vote['related_type'] === 'election' && $vote['related_id']) {
            Db::update('elections', ['status' => 'Cancelled'], 'id = ?', [$vote['related_id']]);
        }
        if ($vote['related_type'] === 'proposal' && $vote['related_id']) {
            Db::update('proposals', ['status' => 'Review', 'vote_id' => null],
                'id = ? AND status = ?', [$vote['related_id'], 'Voting']);
        }
        if ($vote['related_type'] === 'discipline' && $vote['related_id']) {
            $case = Db::one('SELECT * FROM discipline_cases WHERE id = ?', [$vote['related_id']]);
            if ($case && $case['status'] === 'Decided') {
                // 仅当被诉人正处于“除名表决待决”的临时封禁状态时才恢复在册，
                // 避免误把因其他案件停权或除名的会员一并激活。
                $subjectStatus = (string) Db::val('SELECT status FROM members WHERE id = ?', [$case['subject_member_id']]);
                if ($subjectStatus === 'Banned') {
                    Db::update('members', ['status' => 'Active'], 'id = ?', [$case['subject_member_id']]);
                }
                Db::update('discipline_cases', [
                    'status' => 'Closed', 'sanction_type' => 'None',
                    'decision' => trim((string) $case['decision'] . '；除名表决已撤销，处分不执行'),
                ], 'id = ?', [$case['id']]);
            }
        }
        $this->app->audit('撤销表决', 'vote', $vote['title']);
        return $this->ok(['ok' => true]);
    }

    /** 结束并计票；$actor 为 null 表示系统自动到期开票。返回 null 表示该表决已被其他请求结束。 */
    public function closeInternal(array $vote, ?array $actor): ?array
    {
        // 自动到期开票与管理员手动结束可能同时发生：先以状态条件抢占结束权，
        // 只有成功把 Active 改为 Closed 的请求才继续计票与落地结果，避免重复执行选举/提案/处分终局。
        return Db::transaction(function () use ($vote, $actor) {
            $changed = Db::update('votes', [
                'status' => 'Closed', 'closed_at' => Support::now(),
            ], "id = ? AND status = 'Active'", [$vote['id']]);
            if ($changed !== 1) return null;

            $options = Db::all('SELECT * FROM vote_options WHERE vote_id = ? ORDER BY sort_order, id', [$vote['id']]);
            $counts = [];
            foreach ($options as $option) {
                $counts[$option['id']] = (int) Db::val('SELECT COUNT(*) FROM vote_ballots WHERE vote_id = ? AND option_id = ?', [$vote['id'], $option['id']]);
            }
            // 表决开启后若有会员离开，仍保留开启时的选民快照，
            // 避免已投票数超过应投票人数；只有当前选民规模确实增长时，
            // 才把新增的合格选民计入。
            $eligible = max((int) $vote['total_eligible'], count(Auth::eligibleIds($vote)));
            if ($vote['type'] === 'Election' || $vote['related_type'] === 'election') {
                $approve = array_sum($counts);
                $result = VoteRules::tally($eligible, ['yes' => $approve, 'no' => 0, 'abstain' => 0], $vote['threshold'], (float) $vote['quorum_ratio']);
            } else {
                $yes = 0; $no = 0; $abstain = 0;
                foreach ($options as $option) {
                    $value = $option['value'];
                    if ($value === 'yes' || $value === 'Approve') $yes += $counts[$option['id']];
                    elseif ($value === 'no' || $value === 'Reject') $no += $counts[$option['id']];
                    else $abstain += $counts[$option['id']];
                }
                $result = VoteRules::tally($eligible, ['yes' => $yes, 'no' => $no, 'abstain' => $abstain], $vote['threshold'], (float) $vote['quorum_ratio']);
            }
            Db::update('votes', ['result_summary' => $result['summary']], 'id = ?', [$vote['id']]);
            if ($vote['related_type'] === 'election' && $vote['related_id']) {
                ElectionService::finalize((int) $vote['related_id'], $counts, $result);
            } elseif ($vote['related_type'] === 'proposal' && $vote['related_id']) {
                \Shuheng\ProposalService::finalize((int) $vote['related_id'], $result);
            } elseif ($vote['related_type'] === 'discipline' && $vote['related_id']) {
                // 除名表决：通过才正式除名；未通过则恢复在册，案件保持已决定但处分不执行。
                $case = Db::one('SELECT * FROM discipline_cases WHERE id = ?', [$vote['related_id']]);
                if ($case && $result['passed']) {
                    $now = Support::now();
                    Db::update('members', ['status' => 'Expelled'], 'id = ?', [$case['subject_member_id']]);
                    // 正式除名后同步终止全部在任职务，避免已除名者仍占用机关席位。
                    Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now],
                        'member_id = ? AND revoked_at IS NULL', [$case['subject_member_id']]);
                    Db::update('discipline_cases', ['sanction_type' => 'Expulsion', 'decision' => trim($case['decision'] . '；全员表决通过，正式除名'), 'status' => 'Closed'], 'id = ?', [$case['id']]);
                } elseif ($case) {
                    $subjectStatus = (string) Db::val('SELECT status FROM members WHERE id = ?', [$case['subject_member_id']]);
                    // 只解除本案造成的临时封禁，不覆盖其他纪律案件或程序形成的停权、除名状态。
                    if ($subjectStatus === 'Banned') {
                        Db::update('members', ['status' => 'Active'], 'id = ?', [$case['subject_member_id']]);
                    }
                    Db::update('discipline_cases', ['decision' => trim($case['decision'] . '；除名表决未通过，恢复在册'), 'status' => 'Closed'], 'id = ?', [$case['id']]);
                }
            }
            $this->app->audit('结束表决并计票', 'vote', $vote['title'] . '；' . $result['summary'], $actor['id'] ?? null);
            return $result;
        });
    }

    private function dateTime(mixed $value): ?string
    {
        if (!$value) return null;
        $ts = strtotime((string) $value);
        return $ts ? gmdate(Support::DATE_FORMAT, $ts) : null;
    }
}
