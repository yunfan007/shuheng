<?php
declare(strict_types=1);

namespace Shuheng;

/**
 * 选举结果落地。投票控制器只负责计票；本服务负责把当选人写成任职、
 * 处理会长/副会长继承，并保留候选人得票与届次。
 */
final class ElectionService
{
    public static function finalize(int $electionId, array $countsByOption, array $voteResult): void
    {
        $election = Db::one('SELECT * FROM elections WHERE id = ?', [$electionId]);
        if (!$election || !in_array($election['status'], ['Voting', 'Completed'], true)) return;

        $options = Db::all('SELECT * FROM vote_options WHERE vote_id = ?', [$election['vote_id']]);
        $optionToCandidate = [];
        foreach ($options as $option) {
            if (str_starts_with((string) $option['value'], 'candidate:')) {
                $optionToCandidate[(int) $option['id']] = (int) substr($option['value'], 10);
            }
        }
        $candidates = Db::all(
            'SELECT c.*, m.display_name AS name, m.handle FROM election_candidates c JOIN members m ON m.id = c.member_id WHERE c.election_id = ?',
            [$electionId]
        );
        $byId = [];
        foreach ($candidates as $candidate) $byId[(int) $candidate['id']] = $candidate;

        $results = [];
        foreach ($optionToCandidate as $optionId => $candidateId) {
            $candidate = $byId[$candidateId] ?? null;
            if (!$candidate) continue;
            $votes = (int) ($countsByOption[$optionId] ?? 0);
            $results[] = [
                'candidateId' => $candidateId, 'memberId' => (int) $candidate['member_id'],
                'name' => $candidate['name'], 'handle' => $candidate['handle'], 'votes' => $votes,
            ];
            Db::update('election_candidates', ['vote_count' => $votes], 'id = ?', [$candidateId]);
        }
        usort($results, fn ($a, $b) => [$b['votes'], $a['candidateId']] <=> [$a['votes'], $b['candidateId']]);
        $seatCount = max(1, (int) $election['seat_count']);
        $winners = array_slice($results, 0, $seatCount);
        $tieAtCutoff = count($results) > $seatCount
            && (int) $results[$seatCount - 1]['votes'] === (int) $results[$seatCount]['votes'];

        // 未达到法定人数或当选临界线同票都不是最终结果；
        // 保留候选人、清除旧表决结果并留下重新投票窗口，
        // 以完成纲要要求的第二轮投票。
        if (empty($voteResult['quorumMet']) || $tieAtCutoff) {
            $rerunBy = Support::afterMinutes($tieAtCutoff ? 7 * 24 * 60 : 15 * 24 * 60);
            $payload = [
                'result' => $results, 'winners' => [], 'tally' => $voteResult,
                'tieAtCutoff' => $tieAtCutoff, 'rerunBy' => $rerunBy,
                'finalizedAt' => Support::now(),
            ];
            Db::update('elections', [
                'status' => 'Candidates', 'vote_id' => null,
                'deadline' => $rerunBy, 'result_json' => Support::encodeJson($payload),
                'result_applied_at' => null,
            ], 'id = ?', [$electionId]);
            $summary = $tieAtCutoff
                ? "第 {$seatCount} 席出现同票，须在七日内另行复选，本次不作任命。"
                : '未达最低有效投票人数，选举无效，须在十五日内重行投票。';
            if (!empty($election['vote_id'])) {
                Db::update('votes', ['result_summary' => $summary], 'id = ?', [$election['vote_id']]);
            }
            return;
        }
        $payload = ['result' => $results, 'winners' => $winners, 'tally' => $voteResult, 'finalizedAt' => Support::now()];
        Db::update('elections', [
            'status' => 'Completed', 'result_json' => Support::encodeJson($payload), 'result_applied_at' => null,
        ], 'id = ?', [$electionId]);

        if (!$winners) return;

        if (in_array($election['kind'], ['PresidentSuccessor', 'ViceSuccessor'], true)) {
            $heir = $winners[0]['memberId'] ?? null;
            Db::update('elections', ['heir_member_id' => $heir], 'id = ?', [$electionId]);
            if ($heir) {
                $incumbent = $election['incumbent_member_id'] ? (int) $election['incumbent_member_id'] : null;
                if ($incumbent) (new App())->notify($incumbent, '继承选举已产生继承人', '继承人：' . ($winners[0]['name'] ?? '') . '。请依纲要发出继承命令。', 'Vote', 'election', $electionId);
                (new App())->notify((int) $heir, '继承选举结果', '您已被选为继承人；须待原任者发出继承命令后职务方发生移转。', 'Vote', 'election', $electionId);
            }
            return;
        }

        $orgId = $election['org_unit_id'] ? (int) $election['org_unit_id'] : null;
        if (!$orgId) {
            $orgId = match ($election['kind']) {
                'StandingCommittee' => (int) Db::val("SELECT id FROM org_units WHERE code = 'ASSEMBLY_STANDING'"),
                'Auditor' => (int) Db::val("SELECT id FROM org_units WHERE code = 'AUDIT_BOARD'"),
                default => 0,
            };
        }
        $unit = $orgId ? Db::one('SELECT * FROM org_units WHERE id = ?', [$orgId]) : null;
        if (!$unit) return;
        $roleCode = match ($election['kind']) {
            'StandingCommittee' => 'STANDING_COMMITTEE_MEMBER',
            'Auditor' => 'AUDITOR',
            default => (OrgRules::seatRoleCodes($unit)[0] ?? 'MEMBER'),
        };
        $role = Db::one('SELECT * FROM roles WHERE code = ?', [$roleCode]);
        if (!$role) return;
        $now = Support::now();
        $termMonths = $election['term_months'] ? (int) $election['term_months'] : ($unit['term_months'] ? (int) $unit['term_months'] : null);
        $endAt = $termMonths ? (new \DateTimeImmutable("+{$termMonths} months", new \DateTimeZone('UTC')))->format(Support::DATE_FORMAT) : null;

        // 使用可感知嵌套的事务封装：开票入口本身可能已在外层事务中（如 VotesController 抢占结束权后），
        // 若这里手动 begin/commit，会把外层事务提前提交，破坏“计票 + 任职落地 + 审计”的原子性。
        Db::transaction(function () use ($electionId, $winners, $orgId, $role, $now, $endAt, $election) {
            // 新一届产生后，原同职任职转为历史；不删除记录，便于审计连任届数。
            Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], "org_unit_id = ? AND role_id = ? AND revoked_at IS NULL", [$orgId, $role['id']]);
            foreach ($winners as $winner) {
                $prior = (int) Db::val('SELECT COUNT(*) FROM appointments WHERE member_id = ? AND role_id = ? AND org_unit_id = ?', [$winner['memberId'], $role['id'], $orgId]);
                Db::insert('appointments', [
                    'member_id' => $winner['memberId'], 'role_id' => $role['id'], 'org_unit_id' => $orgId,
                    'appointed_by_member_id' => null, 'start_at' => $now, 'end_at' => $endAt,
                    'term_no' => $prior + 1, 'revoked_at' => null, 'note' => '选举产生', 'created_at' => $now,
                ]);
                // 当选即成为该选举机关的机构成员；若已有主工作机关则保留原归属，
                // 避免一次兼任选举抹掉原单位（与 ASP.NET 版一致）。
                $winnerMember = Db::one('SELECT category, org_unit_id FROM members WHERE id = ?', [$winner['memberId']]);
                if ($winnerMember) {
                    Db::update('members', [
                        'category' => 'Institutional',
                        'org_unit_id' => $winnerMember['org_unit_id'] ?: $orgId,
                    ], 'id = ?', [$winner['memberId']]);
                }
                (new App())->notify($winner['memberId'], '选举结果', "您已当选{$election['title']}，任期自即日起。", 'Vote', 'election', $electionId);
            }
            Db::update('elections', ['result_applied_at' => $now], 'id = ?', [$electionId]);
        });
    }

    public static function canBeCandidate(array $member): ?string
    {
        if ($member['status'] !== 'Active') return '只有在册会员可成为候选人。';
        $joined = strtotime((string) $member['joined_at']) ?: 0;
        if ($joined > strtotime('-6 months')) return '候选人须入会满六个月。';
        $recent = Db::count(
            'discipline_cases',
            "subject_member_id = ? AND decided_at != '' AND decided_at > ? AND sanction_type NOT IN ('', 'None')",
            [$member['id'], date(Support::DATE_FORMAT, strtotime('-6 months'))]
        );
        if ($recent > 0) return '最近六个月内有生效违规记录者不得成为候选人。';
        return null;
    }
}
