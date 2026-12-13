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

/**
 * 通用事项引擎。事项类型用 JSON schema 描述字段，新增事务不必改代码；
 * 受理后按目标机关向上生成审批链，逐环批准，办结可出证、收费、归档。
 */
final class MattersController extends Controller
{
    public function types(): Response
    {
        $this->app->requireMember();
        $includeInactive = $this->app->request->bool('includeInactive', false);
        $sql = 'SELECT * FROM matter_types' . ($includeInactive ? '' : ' WHERE is_active = 1') . ' ORDER BY category, sort_order, id';
        return $this->ok(Db::all($sql));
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
        $id = $this->insertType($data, $code, $name, $schema);
        $this->app->audit('新增事项类型', 'matter', "{$code} {$name}");
        return $this->ok(['id' => $id], 201);
    }

    public function updateType(string $id): Response
    {
        $this->app->requireAdmin();
        $type = $this->find('matter_types', (int) $id, '事项类型不存在。');
        $data = $this->app->request->body;
        $code = strtoupper(Support::str($data['code'] ?? $type['code']));
        $name = Support::str($data['name'] ?? $type['name']);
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
            'fee_amount' => Support::float($data['feeAmount'] ?? $type['fee_amount'], 0),
            'fee_note' => Support::str($data['feeNote'] ?? $type['fee_note']),
            'certificate_prefix' => Support::str($data['certificatePrefix'] ?? $type['certificate_prefix']),
            'requires_attachment' => Support::bool($data['requiresAttachment'] ?? $type['requires_attachment']) ? 1 : 0,
            'is_active' => Support::bool($data['isActive'] ?? $type['is_active']) ? 1 : 0,
            'sort_order' => Support::int($data['sortOrder'] ?? $type['sort_order']),
        ], 'id = ?', [$type['id']]);
        $this->app->audit('修改事项类型', 'matter', "{$code} {$name}");
        return $this->ok(['ok' => true]);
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
            $managed = Auth::managedOrgUnitIds((int) $member['id']);
            if (!$managed) return $this->paged([], 0, $page, $size);
            $in = implode(',', array_fill(0, count($managed), '?'));
            $where[] = "EXISTS (SELECT 1 FROM matter_steps s WHERE s.matter_id = mt.id AND s.decision = 'Pending' AND s.org_unit_id IN ({$in}))";
            array_push($params, ...$managed);
        } elseif ($scope === 'all' && !Auth::isAdmin((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('只有管理员可以查看全部事项。');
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
        $matter['can_complete'] = $this->canComplete($matter, $member);
        $matter['can_pay'] = $matter['fee_amount'] > 0 && $matter['fee_status'] === 'Unpaid' && (Auth::isAdmin((int) $member['id']) || Auth::canManage((int) $member['id'], (int) $matter['org_unit_id']));
        $matter['can_archive'] = $matter['status'] === 'Completed' && (Auth::isAdmin((int) $member['id']) || Auth::canManage((int) $member['id'], (int) $matter['org_unit_id']));
        $matter['can_cancel'] = (int) $matter['applicant_id'] === (int) $member['id'] && !in_array($matter['status'], ['Completed', 'Archived', 'Cancelled', 'Rejected'], true);
        $matter['can_comment'] = true;
        return $this->ok($matter);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $typeId = Support::int($data['typeId'] ?? 0);
        $type = $this->find('matter_types', $typeId, '事项类型不存在。');
        if (!$type['is_active']) throw new DomainException('该事项类型已停用。');
        $orgId = Support::int($data['orgUnitId'] ?? 0);
        $org = $this->requireOrg($orgId);
        if (!$org['is_active']) throw new DomainException('办理机关已停用。');
        // 大会与常委会非常设，不能作为日常事项的承办机关；其议案统一走提案与全员表决。
        if (in_array($org['type'], ['Assembly', 'StandingCommittee'], true)) {
            throw new DomainException('全体会员大会及其常务机构不承办日常事项，请改用提案与全员表决。');
        }
        $formData = $data['formData'] ?? '{}';
        if (is_array($formData)) $formData = Support::encodeJson($formData);
        MatterRules::validateForm($type['form_schema'], (string) $formData);
        $title = Support::str($data['title'] ?? '');
        if ($title === '') $title = MatterRules::summarize($type['form_schema'], (string) $formData) ?: $type['name'];
        $code = Sequence::next($type['number_prefix'] ?: 'M', (int) date('Y'));
        $now = Support::now();
        $deadline = $type['sla_days'] ? Support::addWorkdays($now, (int) $type['sla_days']) : $now;
        $fee = (float) ($type['fee_amount'] ?? 0);
        $matterId = Db::insert('matters', [
            'code' => $code, 'matter_type_id' => $type['id'], 'title' => $title, 'applicant_id' => $member['id'],
            'org_unit_id' => $orgId, 'form_data' => (string) $formData, 'status' => 'Submitted', 'current_step' => 0,
            'submitted_at' => $now, 'deadline' => $deadline, 'completed_at' => null, 'result' => '',
            'certificate_no' => '', 'receipt_no' => '', 'fee_amount' => $fee,
            'fee_status' => $fee > 0 ? 'Unpaid' : 'NotRequired', 'archived_at' => null, 'archive_ref' => '', 'created_at' => $now,
        ]);
        $steps = $this->buildSteps($type, $orgId);
        foreach ($steps as $i => $step) {
            Db::insert('matter_steps', [
                'matter_id' => $matterId, 'order' => $i + 1, 'org_unit_id' => $step['org_unit_id'],
                'role_code' => $step['role_code'], 'decision' => 'Pending', 'created_at' => $now,
            ]);
        }
        if ($steps) {
            Db::update('matters', ['current_step' => 1], 'id = ?', [$matterId]);
            $first = $steps[0];
            if ($first['org_unit_id']) $this->app->notifyOrgAdmins((int) $first['org_unit_id'], '新事项待审批：' . $title, $code, 'Approval', 'matter', $matterId);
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
        if (!$step) throw new DomainException('没有待审批环节。');
        $approve = Support::bool($this->app->request->input('approve', false));
        $remark = Support::str($this->app->request->input('remark'));
        $now = Support::now();
        Db::begin();
        try {
            Db::update('matter_steps', [
                'decision' => $approve ? 'Approved' : 'Rejected', 'decided_by_id' => $member['id'],
                'decided_at' => $now, 'remark' => $remark,
            ], 'id = ?', [$step['id']]);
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
            }
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->notify((int) $matter['applicant_id'], '事项审批进展：' . $matter['title'], $approve ? '审批通过。' : '审批驳回：' . $remark, 'Approval', 'matter', (int) $matter['id']);
        $this->app->audit($approve ? '批准事项' : '驳回事项', 'matter', $matter['code']);
        return $this->ok(['ok' => true]);
    }

    public function complete(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!$this->canComplete($matter, $member)) throw new \Shuheng\ForbiddenException('您无权办结该事项。');
        if ($matter['fee_amount'] > 0 && $matter['fee_status'] !== 'Paid') throw new DomainException('该事项尚有待缴费用，请先登记收费。');
        $result = Support::str($this->app->request->input('result'));
        if ($result === '') throw new DomainException('请填写办结说明。');
        $type = Db::one('SELECT * FROM matter_types WHERE id = ?', [$matter['matter_type_id']]);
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
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if (!Auth::isAdmin((int) $member['id']) && !Auth::canManage((int) $member['id'], (int) $matter['org_unit_id'])) {
            throw new \Shuheng\ForbiddenException('只有办理机关可以登记收费。');
        }
        if ($matter['fee_amount'] <= 0) throw new DomainException('本事项不收费。');
        if ($matter['fee_status'] === 'Paid') throw new DomainException('本事项已收费。');
        $receipt = Sequence::next('RCPT', (int) date('Y'));
        Db::update('matters', ['fee_status' => 'Paid', 'receipt_no' => $receipt], 'id = ?', [$matter['id']]);
        $this->event($matter['id'], 'paid', "登记收费 {$matter['fee_amount']} 元，票据 {$receipt}", (int) $member['id']);
        $this->app->audit('事项收费', 'matter', "{$matter['code']} {$receipt}");
        return $this->ok(['ok' => true, 'receiptNo' => $receipt]);
    }

    public function archive(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if ($matter['status'] !== 'Completed') throw new DomainException('只有已办结事项可以归档。');
        if (!Auth::isAdmin((int) $member['id']) && !Auth::canManage((int) $member['id'], (int) $matter['org_unit_id'])) {
            throw new \Shuheng\ForbiddenException('只有办理机关可以归档。');
        }
        $ref = Sequence::next('ARC', (int) date('Y'));
        Db::update('matters', ['status' => 'Archived', 'archived_at' => Support::now(), 'archive_ref' => $ref], 'id = ?', [$matter['id']]);
        $this->event($matter['id'], 'archived', "归档 {$ref}", (int) $member['id']);
        $this->app->audit('归档事项', 'matter', $matter['code']);
        return $this->ok(['ok' => true, 'archiveRef' => $ref]);
    }

    public function cancel(string $id): Response
    {
        $member = $this->app->requireMember();
        $matter = $this->find('matters', (int) $id, '事项不存在。');
        if ((int) $matter['applicant_id'] !== (int) $member['id'] && !Auth::isAdmin((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('只能撤销本人发起的事项。');
        }
        if (in_array($matter['status'], ['Completed', 'Archived', 'Cancelled', 'Rejected'], true)) throw new DomainException('该事项已结束，不能撤销。');
        Db::update('matters', ['status' => 'Cancelled'], 'id = ?', [$matter['id']]);
        $this->event($matter['id'], 'cancelled', '申请人撤销事项', (int) $member['id']);
        $this->app->audit('撤销事项', 'matter', $matter['code']);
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
        if ((int) $file['size'] > 20971520) throw new DomainException('附件不得超过 20MB。');
        $name = Support::safeFileName((string) $file['name']);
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
        if ($scope === 'mine') { $where[] = 'mt.applicant_id = ?'; $params[] = $member['id']; }
        elseif ($scope === 'inbox') {
            $managed = Auth::managedOrgUnitIds((int) $member['id']);
            if (!$managed) $where[] = '1=0';
            else {
                $in = implode(',', array_fill(0, count($managed), '?'));
                $where[] = "EXISTS (SELECT 1 FROM matter_steps s WHERE s.matter_id = mt.id AND s.decision = 'Pending' AND s.org_unit_id IN ({$in}))";
                array_push($params, ...$managed);
            }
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
            'fee_amount' => Support::float($data['feeAmount'] ?? 0),
            'fee_note' => Support::str($data['feeNote'] ?? ''),
            'certificate_prefix' => Support::str($data['certificatePrefix'] ?? ''),
            'requires_attachment' => Support::bool($data['requiresAttachment'] ?? false) ? 1 : 0,
            'is_active' => Support::bool($data['isActive'] ?? true) ? 1 : 0,
            'sort_order' => Support::int($data['sortOrder'] ?? 0), 'created_at' => Support::now(),
        ]);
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
        if ($type['approval_mode'] === 'ApproverRole' && $type['approver_role_code']) {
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

    private function canAccess(array $matter, array $member): bool
    {
        if (Auth::isAdmin((int) $member['id'])) return true;
        if ((int) $matter['applicant_id'] === (int) $member['id']) return true;
        if ($matter['org_unit_id'] && Auth::canManage((int) $member['id'], (int) $matter['org_unit_id'])) return true;
        $steps = Db::all('SELECT org_unit_id FROM matter_steps WHERE matter_id = ?', [$matter['id']]);
        foreach ($steps as $step) if (Auth::canManage((int) $member['id'], (int) $step['org_unit_id'])) return true;
        return false;
    }

    private function canApprove(array $matter, array $member): bool
    {
        if ((int) $matter['applicant_id'] === (int) $member['id']) return false;
        $step = Db::one("SELECT * FROM matter_steps WHERE matter_id = ? AND decision = 'Pending' ORDER BY \"order\", id LIMIT 1", [$matter['id']]);
        if (!$step) return false;
        if (Auth::isFounder((int) $member['id'])) return true;
        return Auth::canManage((int) $member['id'], (int) $step['org_unit_id']);
    }

    private function canComplete(array $matter, array $member): bool
    {
        // 有审批链的事项必须逐环批完；即办事项在受理时已被置为 Approved。
        if ($matter['status'] !== 'Approved') return false;
        return Auth::isAdmin((int) $member['id']) || Auth::canManage((int) $member['id'], (int) $matter['org_unit_id']);
    }

    private function event(int $matterId, string $action, string $detail, int $memberId): void
    {
        Db::insert('matter_events', [
            'matter_id' => $matterId, 'action' => $action, 'detail' => $detail, 'by_member_id' => $memberId, 'created_at' => Support::now(),
        ]);
    }
}
