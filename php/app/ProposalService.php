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
            if ($proposal['type'] === 'Sanction' && $proposal['target_member_id']) {
                if ($proposal['target_sanction'] === 'Expulsion') {
                    // 除名表决未通过：仅解除因本案形成的临时封禁，不覆盖其他处分。
                    Db::update('members', ['status' => 'Active'], 'id = ? AND status = ?', [(int) $proposal['target_member_id'], 'Banned']);
                }
                App::$current?->notify((int) $proposal['target_member_id'], '全体会员表决结果',
                    '关于您的处罚提案未通过：' . ($result['summary'] ?? ''), 'Vote', 'proposal', $proposalId);
            }
            Db::update('proposals', ['status' => 'Rejected', 'decided_at' => Support::now()], 'id = ?', [$proposalId]);
            return;
        }
        $targetId = $proposal['target_member_id'] ? (int) $proposal['target_member_id'] : 0;
        if ($targetId && $proposal['type'] === 'Sanction') {
            $status = $proposal['target_sanction'] === 'Expulsion' ? 'Expelled' : 'Suspended';
            Db::update('members', ['status' => $status], 'id = ?', [$targetId]);
            if ($status === 'Expelled') {
                // 正式除名时同步终止全部在任职务，避免已除名者继续占用机关席位。
                $now = Support::now();
                Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], 'member_id = ? AND revoked_at IS NULL', [$targetId]);
            }
            App::$current?->notify($targetId, '全体会员表决结果',
                '关于您的处罚提案已通过：' . ($result['summary'] ?? ''), 'Vote', 'proposal', $proposalId);
        } elseif ($targetId && $proposal['type'] === 'Recall') {
            // 罢免是解除职务，不附带停权；停权须由纪律程序另行作出。
            $now = Support::now();
            Db::update('appointments', ['revoked_at' => $now, 'end_at' => $now], 'member_id = ? AND revoked_at IS NULL', [$targetId]);
            App::$current?->notify($targetId, '罢免决定', '依提案表决结果，您的现任职务已被解除。', 'Account');
        }
        Db::update('proposals', ['status' => 'Adopted', 'decided_at' => Support::now()], 'id = ?', [$proposalId]);
    }
}
