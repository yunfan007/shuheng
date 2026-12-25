<?php
declare(strict_types=1);

namespace Shuheng;

/** 提案表决结束后的落地：通过则执行处分/罢免，未通过则记为否决。 */
final class ProposalService
{
    public static function finalize(int $proposalId, array $result): void
    {
        $proposal = Db::one('SELECT * FROM proposals WHERE id = ?', [$proposalId]);
        if (!$proposal || !in_array($proposal['status'], ['Voting', 'Review'], true)) return;
        if (empty($result['passed'])) {
            if ($proposal['type'] === 'Sanction' && $proposal['target_sanction'] === 'Expulsion' && $proposal['target_member_id']) {
                Db::update('members', ['status' => 'Active'], 'id = ? AND status = ?', [(int) $proposal['target_member_id'], 'Banned']);
            }
            Db::update('proposals', ['status' => 'Rejected', 'decided_at' => Support::now()], 'id = ?', [$proposalId]);
            return;
        }
        $targetId = $proposal['target_member_id'] ? (int) $proposal['target_member_id'] : 0;
        if ($targetId && $proposal['type'] === 'Sanction') {
            $status = $proposal['target_sanction'] === 'Expulsion' ? 'Expelled' : 'Suspended';
            Db::update('members', ['status' => $status], 'id = ?', [$targetId]);
        } elseif ($targetId && $proposal['type'] === 'Recall') {
            // 罢免是解除职务，不附带停权；停权须由纪律程序另行作出。
            Db::update('appointments', ['revoked_at' => Support::now(), 'end_at' => Support::now()], 'member_id = ? AND revoked_at IS NULL', [$targetId]);
            (new App())->notify($targetId, '罢免决定', '依提案表决结果，您的现任职务已被解除。', 'Account');
        }
        Db::update('proposals', ['status' => 'Adopted', 'decided_at' => Support::now()], 'id = ?', [$proposalId]);
    }
}
