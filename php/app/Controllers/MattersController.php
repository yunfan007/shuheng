<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\MatterRules;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;
use Shuheng\Wallet;

/**
 * 通用事项引擎。事项类型用 JSON schema 描述字段，新增事务不必改代码；
 * 受理后按目标机关向上生成审批链，逐环批准，办结可出证、收费、归档。
 */
final class MattersController extends Controller
{
    use MatterFees;

    public function types(): Response
    {
        $this->app->requireMember();
        $includeInactive = $this->app->request->bool('includeInactive', false);
        // 与 ASP.NET 版对齐：返回每个类型已办理的事项数量，供管理表格“已办”列展示。
        $sql = 'SELECT mt.*, (SELECT COUNT(*) FROM matters m WHERE m.matter_type_id = mt.id) AS matter_count FROM matter_types mt'
            . ($includeInactive ? '' : ' WHERE mt.is_active = 1')
            . ' ORDER BY mt.category, mt.sort_order, mt.id';
        $types = Db::all($sql);
        $notices = array_column(Db::all('SELECT * FROM fee_notices WHERE id IN
            (SELECT MAX(id) FROM fee_notices GROUP BY type_id)'), null, 'type_id');
        foreach ($types as &$type) $type['fee_notice'] = $notices[$type['id']] ?? null;
        return $this->ok($types);
    }

    /**
     * 读取单个事项类型配置。
     * 会员可读，供发起事项时按需加载表单定义；不存在时返回 404。
     */
    public function typeDetail(string $id): Response
    {
        $this->app->requireMember();
        return $this->ok($this->find('matter_types', (int) $id, '事项类型不存在。'));
    }

    public function storeType(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $code = strtoupper(Support::str($data['code'] ?? ''));
        $name = Support::str($data['name'] ?? '');
        if ($code === '' || $name === '') throw new DomainException('事项类型代码与名称不能为空。');
        if (Db::exists('matter_types', 'code = ?', [$code])) throw new DomainException('事项类型代码已存在。');
        $schema = $this->schemaInput($data['formSchema'] ?? []);
        MatterRules::validateSchema($schema);
        return Db::transaction(function () use ($data, $code, $name, $schema) {
            $id = $this->insertType($data, $code, $name, $schema);
            $this->publish($id, $this->app->requireAdmin()['id'], false, $data);
            $this->app->audit('新增事项类型', 'matter', "{$code} {$name}");
            return $this->ok(['id' => $id], 201);
        });
    }

    public function updateType(string $id): Response
    {
        $this->app->requireAdmin();
        return Db::transaction(fn () => $this->updateTypeAndNotice((int) $id));
    }

    private function updateTypeAndNotice(int $id): Response
    {
        Db::run('UPDATE matter_types SET sort_order=sort_order WHERE id=?', [$id]);
        $type = $this->find('matter_types', (int) $id, '事项类型不存在。');
        $data = $this->app->request->body;
        $code = strtoupper(Support::str($data['code'] ?? $type['code']));
        $name = Support::str($data['name'] ?? $type['name']);
        if ($code === '' || $name === '') throw new DomainException('事项类型代码与名称不能为空。');
        if (Db::exists('matter_types', 'code = ? AND id != ?', [$code, $type['id']])) throw new DomainException('事项类型代码已存在。');
        $schema = array_key_exists('formSchema', $data) ? $this->schemaInput($data['formSchema']) : $type['form_schema'];
        MatterRules::validateSchema($schema);
        Db::update('matter_types', [
            'code' => $code, 'name' => $name, 'category' => Support::str($data['category'] ?? $type['category']),
            'description' => Support::str($data['description'] ?? $type['description']), 'form_schema' => $schema,
            'number_prefix' => strtoupper(Support::str($data['numberPrefix'] ?? $type['number_prefix'])),
            'sla_days' => Support::int($data['slaDays'] ?? $type['sla_days'], 0) ?: null,
            'approval_mode' => Support::str($data['approvalMode'] ?? $type['approval_mode']),
            'approver_role_code' => Support::str($data['approverRoleCode'] ?? $type['approver_role_code']),
            ...$this->feeConfig($data, $type),
            'certificate_prefix' => Support::str($data['certificatePrefix'] ?? $type['certificate_prefix']),
            'requires_attachment' => Support::bool($data['requiresAttachment'] ?? $type['requires_attachment']) ? 1 : 0,
            'is_active' => Support::bool($data['isActive'] ?? $type['is_active']) ? 1 : 0,
            'sort_order' => Support::int($data['sortOrder'] ?? $type['sort_order']),
        ], 'id = ?', [$type['id']]);
        $this->publish($type['id'], $this->app->requireAdmin()['id'], $type['fee_amount'] > 0, $data);
        $this->app->audit('修改事项类型', 'matter', "{$code} {$name}");
        return $this->ok(['ok' => true]);
    }

    /**
     * 停用事项类型（逻辑删除）。
     * 已发起的历史事项保留原类型快照，只是不再允许新事项选用该类型。
     */
    public function deleteType(string $id): Response
    {
        $this->app->requireAdmin();
        $type = $this->find('matter_types', (int) $id, '事项类型不存在。');
        if ((int) $type['is_active'] === 0) {
            // 重复停用按幂等处理，但仍返回当前状态，避免管理页误报失败。
            return $this->ok(['id' => (int) $type['id'], 'isActive' => false]);
        }
        Db::update('matter_types', ['is_active' => 0], 'id = ?', [$type['id']]);
        $this->app->audit('停用事项类型', 'matter', "{$type['code']} {$type['name']}");
        return $this->ok(['id' => (int) $type['id'], 'isActive' => false]);
    }

    public function cloneType(string $id): Response
    {
        $this->app->requireAdmin();
        $type = $this->find('matter_types', (int) $id, '事项类型不存在。');
        $code = strtoupper($type['code'] . '_COPY');
        $i = 2;
        while (Db::exists('matter_types', 'code = ?', [$code])) $code = strtoupper($type['code'] . '_COPY' . $i++);
        $newId = Db::insert('matter_types', array_merge($type, [
            'id' => null, 'code' => $code, 'name' => $type['name'] . '（副本）', 'is_active' => 0, 'created_at' => Support::now(),
        ]));
        return $this->ok(['id' => $newId], 201);
    }

    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'mine');
        if (!in_array($scope, ['mine', 'inbox', 'all'], true)) $scope = 'mine';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'mine') {
            $where[] = 'mt.applicant_id = ?'; $params[] = $member['id'];
        } elseif ($scope === 'inbox') {
            [$where[], $params] = $this->inbox((int) $member['id']);
        } elseif ($scope === 'all') {
            [$where[], $params] = $this->visibleScope($member['id']);
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'mt.status = ?'; $params[] = $status; }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') { $where[] = '(mt.title LIKE ? OR mt.code LIKE ?)'; array_push($params, "%{$q}%", "%{$q}%"); }
        $whereSql = implode(' AND ', $where);
        $total = Db::count('matters mt', $whereSql, $params);
        $rows = Db::all(
            "SELECT mt.*, t.name AS type_name, t.category, t.number_prefix, m.display_name AS applicant, o.name AS org_unit,
                    (SELECT COUNT(*) FROM matter_steps s WHERE s.matter_id = mt.id) AS total_steps
             FROM matters mt JOIN matter_types t ON t.id = mt.matter_type_id
             JOIN members m ON m.id = mt.applicant_id LEFT JOIN org_units o ON o.id = mt.org_unit_id
             WHERE {$whereSql} ORDER BY mt.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) $this->decorateRow($row);
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!$this->canAccess($matter, $member)) throw new \Shuheng\ForbiddenException('您无权查看该事项。');
        $type = Db::one('SELECT * FROM matter_types WHERE id = ?', [$matter['matter_type_id']]);
        $steps = Db::all(
            'SELECT s.*, o.name AS org_unit, m.display_name AS decided_by FROM matter_steps s
             LEFT JOIN org_units o ON o.id = s.org_unit_id LEFT JOIN members m ON m.id = s.decided_by_id
             WHERE s.matter_id = ? ORDER BY s."order", s.id',
            [$matter['id']]
        );
        foreach ($steps as &$step) $step['decision_label'] = Labels::of($step['decision']);
        $matter['steps'] = $steps;
        $matter['type'] = $type;
        $matter['schema'] = Support::decodeJson($type['form_schema'] ?? '[]', []);
        $matter['form'] = Support::decodeJson($matter['form_data'] ?? '{}', []);
        $matter['applicant'] = $this->memberName((int) $matter['applicant_id']);
        $matter['applicant_handle'] = Db::val('SELECT handle FROM members WHERE id = ?', [$matter['applicant_id']]);
        $matter['org_unit'] = $this->orgName((int) $matter['org_unit_id']);
        $matter['status_label'] = Labels::of($matter['status']);
        $matter['overdue'] = !in_array($matter['status'], ['Completed', 'Archived', 'Cancelled', 'Rejected'], true)
            && $matter['deadline'] !== '' && $matter['deadline'] < Support::now();
        $matter['attachments'] = Db::all('SELECT * FROM matter_attachments WHERE matter_id = ? ORDER BY id', [$matter['id']]);
        $matter['events'] = Db::all(
            'SELECT e.*, m.display_name AS by_name FROM matter_events e LEFT JOIN members m ON m.id = e.by_member_id WHERE e.matter_id = ? ORDER BY e.id',
            [$matter['id']]
        );
        foreach ($matter['events'] as &$event) $event['by'] = $event['by_name'];
        $matter['can_approve'] = $this->canApprove($matter, $member);
        $owner = $member['id'] === $matter['applicant_id'];
        $manage = $this->canManageOrFounder($member['id'], $matter['org_unit_id']);
        $matter['can_manage'] = $manage;
        $matter['fee_cases'] = $owner || $manage ? Db::all('SELECT * FROM fee_cases WHERE matter_id=? ORDER BY id DESC', [$matter['id']]) : [];
        $pending = array_values(array_filter($matter['fee_cases'], fn ($f) => $f['status'] === 'Pending'))[0] ?? null;
        $matter['can_complete'] = !$pending && $this->canComplete($matter, $member) && $matter['fee_status'] !== 'Unpaid';
        $matter['charge'] = $this->charge($matter);
        $matter['can_decide_fee'] = !$owner && $manage && $pending && ($pending['kind'] !== 'Relief' || Auth::isBureau($member['id']));
        $matter['can_request_fee'] = !$pending && $owner && $matter['charge'] && $member['status'] === 'Active'
            && in_array($matter['status'], ['Approved','Completed','Archived'], true);
        $payable = !$pending && $matter['fee_amount'] > 0 && $matter['fee_amount'] <= 50 && $member['status'] === 'Active' && $matter['status'] === 'Approved' && $matter['fee_status'] === 'Unpaid'
            && empty($matter['receipt_no']) && !empty($matter['charge']['basis']) && empty($matter['charge']['paid_at']);
        $matter['can_pay'] = $payable && $this->canRegisterPayment($matter, $member);
        $matter['can_pay_with_wallet'] = $payable && (int) $matter['applicant_id'] === (int) $member['id'];
        $matter['can_archive'] = in_array($matter['status'], ['Completed','Rejected','Cancelled'], true) && $manage;
        $matter['can_cancel'] = !$pending && $owner && $matter['fee_status'] !== 'Paid'
            && in_array($matter['status'], ['Submitted', 'InReview', 'Approved'], true);
        $matter['can_comment'] = true;
        return $this->ok($matter);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $data = $this->app->request->body;
        $typeId = Support::int($data['typeId'] ?? 0);
        $type = $this->find('matter_types', $typeId, '事项类型不存在。');
        if (!$type['is_active']) throw new DomainException('该事项类型已停用。');
        $orgId = Support::int($data['orgUnitId'] ?? 0);
        $org = $this->requireOrg($orgId);
        if (!$org['is_active']) throw new DomainException('办理机关已停用。');
        // 大会与常委会非常设，不能作为日常事项的承办机关；其议案统一走提案与全员表决。
        if (in_array($org['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) {
            throw new DomainException('全体会员大会及其常务机构不承办日常事项，请改用提案与全员表决。');
        }
        $formData = $data['formData'] ?? '{}';
        if (is_array($formData)) $formData = Support::encodeJson($formData);
        MatterRules::validateForm($type['form_schema'], (string) $formData);
        $title = Support::str($data['title'] ?? '');
        if ($title === '') $title = MatterRules::summarize($type['form_schema'], (string) $formData) ?: $type['name'];
        // 公示快照与审批链缺一不可；提交失败不留下只有主表的孤立事项。
        return Db::transaction(fn () => $this->submitMatter($member, $type, $org, $title, (string) $formData));
    }

    private function submitMatter(array $member, array $type, array $org, string $title, string $formData): Response
    {
        $orgId = (int) $org['id'];
        $fee = $this->feeConfig([], $type)['fee_amount'];
        $code = Sequence::next($type['number_prefix'] ?: 'M', (int) date('Y'));
        if ($type !== $this->find('matter_types', $type['id'])) throw new DomainException('配置已变更，请刷新。');
        $now = Support::now();
        $deadline = $type['sla_days'] ? Support::addWorkdays($now, (int) $type['sla_days']) : null;
        $matterId = Db::insert('matters', [
            'code' => $code, 'matter_type_id' => $type['id'], 'title' => $title, 'applicant_id' => $member['id'],
            'org_unit_id' => $orgId, 'form_data' => (string) $formData, 'status' => 'Submitted', 'current_step' => 0,
            'submitted_at' => $now, 'deadline' => $deadline, 'completed_at' => null, 'result' => '',
            'certificate_no' => '', 'receipt_no' => '', 'fee_amount' => $fee,
            'fee_status' => $fee > 0 ? 'Unpaid' : 'NotRequired', 'archived_at' => null, 'archive_ref' => '', 'created_at' => $now,
        ]);
        if ($fee > 0) {
            Db::insert('matter_charges', [
                'matter_id' => $matterId, 'project' => $type['name'], 'basis' => $this->publishedBasis($type, $formData),
                'collector' => $org['name'], 'amount_cents' => Wallet::toCents($fee),
            ]);
        }
        $steps = $this->buildSteps($type, $orgId);
        foreach ($steps as $i => $step) {
            Db::insert('matter_steps', [
                'matter_id' => $matterId, 'order' => $i + 1, 'org_unit_id' => $step['org_unit_id'],
                'role_code' => $step['role_code'], 'decision' => 'Pending', 'created_at' => $now,
            ]);
        }
        if ($steps) {
            Db::update('matters', ['current_step' => 1], 'id = ?', [$matterId]);
            $this->notifyStep($steps[0], '新事项待审批：' . $title, $code, $matterId, (int) $member['id']);
        } else {
            Db::update('matters', ['status' => 'Approved'], 'id = ?', [$matterId]);
        }
        $this->event($matterId, 'submitted', '提交' . $type['name'] . '；办理机关 ' . $org['name'], (int) $member['id']);
        $this->app->audit('发起事项', 'matter', "{$code} {$title}");
        return $this->ok(['id' => $matterId, 'code' => $code], 201);
    }

    public function approve(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!$this->canApprove($matter, $member)) throw new \Shuheng\ForbiddenException('当前环节不属于您的管辖范围，或您不能审批自己的事项。');
        $step = Db::one("SELECT * FROM matter_steps WHERE matter_id = ? AND decision = 'Pending' ORDER BY \"order\", id LIMIT 1", [$matter['id']]);
        if (!$step || (int) $step['order'] !== (int) $matter['current_step']) throw new DomainException('审批环节已变更，请刷新后重试。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $remark = Support::str($this->app->request->input('remark'));
        $now = Support::now();
        Db::begin();
        try {
            $changed = Db::update('matter_steps', [
                'decision' => $approve ? 'Approved' : 'Rejected', 'decided_by_id' => $member['id'],
                'decided_at' => $now, 'remark' => $remark,
            ], "id = ? AND decision = 'Pending' AND EXISTS (SELECT 1 FROM matters WHERE id = ?
                AND current_step = ? AND status IN ('Submitted', 'InReview'))", [$step['id'], $matter['id'], $step['order']]);
            if ($changed !== 1) throw new DomainException('审批环节已变更，请刷新后重试。');
            if (!$approve) {
                Db::update('matters', ['status' => 'Rejected', 'completed_at' => $now, 'result' => $remark], 'id = ?', [$matter['id']]);
                $this->event($matter['id'], 'rejected', $remark ?: '审批驳回', (int) $member['id']);
            } else {
                $next = Db::one("SELECT * FROM matter_steps WHERE matter_id = ? AND decision = 'Pending' ORDER BY \"order\", id LIMIT 1", [$matter['id']]);
                if ($next) {
                    Db::update('matters', ['current_step' => (int) $next['order'], 'status' => 'InReview'], 'id = ?', [$matter['id']]);
                } else {
                    Db::update('matters', ['status' => 'Approved'], 'id = ?', [$matter['id']]);
                }
                $this->event($matter['id'], 'approved', $remark ?: '审批通过', (int) $member['id']);
                if ($next) {
                    // 审批进入下一环节时通知下一机关管理员或对应职务持有人，避免流程停在无人知晓的环节。
                    $this->notifyStep($next, '待审批：' . $matter['title'],
                        $matter['code'] . ' 已呈至下一环节，请审批。', (int) $matter['id'], (int) $matter['applicant_id']);
                }
            }
            $this->app->notify((int) $matter['applicant_id'], '事项审批进展：' . $matter['title'], $approve ? '审批通过。' : '审批驳回：' . $remark, 'Approval', 'matter', (int) $matter['id']);
            $this->app->audit($approve ? '批准事项' : '驳回事项', 'matter', $matter['code']);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        return $this->ok(['ok' => true]);
    }

    public function complete(string $id): Response
    {
        return Db::transaction(fn () => $this->completeLocked((int) $id));
    }

    private function completeLocked(int $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->feeLock($id);
        if (!$this->canComplete($matter, $member)) throw new \Shuheng\ForbiddenException('您无权办结该事项。');
        $this->ensureNoPending($id);
        if ($matter['fee_amount'] > 0 && $matter['fee_status'] !== 'Paid') throw new DomainException('该事项尚有待缴费用，请先登记收费。');
        $result = Support::str($this->app->request->input('result'));
        if ($result === '') throw new DomainException('请填写办结说明。');
        $type = Db::one('SELECT * FROM matter_types WHERE id = ?', [$matter['matter_type_id']]);
        if ($type['requires_attachment'] && !Db::exists('matter_attachments', 'matter_id=?', [$id])) throw new DomainException('请先上传必需附件。');
        $cert = '';
        if (!empty($type['certificate_prefix'])) $cert = Sequence::next((string) $type['certificate_prefix'], (int) date('Y'));
        $now = Support::now();
        Db::update('matters', [
            'status' => 'Completed', 'completed_at' => $now, 'result' => $result, 'certificate_no' => $cert,
        ], 'id = ?', [$matter['id']]);
        $this->event($matter['id'], 'completed', $result . ($cert ? "；出证 {$cert}" : ''), (int) $member['id']);
        $this->app->notify((int) $matter['applicant_id'], '事项已办结：' . $matter['title'], $result, 'Approval', 'matter', (int) $matter['id']);
        $this->app->audit('办结事项', 'matter', $matter['code']);
        return $this->ok(['ok' => true, 'certificateNo' => $cert]);
    }

    public function pay(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        if (!ctype_digit($id)) throw new DomainException('事项编号不正确。');
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        $body = $this->app->request->body;
        $method = $body['method'] ?? 'manual';
        $method = is_string($method) ? strtolower(trim($method)) : '';
        if (!in_array($method, ['manual', 'wallet'], true)) throw new DomainException('不支持的缴费方式。');
        $receipt = $body['receiptNo'] ?? '';
        if (!is_string($receipt) || mb_strlen($receipt) > 40 || preg_match('/\p{Cc}/u', $receipt)) throw new DomainException('票据编号格式错误或超过 40 字符。');
        $receipt = trim($receipt);
        if ($method === 'wallet') {
            if ((int) $matter['applicant_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('仅申请人本人可使用钱包缴费。');
            if ($receipt !== '') throw new DomainException('钱包缴费的票据编号由系统生成。');
        } elseif (!$this->canRegisterPayment($matter, $member)) {
            throw new \Shuheng\ForbiddenException('仅办理机关管理员可登记线下收款，申请人须回避。');
        }
        $amount = Wallet::toCents($matter['fee_amount']);
        return Db::transaction(function () use ($member, $matter, $method, $receipt, $amount) {
            $id = (int) $matter['id'];
            $actor = (int) $member['id'];
            $wallet = $method === 'wallet';
            $now = Support::now();
            // 先占用原申请和原金额，再开票、扣款。线下收款、本人扣款、撤销仅一方能成功。
            $changed = Db::update('matters', ['fee_status' => 'Paid'],
                "id = ? AND applicant_id = ? AND fee_amount = ? AND status = 'Approved' AND fee_status = 'Unpaid'
                 AND COALESCE(receipt_no, '') = '' AND EXISTS (SELECT 1 FROM members WHERE id = ? AND status = 'Active')",
                [$id, $matter['applicant_id'], $matter['fee_amount'], $actor]);
            if ($changed !== 1) throw new DomainException('仅已批准且尚未缴费的事项可收款。');
            if (!$wallet && !$this->canRegisterPayment($matter, $member)) throw new \Shuheng\ForbiddenException('收款权限已变更。');
            $this->ensureNoPending($id);
            $this->checkYear($matter['applicant_id'], $amount, $now);
            $charge = $this->charge($matter);
            if (!$charge || trim($charge['basis']) === '' || $charge['collector'] === '') throw new DomainException('尚未公示收费依据或收款机关，请联系办理机关。');
            if ($amount !== $charge['amount_cents'] || isset($charge['receipt_no']) || isset($charge['paid_at'])) {
                throw new DomainException('收费记录不一致，请联系办理机关核对。');
            }
            // 手工票号也可能占用系统编号，自动取号时跳过已用号码，避免下一张票永远冲突。
            do {
                $receiptNo = $receipt !== '' ? $receipt : Sequence::next('RCPT', (int) gmdate('Y'));
                $used = Db::exists('matters', 'receipt_no = ?', [$receiptNo]);
                if ($used && $receipt !== '') throw new DomainException('票据编号已被其他事项使用。');
            } while ($used);
            Db::update('matters', ['receipt_no' => $receiptNo], 'id = ?', [$id]);
            $record = [
                'receipt_no' => $receiptNo, 'method' => $method, 'payer' => $this->memberName((int) $matter['applicant_id']),
                'handler' => $wallet ? '平台自动扣款' : $member['display_name'], 'paid_at' => $now,
            ];
            if (!Db::update('matter_charges', $record, 'matter_id = ? AND receipt_no IS NULL', [$id])) {
                throw new DomainException('收费快照已变更，请刷新后核对。');
            }
            $balanceCents = $wallet ? Wallet::post($actor, -$amount, $now, matterId: $id, receiptNo: $receiptNo) : null;
            $label = $wallet ? '钱包缴费' : '线下收款';
            $this->event($id, 'paid', "{$label} {$matter['fee_amount']} 元，票据 {$receiptNo}", $actor);
            $this->app->audit('matter.pay', 'matter', "{$matter['code']} {$method} 收款 {$amount} 分，票据 {$receiptNo}");
            return $this->ok(['ok' => true, 'feeStatus' => 'Paid', 'receiptNo' => $receiptNo,
                'balanceCents' => $balanceCents, 'charge' => $record + $charge]);
        });
    }

    public function archive(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!in_array($matter['status'], ['Completed','Rejected','Cancelled'], true)) throw new DomainException('仅已办结、驳回或撤销的事项可归档。');
        if (!$this->canManageOrFounder($member['id'], $matter['org_unit_id'])) {
            throw new \Shuheng\ForbiddenException('只有办理机关可以归档。');
        }
        $ref = Sequence::next('ARC', (int) date('Y'));
        if (!Db::update('matters', ['status' => 'Archived', 'archived_at' => Support::now(), 'archive_ref' => $ref],
            'id = ? AND status=? AND archived_at IS NULL', [$matter['id'], $matter['status']])) throw new DomainException('已归档，请刷新。');
        $this->event($matter['id'], 'archived', "归档 {$ref}", (int) $member['id']);
        $this->app->audit('归档事项', 'matter', $matter['code']);
        return $this->ok(['ok' => true, 'archiveRef' => $ref]);
    }

    public function cancel(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if ((int) $matter['applicant_id'] !== (int) $member['id'] && !Auth::canManage((int) $member['id'], (int) $matter['org_unit_id'])) {
            throw new \Shuheng\ForbiddenException('只能撤销本人发起的事项。');
        }
        Db::transaction(function () use ($matter, $member) {
            $changed = Db::update('matters', ['status' => 'Cancelled'],
                "id = ? AND status IN ('Submitted', 'InReview', 'Approved') AND fee_status <> 'Paid'", [$matter['id']]);
            if (!$changed) throw new DomainException('事项已结束或已缴费，已收费事项须先办理退费。');
            $this->ensureNoPending($matter['id']);
            $this->event($matter['id'], 'cancelled', '撤销事项', (int) $member['id']);
            $this->app->audit('撤销事项', 'matter', $matter['code']);
        });
        return $this->ok(['ok' => true]);
    }

    public function comment(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!$this->canAccess($matter, $member)) throw new \Shuheng\ForbiddenException('您无权在该事项留言。');
        $content = Support::str($this->app->request->input('content'));
        if ($content === '') throw new DomainException('留言不能为空。');
        if (mb_strlen($content) > 1000) throw new DomainException('留言不得超过 1000 字。');
        $this->event($matter['id'], 'comment', $content, (int) $member['id']);
        if (!empty($matter['org_unit_id'])) {
            $this->app->notifyOrgAdmins((int) $matter['org_unit_id'], '事项留言：' . $matter['title'],
                $member['display_name'] . '：' . $content, 'System', 'matter', (int) $matter['id']);
        }
        return $this->ok(['ok' => true]);
    }

    public function attachment(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!$this->canAccess($matter, $member)) throw new \Shuheng\ForbiddenException('您无权为该事项补件。');
        if (in_array($matter['status'], ['Archived', 'Cancelled', 'Rejected'], true)) throw new DomainException('该事项已结束，不再接收附件。');
        $file = $this->app->request->files['file'] ?? null;
        if (!$file || ($file['error'] ?? UPLOAD_ERR_NO_FILE) !== UPLOAD_ERR_OK) throw new DomainException('请选择附件。');
        if ((int) $file['size'] > Support::MAX_UPLOAD_BYTES) throw new DomainException('附件不得超过 50MB。');
        $name = Support::safeFileName((string) $file['name']);
        if (!Support::isAllowedUploadExtension($name)) throw new DomainException('不支持该文件类型。');
        $dir = SHUHENG_UPLOAD . '/matters/' . $matter['id'];
        if (!is_dir($dir)) mkdir($dir, 0775, true);
        $stored = 'matters/' . $matter['id'] . '/' . bin2hex(random_bytes(8)) . '_' . $name;
        $target = SHUHENG_UPLOAD . '/' . $stored;
        if (!move_uploaded_file((string) $file['tmp_name'], $target) && !@copy((string) $file['tmp_name'], $target)) throw new DomainException('附件保存失败。');
        $aid = Db::insert('matter_attachments', [
            'matter_id' => $matter['id'], 'file_name' => $name, 'stored_path' => $stored, 'size' => (int) $file['size'],
            'sha256' => hash_file('sha256', $target), 'uploaded_by_id' => $member['id'], 'created_at' => Support::now(),
        ]);
        $this->event($matter['id'], 'attachment', '补件：' . $name, (int) $member['id']);
        return $this->ok(['id' => $aid], 201);
    }

    public function downloadAttachment(string $id, string $attachmentId): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!$this->canAccess($matter, $member)) throw new \Shuheng\ForbiddenException('您无权下载该附件。');
        $attachment = $this->find('matter_attachments', (int) $attachmentId, '附件不存在。');
        if ((int) $attachment['matter_id'] !== (int) $matter['id']) throw new \Shuheng\NotFoundException('附件不存在。');
        $path = SHUHENG_UPLOAD . '/' . $attachment['stored_path'];
        if (!is_file($path)) throw new \Shuheng\NotFoundException('附件文件已不存在。');
        return Response::file($path, $attachment['file_name'], Support::detectMime($path));
    }

    public function export(): Response
    {
        $member = $this->app->requireMember();
        $scope = Support::str($this->app->request->query('scope'), 'mine');
        if (!in_array($scope, ['mine', 'inbox', 'all'], true)) $scope = 'mine';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'all') [$where[], $params] = $this->visibleScope($member['id']);
        if ($scope === 'mine') { $where[] = 'mt.applicant_id = ?'; $params[] = $member['id']; }
        elseif ($scope === 'inbox') {
            [$where[], $params] = $this->inbox((int) $member['id']);
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'mt.status = ?'; $params[] = $status; }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') { $where[] = '(mt.title LIKE ? OR mt.code LIKE ?)'; array_push($params, "%{$q}%", "%{$q}%"); }
        $rows = Db::all(
            'SELECT mt.code, mt.title, t.name AS type, t.category, m.display_name AS applicant, o.name AS org_unit,
                    mt.status, mt.created_at, mt.deadline, mt.completed_at
             FROM matters mt JOIN matter_types t ON t.id = mt.matter_type_id JOIN members m ON m.id = mt.applicant_id
             LEFT JOIN org_units o ON o.id = mt.org_unit_id WHERE ' . implode(' AND ', $where) . ' ORDER BY mt.id DESC',
            $params
        );
        $lines = ["\xEF\xBB\xBF编号,标题,类型,类别,申请人,办理机关,状态,提交时间,时限,办结时间"];
        foreach ($rows as $row) {
            $lines[] = implode(',', array_map([Support::class, 'csvCell'], [
                $row['code'], $row['title'], $row['type'], $row['category'], $row['applicant'], $row['org_unit'],
                $row['status'], $row['created_at'], $row['deadline'], $row['completed_at'],
            ]));
        }
        return Response::text(implode("\r\n", $lines), 200, 'text/csv; charset=utf-8');
    }

    private function decorateRow(array &$row): void
    {
        $row['type'] = $row['type_name'];
        $row['status_label'] = Labels::of($row['status']);
        $row['overdue'] = !in_array($row['status'], ['Completed', 'Archived', 'Cancelled', 'Rejected'], true)
            && $row['deadline'] !== '' && $row['deadline'] < Support::now();
    }

    private function insertType(array $data, string $code, string $name, string $schema): int
    {
        return Db::insert('matter_types', [
            'code' => $code, 'name' => $name, 'category' => Support::str($data['category'] ?? '其他'),
            'description' => Support::str($data['description'] ?? ''), 'form_schema' => $schema,
            'number_prefix' => strtoupper(Support::str($data['numberPrefix'] ?? 'M')),
            'sla_days' => Support::int($data['slaDays'] ?? 0) ?: null,
            'approval_mode' => Support::str($data['approvalMode'] ?? 'TargetChain'),
            'approver_role_code' => Support::str($data['approverRoleCode'] ?? ''),
            ...$this->feeConfig($data),
            'certificate_prefix' => Support::str($data['certificatePrefix'] ?? ''),
            'requires_attachment' => Support::bool($data['requiresAttachment'] ?? false) ? 1 : 0,
            'is_active' => Support::bool($data['isActive'] ?? true) ? 1 : 0,
            'sort_order' => Support::int($data['sortOrder'] ?? 0), 'created_at' => Support::now(),
        ]);
    }

    private function feeConfig(array $data, array $type = []): array
    {
        $cents = Wallet::toCents($data['feeAmount'] ?? $type['fee_amount'] ?? 0, true);
        $note = $data['feeNote'] ?? $type['fee_note'] ?? '';
        if ($cents > 5000) throw new DomainException('会员单项收费不得超过 50 元。');
        if (!is_string($note) || mb_strlen(trim($note)) > 120 || ($cents > 0 && trim($note) === '')) throw new DomainException('收费事项须公示收费说明及依据（最多 120 字）。');
        return ['fee_amount' => $cents / 100, 'fee_note' => trim($note)];
    }

    /** 缺原始收费快照时拒绝扣款；不能用今天的依据补写以前的公示。 */
    private function charge(array $matter): ?array
    {
        return Db::one('SELECT project, basis, collector, amount_cents, receipt_no, method, payer, handler, paid_at
            FROM matter_charges WHERE matter_id = ?', [$matter['id']]);
    }

    /** 列表与导出使用同一管辖范围，普通机关管理权不是全平台读取权。 */
    private function visibleScope(int $viewer): array
    {
        if (Auth::isFounder($viewer)) return ['1=1', []];
        $units = Auth::managedOrgUnitIds($viewer);
        $slots = implode(',', array_fill(0, count($units), '?')) ?: 'NULL';
        return ["(mt.applicant_id=? OR mt.org_unit_id IN ({$slots}))", [$viewer, ...$units]];
    }

    private function canRegisterPayment(array $matter, array $member): bool
    {
        $id = (int) $member['id'];
        return $id !== (int) $matter['applicant_id'] && Auth::isAdmin($id) && $this->canManageOrFounder($id, (int) $matter['org_unit_id']);
    }

    private function schemaInput(mixed $value): string
    {
        if (is_array($value)) return Support::encodeJson($value);
        $text = trim((string) $value);
        if ($text === '') return '[]';
        json_decode($text, true);
        if (json_last_error() !== JSON_ERROR_NONE) throw new DomainException('表单定义不是合法 JSON。');
        return $text;
    }

    private function buildSteps(array $type, int $orgId): array
    {
        if ($type['approval_mode'] === 'Auto') return [];
        if (in_array($type['approval_mode'], ['RoleCode', 'ApproverRole'], true)) {
            if (empty($type['approver_role_code']) || !Db::exists('roles', 'code = ?', [$type['approver_role_code']])) {
                throw new DomainException('事项类型指定的审批职务不存在，请联系管理员。');
            }
            return [['org_unit_id' => $orgId, 'role_code' => $type['approver_role_code']]];
        }
        $units = Db::all('SELECT id, parent_id, code, type FROM org_units');
        $parent = [];
        foreach ($units as $unit) $parent[(int) $unit['id']] = $unit['parent_id'] ? (int) $unit['parent_id'] : null;
        $chain = [];
        $current = $orgId;
        $guard = 0;
        while ($current && $guard++ < 64) {
            $unit = Db::one('SELECT id, code, type FROM org_units WHERE id = ?', [$current]);
            if (!$unit) break;
            if (!in_array($unit['type'], ['Assembly', 'StandingCommittee'], true)) {
                $chain[] = ['org_unit_id' => $current, 'role_code' => null];
            }
            $current = $parent[$current] ?? null;
        }
        return $chain;
    }

    /** 列表、导出与实际审批均以当前环节为准，不将后续步骤、终态或本人的申请当作待办。 */
    private function inbox(int $viewer): array
    {
        $units = Auth::managedOrgUnitIds($viewer);
        $roles = Auth::roleCodes($viewer);
        $unitSlots = implode(',', array_fill(0, count($units), '?')) ?: 'NULL';
        $roleSlots = implode(',', array_fill(0, count($roles), '?')) ?: 'NULL';
        return ["mt.applicant_id <> ? AND ((mt.status IN ('Submitted', 'InReview') AND EXISTS (
            SELECT 1 FROM matter_steps s WHERE s.matter_id = mt.id AND s.\"order\" = mt.current_step AND s.decision = 'Pending'
            AND ((COALESCE(s.role_code, '') = '' AND s.org_unit_id IN ({$unitSlots})) OR s.role_code IN ({$roleSlots}))))
            OR (mt.org_unit_id IN ({$unitSlots}) AND (mt.status='Approved' OR EXISTS
            (SELECT 1 FROM fee_cases f WHERE f.matter_id=mt.id AND f.status='Pending'))))",
            [$viewer, ...$units, ...$roles, ...$units]];
    }

    private function canAccess(array $matter, array $member): bool
    {
        if (Auth::isFounder((int) $member['id'])) return true;
        if ((int) $matter['applicant_id'] === (int) $member['id']) return true;
        if ($matter['org_unit_id'] && Auth::canManage((int) $member['id'], (int) $matter['org_unit_id'])) return true;
        if ($this->canApprove($matter, $member)) return true;
        $steps = Db::all('SELECT org_unit_id FROM matter_steps WHERE matter_id = ?', [$matter['id']]);
        foreach ($steps as $step) if (Auth::canManage((int) $member['id'], (int) $step['org_unit_id'])) return true;
        return false;
    }

    private function canApprove(array $matter, array $member): bool
    {
        if (!in_array($matter['status'], ['Submitted', 'InReview'], true)) return false;
        if ((int) $matter['applicant_id'] === (int) $member['id']) return false;
        $step = Db::one("SELECT * FROM matter_steps WHERE matter_id = ? AND decision = 'Pending' ORDER BY \"order\", id LIMIT 1", [$matter['id']]);
        if (!$step || (int) $step['order'] !== (int) $matter['current_step']) return false;
        if (!empty($step['role_code'])) return in_array($step['role_code'], Auth::roleCodes((int) $member['id']), true);
        if (Auth::isFounder((int) $member['id'])) return true;
        return Auth::canManage((int) $member['id'], (int) $step['org_unit_id']);
    }

    private function canComplete(array $matter, array $member): bool
    {
        // 有审批链的事项必须逐环批完；即办事项在受理时已被置为 Approved。
        if ($matter['status'] !== 'Approved') return false;
        return $member['id'] !== $matter['applicant_id'] && $this->canManageOrFounder($member['id'], $matter['org_unit_id']);
    }

    /**
     * 按环节类型通知待办：指定职务的环节通知该职务在任会员，其余环节通知承办机关管理员。
     * 排除申请人本人，避免自己收到自己的审批待办。
     */
    private function notifyStep(array $step, string $title, string $content, int $matterId, int $excludeMemberId = 0): void
    {
        if (!empty($step['role_code'])) {
            $role = Db::one('SELECT id FROM roles WHERE code = ?', [$step['role_code']]);
            if (!$role) return;
            $now = Support::now();
            $holders = Db::all(
                "SELECT DISTINCT a.member_id FROM appointments a
                 JOIN members m ON m.id = a.member_id AND m.status = 'Active'
                 JOIN org_units u ON u.id = a.org_unit_id AND u.is_active = 1
                 WHERE a.role_id = ? AND a.revoked_at IS NULL
                   AND (a.start_at IS NULL OR a.start_at <= ?)
                   AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)",
                [$role['id'], $now, $now]
            );
            foreach ($holders as $holder) {
                $holderId = (int) $holder['member_id'];
                if ($holderId === $excludeMemberId) continue;
                $this->app->notify($holderId, $title, $content, 'Approval', 'matter', $matterId);
            }
            return;
        }
        if (!empty($step['org_unit_id'])) {
            $this->app->notifyOrgAdmins((int) $step['org_unit_id'], $title, $content, 'Approval', 'matter', $matterId);
        }
    }

    private function event(int $matterId, string $action, string $detail, int $memberId): void
    {
        Db::insert('matter_events', [
            'matter_id' => $matterId, 'action' => $action, 'detail' => $detail, 'by_member_id' => $memberId, 'created_at' => Support::now(),
        ]);
    }
}
