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
        if ($scope === 'mine') { $where[] = 'f.applicant_member_id = ?'; $params[] = $member['id']; }
        elseif ($scope === 'all' && !Auth::isAdmin((int) $member['id'])) throw new \Shuheng\ForbiddenException('只有管理员可以查看全部资金申请。');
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
        $funding['can_withdraw'] = (int) $funding['applicant_member_id'] === (int) $member['id']
            && in_array($funding['status'], ['Submitted', 'OrgApproved', 'CommitteeApproved', 'Approved'], true);
        return $this->ok($funding);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $org = $this->requireOrg(Support::int($data['orgUnitId'] ?? 0));
        if (!$org['is_active']) throw new DomainException('所属机关已停用。');
        $purpose = Support::str($data['purpose'] ?? '');
        if ($purpose === '') throw new DomainException('资金用途不能为空。');
        $amount = Support::float($data['amount'] ?? 0);
        if ($amount <= 0) throw new DomainException('金额必须大于零。');
        $items = $data['items'] ?? [];
        $clean = [];
        if (is_array($items)) {
            foreach ($items as $item) {
                $name = Support::str($item['item'] ?? '');
                if ($name === '') continue;
                $price = Support::float($item['unitPrice'] ?? 0);
                $qty = Support::float($item['quantity'] ?? 0);
                if ($price < 0 || $qty < 0) throw new DomainException('明细单价与数量不能为负。');
                $clean[] = ['item' => $name, 'unitPrice' => $price, 'quantity' => $qty, 'subtotal' => round($price * $qty, 2)];
            }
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
        Db::update('funding_requests', [
            'status' => $approve ? 'OrgApproved' : 'Rejected', 'org_opinion' => $opinion,
            'updated_at' => Support::now(),
        ], 'id = ?', [$funding['id']]);
        $this->notifyApplicant($funding, $approve ? '机关初审通过' : '机关初审驳回', $opinion);
        return $this->ok(['ok' => true]);
    }

    public function committeeApprove(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canCommitteeApprove($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能进行工委会审议。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $opinion = Support::str($this->app->request->input('opinion', ''));
        Db::update('funding_requests', [
            'status' => $approve ? 'CommitteeApproved' : 'Rejected', 'committee_opinion' => $opinion,
            'updated_at' => Support::now(),
        ], 'id = ?', [$funding['id']]);
        $this->notifyApplicant($funding, $approve ? '工委会审议通过' : '工委会驳回', $opinion);
        return $this->ok(['ok' => true]);
    }

    public function bureauApprove(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canBureauApprove($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能进行工作局核准。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $opinion = Support::str($this->app->request->input('opinion', ''));
        Db::update('funding_requests', [
            'status' => $approve ? 'Approved' : 'Rejected', 'bureau_opinion' => $opinion,
            'updated_at' => Support::now(),
        ], 'id = ?', [$funding['id']]);
        $this->notifyApplicant($funding, $approve ? '工作局核准' : '工作局不予核准', $opinion);
        return $this->ok(['ok' => true]);
    }

    public function pay(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if (!$this->canPay($funding, $member)) throw new \Shuheng\ForbiddenException('当前不能登记拨付。');
        $method = Support::str($this->app->request->input('method', '银行转账')) ?: '银行转账';
        $paidBy = Support::str($this->app->request->input('paidBy', $member['display_name'])) ?: $member['display_name'];
        Db::update('funding_requests', [
            'status' => 'Paid', 'payment_method' => $method, 'paid_at' => Support::now(),
            'paid_by' => $paidBy, 'updated_at' => Support::now(),
        ], 'id = ?', [$funding['id']]);
        $this->notifyApplicant($funding, '资金已拨付', $method . '，经办 ' . $paidBy);
        $this->app->audit('拨付资金', 'funding', $funding['code'] . ' ' . $funding['amount']);
        return $this->ok(['ok' => true]);
    }

    public function withdraw(string $id): Response
    {
        $member = $this->app->requireMember();
        $funding = $this->find('funding_requests', (int) $id, '资金申请不存在。');
        if ((int) $funding['applicant_member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能撤回本人申请。');
        if (!in_array($funding['status'], ['Submitted', 'OrgApproved', 'CommitteeApproved', 'Approved'], true)) throw new DomainException('当前状态不能撤回。');
        Db::update('funding_requests', ['status' => 'Withdrawn', 'updated_at' => Support::now()], 'id = ?', [$funding['id']]);
        return $this->ok(['ok' => true]);
    }

    private function canView(array $funding, array $member): bool
    {
        if (Auth::isAdmin((int) $member['id'])) return true;
        if ((int) $funding['applicant_member_id'] === (int) $member['id']) return true;
        if (Auth::canManage((int) $member['id'], (int) $funding['org_unit_id'])) return true;
        return $this->inOrgCode((int) $member['id'], ['COMMITTEE', 'BUREAU']);
    }

    private function canOrgApprove(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'Submitted' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return Auth::canManage((int) $member['id'], (int) $funding['org_unit_id']);
    }

    private function canCommitteeApprove(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'OrgApproved' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return $this->inOrgCode((int) $member['id'], ['COMMITTEE']);
    }

    private function canBureauApprove(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'CommitteeApproved' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return $this->inOrgCode((int) $member['id'], ['BUREAU']);
    }

    private function canPay(array $funding, array $member): bool
    {
        if ($funding['status'] !== 'Approved' || (int) $funding['applicant_member_id'] === (int) $member['id']) return false;
        return Auth::isAdmin((int) $member['id']) || $this->inOrgCode((int) $member['id'], ['BUREAU']);
    }

    private function inOrgCode(int $memberId, array $codes): bool
    {
        $in = implode(',', array_fill(0, count($codes), '?'));
        return (bool) Db::val(
            "SELECT COUNT(*) FROM appointments a JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? AND a.revoked_at IS NULL AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND o.code IN ({$in})",
            array_merge([$memberId, Support::now()], $codes)
        );
    }

    private function notifyApplicant(array $funding, string $title, string $detail): void
    {
        $this->app->notify((int) $funding['applicant_member_id'], $title . '：' . $funding['code'], $detail, 'Funding', 'funding', (int) $funding['id']);
    }
}
