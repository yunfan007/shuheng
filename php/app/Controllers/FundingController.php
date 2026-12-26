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
 * 资金申请：机关初审 → 工委会审议 → 工作局核准 → 拨付。
 * 四级岗位分离，申请人不得参与任何一级审批或付款；任一环节驳回即终止。
 */
final class FundingController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'mine');
        if (!in_array($scope, ['mine', 'all'], true)) $scope = 'mine';
        $where = ['1=1'];
        $params = [];
        $viewer = (int) $member['id'];
        if ($scope === 'mine') { $where[] = 'f.applicant_member_id = ?'; $params[] = $viewer; }
        elseif (!$this->central($viewer)) {
            // “全部”指有权经办的范围，不能让某工作团的管理员查看其他机关的资金明细。
            $managed = Auth::managedScope($viewer);
            $in = implode(',', array_fill(0, count($managed), '?')) ?: 'NULL';
            $where[] = "(f.applicant_member_id = ? OR f.org_unit_id IN ({$in}))";
            $params = [$viewer, ...$managed];
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'f.status = ?'; $params[] = $status; }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('funding_requests f', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT f.*, o.name AS org_unit, m.display_name AS applicant FROM funding_requests f
             LEFT JOIN org_units o ON o.id = f.org_unit_id JOIN members m ON m.id = f.applicant_member_id
             WHERE {$sqlWhere} ORDER BY f.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) $row['status_label'] = Labels::of($row['status']);
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canView($funding, $member)) throw new \Shuheng\ForbiddenException('无权查看该资金申请。');
        $funding['org_unit'] = $this->orgName((int) $funding['org_unit_id']);
        $funding['applicant'] = $this->memberName((int) $funding['applicant_member_id']);
        $funding['status_label'] = Labels::of($funding['status']);
        $items = Support::decodeJson($funding['items_json'] ?? '[]', []);
        foreach ($items as &$item) {
            $item['unit_price'] = (float) ($item['unitPrice'] ?? 0);
            $item['subtotal'] = round($item['unit_price'] * (float) ($item['quantity'] ?? 0), 2);
        }
        $funding['items'] = $items;
        $funding['can_org_approve'] = $this->canOrgApprove($funding, $member);
        $funding['can_committee_approve'] = $this->canCommitteeApprove($funding, $member);
        $funding['can_bureau_approve'] = $this->canBureauApprove($funding, $member);
        $funding['can_pay'] = $this->canPay($funding, $member);
        $funding['can_withdraw'] = ((int) $funding['applicant_member_id'] === (int) $member['id'] || Auth::isFounder((int) $member['id']))
            && in_array($funding['status'], ['Submitted', 'OrgApproved', 'CommitteeApproved'], true);
        return $this->ok($funding);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $org = $this->requireOrg(Support::int($data['orgUnitId'] ?? 0));
        if (!$org['is_active']) throw new DomainException('所属机关已停用。');
        if (in_array($org['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) throw new DomainException('请选择常设业务机关。');
        if (!Auth::canManage((int) $member['id'], (int) $org['id'])) throw new \Shuheng\ForbiddenException('仅本机关管理员可提出资金申请。');
        $purpose = Support::str($data['purpose'] ?? '');
        if ($purpose === '') throw new DomainException('资金用途不能为空。');
        $amount = Support::float($data['amount'] ?? 0);
        if (!is_finite($amount) || $amount <= 0 || $amount > 10_000_000 || $amount !== round($amount, 2)) {
            throw new DomainException('申请金额应为正数，最多两位小数且不得超过一千万元。');
        }
        $items = $data['items'] ?? [];
        if (!is_array($items) || !array_is_list($items) || count($items) > 100) throw new DomainException('费用明细须为不超过 100 项的列表。');
        $clean = [];
        foreach ($items as $item) {
            if (!is_array($item) || !is_string($item['item'] ?? null) || trim($item['item']) === '') throw new DomainException('明细项目不可为空。');
            $price = Support::float($item['unitPrice'] ?? null, -1);
            $qty = Support::float($item['quantity'] ?? null);
            if ($price < 0 || $qty <= 0 || !is_finite($price * $qty)) throw new DomainException('明细单价不可为负，数量应大于零。');
            $clean[] = ['item' => trim($item['item']), 'unitPrice' => $price, 'quantity' => $qty, 'subtotal' => round($price * $qty, 2)];
        }
        if ($clean && round(array_sum(array_column($clean, 'subtotal')), 2) !== $amount) {
            throw new DomainException('费用明细小计之和与申请金额不符。');
        }
        $code = Sequence::next('FIN', (int) date('Y'));
        $id = Db::insert('funding_requests', [
            'code' => $code, 'applicant_member_id' => $member['id'], 'org_unit_id' => $org['id'],
            'purpose' => $purpose, 'amount' => $amount, 'amount_in_words' => Support::moneyWords($amount),
            'items_json' => Support::encodeJson($clean), 'basis' => Support::str($data['basis'] ?? ''),
            'status' => 'Submitted', 'org_opinion' => '', 'committee_opinion' => '', 'bureau_opinion' => '',
            'payment_method' => '', 'paid_at' => '', 'paid_by' => '', 'updated_at' => Support::now(), 'created_at' => Support::now(),
        ]);
        $this->app->notifyOrgAdmins((int) $org['id'], '新资金申请待初审：' . $purpose, '金额 ' . $amount . ' 元，编号 ' . $code, 'Funding', 'funding', $id);
        $this->app->audit('提交资金申请', 'funding', "{$code} {$amount}");
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function orgApprove(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canOrgApprove($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能进行机关初审。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $opinion = Support::str($this->app->request->input('opinion', ''));
        $this->transition($funding, [
            'status' => $approve ? 'OrgApproved' : 'Rejected', 'org_opinion' => $opinion,
        ], $approve ? '机关初审通过' : '机关初审驳回', $opinion);
        if ($approve) {
            $this->notifyRoles(['COMMITTEE_MEMBER', 'FOUNDER'], '资金申请待工委会审议：' . $funding['purpose'],
                '编号 ' . $funding['code'] . '，金额 ' . $funding['amount'] . ' 元，机关初审已通过。', (int) $funding['id'], (int) $funding['applicant_member_id']);
        }
        return $this->ok(['ok' => true]);
    }

    public function committeeApprove(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canCommitteeApprove($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能进行工委会审议。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $opinion = Support::str($this->app->request->input('opinion', ''));
        $this->transition($funding, [
            'status' => $approve ? 'CommitteeApproved' : 'Rejected', 'committee_opinion' => $opinion,
        ], $approve ? '工委会审议通过' : '工委会驳回', $opinion);
        if ($approve) {
            $this->notifyRoles(['BUREAU_STAFF', 'VICE_FOUNDER', 'FOUNDER'], '资金申请待工作局核准：' . $funding['purpose'],
                '编号 ' . $funding['code'] . '，金额 ' . $funding['amount'] . ' 元，工委会审议已通过。', (int) $funding['id'], (int) $funding['applicant_member_id']);
        }
        return $this->ok(['ok' => true]);
    }

    public function bureauApprove(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canBureauApprove($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能进行工作局核准。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $opinion = Support::str($this->app->request->input('opinion', ''));
        $this->transition($funding, [
            'status' => $approve ? 'Approved' : 'Rejected', 'bureau_opinion' => $opinion,
        ], $approve ? '工作局核准' : '工作局不予核准', $opinion);
        if ($approve) {
            $this->notifyRoles(['BUREAU_STAFF', 'VICE_FOUNDER', 'FOUNDER'], '资金申请已核准待拨付：' . $funding['purpose'],
                '编号 ' . $funding['code'] . '，金额 ' . $funding['amount'] . ' 元，请登记拨付。', (int) $funding['id'], (int) $funding['applicant_member_id']);
        }
        return $this->ok(['ok' => true]);
    }

    public function pay(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canPay($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能登记拨付。');
        $method = Support::str($this->app->request->input('method', '银行转账')) ?: '银行转账';
        // 经办人取自登录身份，不能接受客户端代填；审计日志同时记录不可更改的会员编号。
        $paidBy = $member['display_name'];
        $this->transition($funding, [
            'status' => 'Paid', 'payment_method' => $method, 'paid_at' => Support::now(),
            'paid_by' => $paidBy,
        ], '资金已拨付', $method . '，经办 ' . $paidBy);
        return $this->ok(['ok' => true]);
    }

    public function withdraw(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if ((int) $funding['applicant_member_id'] !== (int) $member['id'] && !Auth::isFounder((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('仅申请人或会长可撤回资金申请。');
        }
        if (!in_array($funding['status'], ['Submitted', 'OrgApproved', 'CommitteeApproved'], true)) {
            throw new DomainException('仅审批中的资金申请可撤回；已核准或已拨付者不得撤回。');
        }
        $this->transition($funding, ['status' => 'Withdrawn'], '撤回资金申请', '申请人撤回');
        return $this->ok(['ok' => true]);
    }

    private function canView(array $funding, array $member): bool
    {
        if ((int) $funding['applicant_member_id'] === (int) $member['id']) return true;
        if (Auth::canManage((int) $member['id'], (int) $funding['org_unit_id'])) return true;
        return $this->central((int) $member['id']);
    }

    private function canOrgApprove(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'Submitted' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return Auth::canManage((int) $member['id'], (int) $funding['org_unit_id']);
    }

    private function canCommitteeApprove(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'OrgApproved' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return (bool) array_intersect(['FOUNDER', 'COMMITTEE_MEMBER'], Auth::roleCodes((int) $member['id']));
    }

    private function canBureauApprove(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'CommitteeApproved' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return $this->bureauHandler((int) $member['id']);
    }

    private function canPay(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'Approved' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return $this->bureauHandler((int) $member['id']);
    }

    private function bureauHandler(int $memberId): bool
    {
        return (bool) array_intersect(['FOUNDER', 'VICE_FOUNDER', 'BUREAU_STAFF'], Auth::roleCodes($memberId));
    }

    private function central(int $memberId): bool
    {
        return $this->bureauHandler($memberId) || in_array('COMMITTEE_MEMBER', Auth::roleCodes($memberId), true);
    }

    /**
     * 通知指定职务的在任会员（仅统计在册会员、启用机关与未撤销未到期任职），并排除申请人本人。
     */
    private function notifyRoles(array $roleCodes, string $title, string $content, int $fundingId, int $excludeMemberId = 0): void
    {
        if (!$roleCodes) return;
        $now = Support::now();
        $slots = implode(',', array_fill(0, count($roleCodes), '?'));
        $holders = Db::all(
            "SELECT DISTINCT a.member_id FROM appointments a
             JOIN roles r ON r.id = a.role_id
             JOIN members m ON m.id = a.member_id AND m.status = 'Active'
             JOIN org_units u ON u.id = a.org_unit_id AND u.is_active = 1
             WHERE r.code IN ({$slots}) AND a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)",
            [...$roleCodes, $now, $now]
        );
        foreach ($holders as $holder) {
            $memberId = (int) $holder['member_id'];
            if ($memberId === $excludeMemberId) continue;
            $this->app->notify($memberId, $title, $content, 'Funding', 'funding', $fundingId);
        }
    }

    private function transition(array $funding, array $data, string $title, string $detail): void
    {
        Db::transaction(function () use ($funding, $data, $title, $detail) {
            // 付款、撤回和审批争用同一状态；只有更新成功者可以发通知、落审计。
            $changed = Db::update('funding_requests', $data + ['updated_at' => Support::now()],
                'id = ? AND status = ?', [$funding['id'], $funding['status']]);
            if ($changed !== 1) throw new DomainException('资金申请状态已变更，请刷新后重试。');
            $this->app->notify((int) $funding['applicant_member_id'], $title . '：' . $funding['code'], $detail, 'Funding', 'funding', (int) $funding['id']);
            $this->app->audit($title, 'funding', $funding['code'] . ' ' . $funding['amount']);
        });
    }
}
