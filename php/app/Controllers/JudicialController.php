<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\ForbiddenException;
use Shuheng\Labels;
use Shuheng\NotFoundException;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 司法程序主控制器（PHP 版）。
 *
 * 与 ASP.NET 版保持同一套业务语义：检举、自诉、公诉三途立案；初步审查后按可能判处之
 * 处罚确定简单、一般、复杂程序；复杂程序设三人审判小组与五人或七人会员裁决团；
 * 证据须编号、质证；听证须有笔录；审判书公示后二十四小时内未明确拒绝上诉者视为上诉；
 * 上诉由中央工作局裁决；执行须待裁判生效；执行异议、再审、赦免、调解、抗诉、回避
 * 与不受欢迎名单分别留痕。所有状态迁移写入 judicial_events，长期保存。
 */
final class JudicialController extends Controller
{
    private const LEVEL_SIMPLE = 'Simple';
    private const LEVEL_NORMAL = 'Normal';
    private const LEVEL_COMPLEX = 'Complex';

    // ── 案件列表与卷宗 ──────────────────────────────────────

    public function index(): Response
    {
        $this->sweepDeemedAppeals();
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $scope = Support::str($this->app->request->query('scope'), 'mine');
        if (!in_array($scope, ['mine', 'all'], true)) $scope = 'mine';
        $where = ['1=1'];
        $params = [];
        if ($scope === 'mine' || !Auth::isJudicial((int) $member['id'])) {
            $where[] = '(d.subject_member_id = ? OR d.complainant_id = ?)';
            array_push($params, $member['id'], $member['id']);
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'd.status = ?'; $params[] = $status; }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('discipline_cases d LEFT JOIN judicial_case_meta m ON m.case_id = d.id', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT d.*, m.procedure_level, m.offense_name, m.proposed_sanction, m.effective_at,
                    s.display_name AS subject
             FROM discipline_cases d
             LEFT JOIN judicial_case_meta m ON m.case_id = d.id
             LEFT JOIN members s ON s.id = d.subject_member_id
             WHERE {$sqlWhere} ORDER BY d.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['procedure_level'] = $row['procedure_level'] ?: self::LEVEL_NORMAL;
            $row['status_label'] = Labels::of($row['status']);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $this->sweepDeemedAppeals();
        $member = $this->app->requireMember();
        $case = $this->loadCase((int) $id);
        if (!$this->canView($case, $member)) throw new ForbiddenException('无权查看该司法案件。');
        return $this->ok($this->caseView($case, $member));
    }

    // ── 立案与分级 ──────────────────────────────────────────

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $data = $this->app->request->body;
        $type = Support::str($data['type'] ?? 'Report');
        if (!in_array($type, ['Report', 'SelfComplaint', 'Prosecution'], true)) throw new DomainException('案件类型无效。');
        if ($type === 'Prosecution' && !Auth::isProsecutor((int) $member['id'])) {
            throw new ForbiddenException('公诉须由中央工作委员会提起。');
        }
        $handle = trim(Support::str($data['subjectHandle'] ?? ''));
        $subject = Db::one("SELECT * FROM members WHERE handle = ? AND status != 'Deleted'", [$handle]);
        if (!$subject) throw new DomainException('被诉人之会内称谓不存在。');
        if ((int) $subject['id'] === (int) $member['id'] && $type !== 'SelfComplaint') {
            throw new DomainException('对自身之陈述应选择自诉。');
        }
        if (Auth::isFounder((int) $subject['id']) && !Auth::isBureau((int) $member['id'])) {
            throw new DomainException('会长、副会长依纲要享有豁免，其责任依罢免与批评程序办理。');
        }
        $summary = Support::str($data['summary'] ?? '');
        if ($summary === '') throw new DomainException('请叙明事实与理由。');
        $proposed = Support::str($data['proposedSanction'] ?? 'None');
        $fine = (float) ($data['fineAmount'] ?? 0);
        $days = Support::int($data['suspensionDays'] ?? 0);
        $confiscation = Support::bool($data['confiscation'] ?? false);
        $level = $this->determineLevel($proposed, $fine, $days, $confiscation);
        $offenseCode = Support::str($data['offenseCode'] ?? '');
        $offense = $offenseCode !== '' ? $this->offense($offenseCode) : null;
        $code = Sequence::next('J', (int) date('Y'));
        $id = Db::insert('discipline_cases', [
            'code' => $code, 'type' => $type, 'subject_member_id' => $subject['id'],
            'complainant_id' => $member['id'],
            'complainant_handle' => Support::bool($data['anonymous'] ?? false) ? '匿名' : $member['handle'],
            'summary' => $summary, 'evidence' => Support::str($data['evidence'] ?? ''),
            'status' => 'Filed', 'investigator_id' => null, 'hearing_at' => '',
            'sanction_type' => 'None', 'decision' => '', 'decision_basis' => '', 'decided_at' => '',
            'is_anonymous_complainant' => Support::bool($data['anonymous'] ?? false) ? 1 : 0,
            'created_at' => Support::now(),
        ]);
        $this->ensureMeta($id);
        Db::update('judicial_case_meta', [
            'procedure_level' => $level, 'offense_code' => $offenseCode,
            'offense_name' => $offense['name'] ?? '', 'proposed_sanction' => $proposed,
            'fine_amount' => $fine, 'suspension_days' => $days, 'confiscation' => $confiscation ? 1 : 0,
            'prosecutor_id' => $type === 'Prosecution' ? $member['id'] : null,
            'prosecution_status' => $type === 'Prosecution' ? 'Filed' : 'None',
        ], 'case_id = ?', [$id]);
        $evidenceText = Support::str($data['evidence'] ?? '');
        if ($evidenceText !== '') {
            Db::insert('judicial_evidence', [
                'case_id' => $id, 'exhibit_no' => 'E-001', 'type' => 'PartyStatement',
                'title' => '立案时提交的证据说明', 'source' => '当事人陈述',
                'description' => $evidenceText, 'file_path' => '', 'hash' => '',
                'collected_by_id' => $member['id'], 'collected_at' => Support::now(),
                'admissibility' => 'Pending', 'examination_note' => '', 'examined_at' => '', 'is_sealed' => 0,
            ]);
        }
        $this->log($id, '立案', '提起', (int) $member['id'], "{$code}（{$type}）");
        $this->app->audit('提起司法案件', 'judicial', "{$code}（{$type}）");
        $this->notifyJudicial('新司法案件', "{$code}：{$summary}", $id);
        return $this->ok(['id' => $id, 'code' => $code, 'status' => 'Filed', 'procedureLevel' => $level], 201);
    }

    public function accept(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if (!in_array($case['status'], ['Filed', 'PreliminaryReview'], true)) {
            throw new DomainException('仅已立案或初步审查中的案件可以受理。');
        }
        $data = $this->app->request->body;
        $proposed = Support::str($data['proposedSanction'] ?? $case['proposed_sanction'] ?? 'None');
        $fine = (float) ($data['fineAmount'] ?? $case['fine_amount'] ?? 0);
        $days = Support::int($data['suspensionDays'] ?? $case['suspension_days'] ?? 0);
        $confiscation = Support::bool($data['confiscation'] ?? $case['confiscation'] ?? false);
        $required = $this->determineLevel($proposed, $fine, $days, $confiscation);
        $level = Support::str($data['procedureLevel'] ?? $required);
        if ($this->levelRank($level) < $this->levelRank($required)) {
            throw new DomainException('拟处处罚已达到更高程序级别，不得降级适用。');
        }
        $offense = null;
        $offenseCode = Support::str($data['offenseCode'] ?? $case['offense_code'] ?? '');
        if ($offenseCode !== '') {
            $offense = $this->offense($offenseCode);
            if (!$this->withinOffense($offense, $proposed, $fine, $days)) {
                throw new DomainException('拟处处罚超出该罪名目录所定幅度。');
            }
        }
        $now = Support::now();
        Db::begin();
        try {
            Db::update('judicial_case_meta', [
                'procedure_level' => $level, 'offense_code' => $offenseCode,
                'offense_name' => $offense['name'] ?? '',
                'proposed_sanction' => $proposed, 'fine_amount' => $fine,
                'suspension_days' => $days, 'confiscation' => $confiscation ? 1 : 0,
                'procedure_note' => Support::str($data['note'] ?? ''),
                'accepted_at' => $now,
            ], 'case_id = ?', [$case['id']]);
            Db::update('discipline_cases', ['status' => 'Accepted'], 'id = ?', [$case['id']]);
            $this->log((int) $case['id'], '受理', '初步审查', (int) $member['id'],
                "程序级别：{$level}；拟处：{$proposed}；审结期限：" . $this->trialDeadline($level, $now));
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        $this->app->audit('受理司法案件', 'judicial', (string) $case['code']);
        return $this->ok(['status' => 'Accepted', 'procedureLevel' => $level, 'acceptedAt' => $now]);
    }

    public function panel(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if (in_array($case['status'], ['Closed', 'Pardoned', 'Rejected'], true)) {
            throw new DomainException('案件已终结，不能组成审判组织。');
        }
        if (!empty($case['trial_started_at'])) throw new DomainException('审判已开始，不能更换审判组织。');
        $data = $this->app->request->body;
        $judgeIds = array_values(array_unique(array_map('intval', (array) ($data['judgeIds'] ?? []))));
        $juryIds = array_values(array_unique(array_map('intval', (array) ($data['juryIds'] ?? []))));
        $level = $case['procedure_level'] ?: self::LEVEL_NORMAL;
        if (!$this->panelSizeValid($level, count($judgeIds))) {
            throw new DomainException('审判小组人数与程序级别不符：简单程序一人或三人，一般程序一至三人，复杂程序三人。');
        }
        if ($level === self::LEVEL_COMPLEX && !in_array(count($juryIds), [5, 7], true)) {
            throw new DomainException('复杂程序须设五人或者七人会员裁决团。');
        }
        if (array_intersect($judgeIds, $juryIds)) {
            throw new DomainException('审判小组成员与会员裁决团成员不得重合。');
        }
        $all = array_values(array_unique(array_merge($judgeIds, $juryIds)));
        if (!$all) throw new DomainException('须选择审判组织成员。');
        $placeholders = implode(',', array_fill(0, count($all), '?'));
        $rows = Db::all("SELECT * FROM members WHERE id IN ({$placeholders}) AND status = 'Active'", $all);
        if (count($rows) !== count($all)) throw new DomainException('审判组织成员须为在册会员。');
        $byId = [];
        foreach ($rows as $row) $byId[(int) $row['id']] = $row;
        $members = [];
        foreach ($all as $mid) $members[] = $byId[$mid];
        foreach ($members as $m) {
            if ((int) $m['id'] === (int) $case['subject_member_id']
                || (int) $m['id'] === (int) $case['complainant_id']
                || (int) $m['id'] === (int) ($case['investigator_id'] ?? 0)) {
                throw new DomainException('当事人、举报人与调查人不得参加审判组织。');
            }
        }
        Db::begin();
        try {
            Db::delete('judicial_panel_members', 'case_id = ?', [$case['id']]);
            $i = 0;
            foreach ($members as $m) {
                $role = ($level === self::LEVEL_COMPLEX && $i >= count($judgeIds))
                    ? 'Jury' : ($i === 0 ? 'Presiding' : 'Judge');
                Db::insert('judicial_panel_members', [
                    'case_id' => $case['id'], 'member_id' => $m['id'], 'role' => $role,
                    'vote' => '', 'opinion' => '', 'is_recused' => 0, 'created_at' => Support::now(),
                ]);
                $i++;
            }
            Db::update('judicial_case_meta', ['trial_panel_size' => count($judgeIds)], 'case_id = ?', [$case['id']]);
            $this->log((int) $case['id'], '审判组织', '组成', (int) $member['id'], implode('、', array_column($members, 'display_name')));
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        return $this->ok(['ok' => true, 'panelSize' => count($judgeIds)]);
    }

    public function indict(string $id): Response
    {
        $member = $this->app->requireMember();
        if (!Auth::isProsecutor((int) $member['id'])) throw new ForbiddenException('公诉须由中央工作委员会提起。');
        $case = $this->loadCase((int) $id);
        if (!in_array($case['status'], ['Filed', 'PreliminaryReview', 'Accepted'], true)) {
            throw new DomainException('当前状态不能提起公诉。');
        }
        $data = $this->app->request->body;
        $charges = Support::str($data['charges'] ?? '');
        if ($charges === '') throw new DomainException('起诉书须载明指控事实。');
        if ((int) Db::val('SELECT COUNT(*) FROM judicial_panel_members WHERE case_id = ?', [$case['id']]) === 0) {
            throw new DomainException('须先组成审判组织。');
        }
        $now = Support::now();
        $days = max(1, min(15, Support::int($data['defenseDays'] ?? 3)));
        Db::begin();
        try {
            Db::update('judicial_case_meta', [
                'prosecutor_id' => Support::int($data['prosecutorId'] ?? $member['id']),
                'prosecution_status' => 'Filed', 'prosecution_decision' => $charges,
                'charges_json' => json_encode(['charges' => $charges], JSON_UNESCAPED_UNICODE),
                'proposed_sanction' => Support::str($data['proposedSanction'] ?? $case['proposed_sanction'] ?? 'None'),
                'fine_amount' => (float) ($data['fineAmount'] ?? $case['fine_amount'] ?? 0),
                'suspension_days' => Support::int($data['suspensionDays'] ?? $case['suspension_days'] ?? 0),
                'confiscation' => Support::bool($data['confiscation'] ?? $case['confiscation'] ?? false) ? 1 : 0,
                'indicted_at' => $now, 'indictment_served_at' => $now,
            ], 'case_id = ?', [$case['id']]);
            Db::update('discipline_cases', ['status' => 'Indicted'], 'id = ?', [$case['id']]);
            Db::insert('judicial_service_records', [
                'case_id' => $case['id'], 'doc_type' => '起诉书', 'method' => 'Platform',
                'served_at' => $now, 'receipt' => '', 'deadline' => Support::afterDays($days),
                'note' => '起诉书公示并送达；受审会员自送达之日起享有陈述、申辩、质证与委托辩护之权。',
                'served_by_id' => $member['id'],
            ]);
            $this->log((int) $case['id'], '公诉', '起诉书送达', (int) $member['id'], $charges);
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        $this->app->notify((int) $case['subject_member_id'], '起诉书已送达',
            "{$case['code']} 已提起公诉。您有权陈述、申辩、质证并委托一名会员辩护。",
            'System', 'judicial', (int) $case['id']);
        return $this->ok(['status' => 'Indicted', 'indictedAt' => $now]);
    }

    public function service(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        $data = $this->app->request->body;
        $docType = Support::str($data['docType'] ?? '');
        if ($docType === '') throw new DomainException('须载明送达文书种类。');
        $now = Support::now();
        $rid = Db::insert('judicial_service_records', [
            'case_id' => $case['id'], 'doc_type' => $docType,
            'method' => Support::str($data['method'] ?? 'Platform'), 'served_at' => $now,
            'receipt' => '', 'deadline' => Support::afterDays(max(0, Support::int($data['deadlineDays'] ?? 0))),
            'note' => Support::str($data['note'] ?? ''), 'served_by_id' => $member['id'],
        ]);
        if (str_contains($docType, '告知') || str_contains($docType, '通知')) {
            Db::update('judicial_case_meta', ['notice_served_at' => $now], 'case_id = ?', [$case['id']]);
        }
        $this->log((int) $case['id'], '送达', $docType, (int) $member['id'], Support::str($data['note'] ?? ''));
        return $this->ok(['id' => $rid, 'servedAt' => $now]);
    }

    // ── 证据、听证、审判 ──────────────────────────────────

    public function evidence(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->loadCase((int) $id);
        $judicial = Auth::isJudicial((int) $member['id']);
        if (!$judicial && (int) $member['id'] !== (int) $case['subject_member_id']
            && (int) $member['id'] !== (int) $case['complainant_id']) {
            throw new ForbiddenException('仅当事人、举报人或司法人员可以提交证据。');
        }
        if (in_array($case['status'], ['Closed', 'Pardoned'], true)) throw new DomainException('案件已终结，不能再提交证据。');
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('须载明证据名称。');
        $no = Support::str($data['exhibitNo'] ?? '');
        if ($no === '') $no = sprintf('E-%03d', (int) Db::val('SELECT COUNT(*) FROM judicial_evidence WHERE case_id = ?', [$case['id']]) + 1);
        $eid = Db::insert('judicial_evidence', [
            'case_id' => $case['id'], 'exhibit_no' => $no,
            'type' => Support::str($data['type'] ?? 'Other'), 'title' => $title,
            'source' => Support::str($data['source'] ?? ''), 'description' => Support::str($data['description'] ?? ''),
            'file_path' => Support::str($data['filePath'] ?? ''), 'hash' => Support::str($data['hash'] ?? ''),
            'collected_by_id' => $member['id'], 'collected_at' => Support::now(),
            'admissibility' => 'Pending', 'examination_note' => '', 'examined_at' => '',
            'is_sealed' => Support::bool($data['isSealed'] ?? false) ? 1 : 0,
        ]);
        $this->log((int) $case['id'], '证据', '提交', (int) $member['id'], "{$no} {$title}");
        return $this->ok(['id' => $eid, 'exhibitNo' => $no], 201);
    }

    public function examineEvidence(string $id, string $evidenceId): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $e = Db::one('SELECT * FROM judicial_evidence WHERE id = ? AND case_id = ?', [(int) $evidenceId, (int) $id]);
        if (!$e) throw new NotFoundException('证据不存在。');
        $data = $this->app->request->body;
        $admissibility = Support::str($data['admissibility'] ?? 'Pending');
        if (!in_array($admissibility, ['Pending', 'Admitted', 'Excluded', 'Disputed'], true)) {
            throw new DomainException('证据采信状态无效。');
        }
        Db::update('judicial_evidence', [
            'admissibility' => $admissibility, 'examination_note' => Support::str($data['note'] ?? ''),
            'examined_at' => Support::now(),
        ], 'id = ?', [$e['id']]);
        $this->log((int) $id, '证据', '质证', (int) $member['id'], "{$e['exhibit_no']}：{$admissibility}");
        return $this->ok(['admissibility' => $admissibility]);
    }

    public function hearing(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if (in_array($case['status'], ['Closed', 'Pardoned', 'Rejected'], true)) throw new DomainException('案件已终结，不能安排听证。');
        $data = $this->app->request->body;
        $at = Support::str($data['hearingAt'] ?? '');
        if ($at === '') throw new DomainException('请选择听证时间。');
        $hid = Db::insert('judicial_hearings', [
            'case_id' => $case['id'], 'scheduled_at' => $at, 'held_at' => '',
            'presided_by_id' => $member['id'], 'participants' => Support::str($data['participants'] ?? ''),
            'is_public' => Support::bool($data['isPublic'] ?? true) ? 1 : 0,
            'transcript' => '', 'statements' => '', 'evidence_note' => '', 'final_statement' => '',
            'absent_note' => '', 'signed_by_id' => null, 'signed_at' => '',
        ]);
        Db::update('discipline_cases', ['hearing_at' => $at, 'status' => 'Hearing'], 'id = ?', [$case['id']]);
        $this->log((int) $case['id'], '听证', '排期', (int) $member['id'], $at);
        $this->app->notify((int) $case['subject_member_id'], '听证通知',
            "{$case['code']} 定于 {$at} 听证。您可亲自参加并委托一名会员代理。", 'System', 'judicial', (int) $case['id']);
        return $this->ok(['id' => $hid, 'scheduledAt' => $at], 201);
    }

    public function recordHearing(string $hearingId): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $hearing = $this->find('judicial_hearings', (int) $hearingId, '听证不存在。');
        $data = $this->app->request->body;
        Db::update('judicial_hearings', [
            'held_at' => Support::str($data['heldAt'] ?? Support::now()),
            'presided_by_id' => Support::int($data['presidedById'] ?? ($hearing['presided_by_id'] ?: $member['id'])),
            'participants' => Support::str($data['participants'] ?? $hearing['participants']),
            'is_public' => Support::bool($data['isPublic'] ?? true) ? 1 : 0,
            'transcript' => Support::str($data['transcript'] ?? ''),
            'statements' => Support::str($data['statements'] ?? ''),
            'evidence_note' => Support::str($data['evidenceNote'] ?? ''),
            'final_statement' => Support::str($data['finalStatement'] ?? ''),
            'absent_note' => Support::str($data['absentNote'] ?? ''),
            'signed_by_id' => $member['id'], 'signed_at' => Support::now(),
        ], 'id = ?', [$hearing['id']]);
        $this->log((int) $hearing['case_id'], '听证', '笔录', (int) $member['id'], "听证 {$hearing['id']}");
        return $this->ok(['id' => $hearing['id']]);
    }

    public function trial(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if (in_array($case['status'], ['Closed', 'Pardoned', 'Rejected'], true)) throw new DomainException('案件已终结。');
        $panel = Db::all('SELECT * FROM judicial_panel_members WHERE case_id = ?', [$case['id']]);
        if (!$panel) throw new DomainException('须先组成审判组织。');
        foreach ($panel as $p) {
            if ((int) ($p['is_recused'] ?? 0) === 1) {
                throw new DomainException('审判组织成员已回避，须重新组成审判组织。');
            }
        }
        if ((int) $case['subject_member_id'] === (int) $member['id']
            || (int) $case['complainant_id'] === (int) $member['id']
            || (int) ($case['investigator_id'] ?? 0) === (int) $member['id']) {
            throw new ForbiddenException('当事人、举报人与调查人不得审判本案。');
        }
        $isPanelMember = false;
        foreach ($panel as $p) {
            if ((int) $p['member_id'] === (int) $member['id'] && ($p['role'] ?? '') !== 'Jury') { $isPanelMember = true; break; }
        }
        if (!$isPanelMember) throw new ForbiddenException('仅本案审判长或者审判员可以宣判并作成审判书，裁决团成员只参与表决。');
        $data = $this->app->request->body;
        $summary = Support::str($data['judgmentSummary'] ?? '');
        $decision = Support::str($data['decision'] ?? '');
        if ($summary === '' || $decision === '') throw new DomainException('审判书须载明事实认定与决定。');
        $sanction = Support::str($data['sanctionType'] ?? 'None');
        $confiscation = Support::bool($data['confiscation'] ?? false);
        if (($sanction === 'Expulsion' || $sanction === 'Confiscation' || $confiscation) && $case['procedure_level'] !== self::LEVEL_COMPLEX) {
            throw new DomainException('开除或者没收个人所得须适用复杂程序。');
        }
        $judges = array_values(array_filter($panel, fn ($p) => in_array($p['role'], ['Presiding', 'Judge'], true)));
        $jury = array_values(array_filter($panel, fn ($p) => $p['role'] === 'Jury'));
        if ($case['procedure_level'] === self::LEVEL_COMPLEX && !in_array(count($jury), [5, 7], true)) {
            throw new DomainException('复杂程序须有五人或者七人会员裁决团。');
        }
        $votes = is_array($data['votes'] ?? null) ? $data['votes'] : [];
        foreach ($votes as $vote) {
            $mid = Support::int($vote['memberId'] ?? 0);
            $value = Support::str($vote['vote'] ?? '');
            $found = false;
            foreach ($panel as $p) {
                if ((int) $p['member_id'] === $mid) {
                    Db::update('judicial_panel_members', [
                        'vote' => $value, 'opinion' => Support::str($vote['opinion'] ?? ''),
                    ], 'id = ?', [$p['id']]);
                    $found = true;
                    break;
                }
            }
            if (!$found) throw new DomainException('表决人不在本案审判组织中。');
        }
        $panel = Db::all('SELECT * FROM judicial_panel_members WHERE case_id = ?', [$case['id']]);
        $guilty = 0; $notGuilty = 0; $juryGuilty = 0; $juryNotGuilty = 0;
        foreach ($panel as $p) {
            if (in_array($p['role'], ['Presiding', 'Judge'], true)) {
                if ($p['vote'] === 'Guilty') $guilty++;
                elseif ($p['vote'] === 'NotGuilty') $notGuilty++;
            } elseif ($p['role'] === 'Jury') {
                if ($p['vote'] === 'Guilty') $juryGuilty++;
                elseif ($p['vote'] === 'NotGuilty') $juryNotGuilty++;
            }
        }
        $judgeCount = count($judges);
        $juryCount = count($jury);
        if ($guilty + $notGuilty < $judgeCount) {
            throw new DomainException('审判小组成员均须表决。');
        }
        if ($juryCount > 0 && $juryGuilty + $juryNotGuilty < $juryCount) {
            throw new DomainException('会员裁决团成员均须表决。');
        }
        // 复杂程序双层表决：审判小组按三人三分之二通过，会员裁决团按过半数通过；
        // 两层都通过才认定违规。简单、一般程序没有裁决团，第二层自动通过。
        $judgePassed = $this->panelPassed($judgeCount, $guilty);
        $juryPassed = $juryCount === 0 || $juryGuilty * 2 > $juryCount;
        $passed = $judgePassed && $juryPassed;
        $finalSanction = $passed ? $sanction : 'None';
        $finalDecision = $passed ? $decision : '证据不足或者表决未达法定多数，认定无违规。';
        $now = Support::now();
        $judgmentNo = Support::str($data['judgmentNo'] ?? '');
        if ($judgmentNo === '') $judgmentNo = sprintf('S-%s-%04d', date('Y'), (int) $case['id']);
        Db::begin();
        try {
            Db::update('judicial_case_meta', [
                'trial_started_at' => Support::str($data['startedAt'] ?? $now),
                'judgment_at' => $now, 'judgment_no' => $judgmentNo,
                'judgment_summary' => $summary, 'judgment_reasoning' => Support::str($data['judgmentReasoning'] ?? ''),
                'fine_amount' => $passed ? (float) ($data['fineAmount'] ?? 0) : 0,
                'suspension_days' => $passed ? Support::int($data['suspensionDays'] ?? 0) : 0,
                'confiscation' => $passed && $confiscation ? 1 : 0,
                'unwelcome_months' => $passed ? Support::int($data['unwelcomeMonths'] ?? 0) : 0,
                'guarantee_required' => $passed && Support::bool($data['guaranteeRequired'] ?? false) ? 1 : 0,
            ], 'case_id = ?', [$case['id']]);
            Db::update('discipline_cases', [
                'status' => $passed ? 'Decided' : 'NoViolation',
                'sanction_type' => $finalSanction, 'decision' => $finalDecision,
                'decision_basis' => Support::str($data['judgmentReasoning'] ?? ''), 'decided_at' => $now,
            ], 'id = ?', [$case['id']]);
            $this->log((int) $case['id'], '审判', '审判书', (int) $member['id'],
                "{$judgmentNo}；审判小组 {$guilty}/{$judgeCount}，裁决团 {$juryGuilty}/{$juryCount}；结论 {$finalSanction}");
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        $this->app->notify((int) $case['subject_member_id'], '审判书已作成',
            "{$case['code']} 已作成审判书。上诉期内未明确拒绝上诉者，视为提起上诉。", 'System', 'judicial', (int) $case['id']);
        return $this->ok(['status' => $passed ? 'Decided' : 'NoViolation', 'judgmentNo' => $judgmentNo, 'sanctionType' => $finalSanction]);
    }

    public function publish(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if (empty($case['judgment_at'])) throw new DomainException('尚未作成审判书。');
        if (!empty($case['judgment_published_at'])) throw new DomainException('审判书已经公示，不能重复公示。');
        $now = Support::now();
        $deadline = gmdate(Support::DATE_FORMAT, strtotime($now . ' +24 hours'));
        Db::update('judicial_case_meta', [
            'is_published' => 1, 'judgment_published_at' => $now, 'appeal_deadline' => $deadline,
            'public_summary' => Support::str($this->app->request->input('publicSummary', $case['judgment_summary'] ?? '')),
        ], 'case_id = ?', [$case['id']]);
        $this->log((int) $case['id'], '审判', '公示', (int) $member['id'], '审判书公示');
        return $this->ok(['judgmentPublishedAt' => $now, 'appealDeadline' => $deadline]);
    }

    // ── 上诉、再审、执行、赦免 ──────────────────────────────

    public function waiveAppeal(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->loadCase((int) $id);
        if ((int) $case['subject_member_id'] !== (int) $member['id']) throw new ForbiddenException('仅受审会员可拒绝上诉。');
        if (empty($case['judgment_published_at'])) throw new DomainException('审判书尚未公示。');
        if (!in_array($case['status'], ['Decided', 'NoViolation'], true)) throw new DomainException('当前状态不能拒绝上诉。');
        if (Db::exists('judicial_appeals', "case_id = ? AND status = 'Pending'", [$case['id']])) {
            throw new DomainException('已有待处理之上诉或者申诉。');
        }
        if (strtotime($case['judgment_published_at']) < strtotime('-24 hours')) {
            throw new DomainException('上诉期已届满，系统将依法视为上诉，不能再拒绝上诉。');
        }
        $now = Support::now();
        Db::update('judicial_case_meta', ['appeal_waived' => 1, 'effective_at' => $now], 'case_id = ?', [$case['id']]);
        $this->log((int) $case['id'], '上诉', '拒绝上诉', (int) $member['id'], '审判书生效');
        return $this->ok(['effectiveAt' => $now]);
    }

    public function appeal(string $id): Response
    {
        $member = $this->app->requireMember();
        $case = $this->loadCase((int) $id);
        if ((int) $case['subject_member_id'] !== (int) $member['id']) throw new ForbiddenException('仅受审会员可提起上诉。');
        if (empty($case['judgment_published_at'])) throw new DomainException('审判书尚未公示，不能提起上诉。');
        if (!in_array($case['status'], ['Decided', 'NoViolation'], true)) throw new DomainException('当前状态不能上诉。');
        if (Db::exists('judicial_appeals', "case_id = ? AND status = 'Pending'", [$case['id']])) throw new DomainException('已有待处理之上诉或者申诉。');
        if (!empty($case['appeal_waived'])) throw new DomainException('已明确拒绝上诉，不得再提起上诉。');
        if (!empty($case['judgment_published_at']) && empty($case['appeal_waived'])
            && empty($case['effective_at']) && strtotime($case['judgment_published_at']) < strtotime('-24 hours')) {
            throw new DomainException('上诉期已届满。');
        }
        $data = $this->app->request->body;
        $content = Support::str($data['content'] ?? '');
        if ($content === '') throw new DomainException('请填写上诉理由。');
        $aid = Db::insert('judicial_appeals', [
            'case_id' => $case['id'], 'member_id' => $member['id'], 'kind' => 'Appeal',
            'content' => $content, 'grounds' => Support::str($data['grounds'] ?? $content),
            'original_decision' => Support::str($case['decision'] ?? ''), 'status' => 'Pending',
            'decision_type' => 'Pending', 'decision' => '', 'reviewed_by_member_id' => null,
            'filed_at' => Support::now(), 'deadline' => Support::afterDays(15), 'decided_at' => '', 'hearing_note' => '',
        ]);
        Db::update('discipline_cases', ['status' => 'Appealed'], 'id = ?', [$case['id']]);
        $this->log((int) $case['id'], '上诉', '提起', (int) $member['id'], Support::str($data['grounds'] ?? $content));
        return $this->ok(['id' => $aid, 'status' => 'Pending'], 201);
    }

    public function reviewAppeal(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        if (!Auth::isBureau((int) $member['id'])) throw new ForbiddenException('上诉、复核与再审属中央工作局职权。');
        $appeal = $this->find('judicial_appeals', (int) $id, '上诉或者申诉不存在。');
        if ($appeal['status'] !== 'Pending') throw new DomainException('该上诉或者申诉已处理。');
        $data = $this->app->request->body;
        $type = Support::str($data['decisionType'] ?? 'Uphold');
        if (!in_array($type, ['Uphold', 'Revoke', 'Modify', 'Remand', 'NoViolation'], true)) {
            throw new DomainException('裁决类型无效。');
        }
        $decision = Support::str($data['decision'] ?? '');
        if ($decision === '') throw new DomainException('须载明裁决理由。');
        $case = $this->loadCase((int) $appeal['case_id']);
        $now = Support::now();
        Db::begin();
        try {
            Db::update('judicial_appeals', [
                'status' => in_array($type, ['Uphold', 'Modify'], true) ? 'Accepted' : 'Rejected',
                'decision_type' => $type, 'decision' => $decision,
                'reviewed_by_member_id' => $member['id'], 'decided_at' => $now,
            ], 'id = ?', [$appeal['id']]);
            if (in_array($type, ['Uphold', 'Modify'], true)) {
                Db::update('discipline_cases', ['status' => 'Decided', 'decision' => $type === 'Modify' ? $decision : $case['decision']], 'id = ?', [$case['id']]);
                Db::update('judicial_case_meta', ['effective_at' => $now], 'case_id = ?', [$case['id']]);
            } elseif (in_array($type, ['Revoke', 'NoViolation'], true)) {
                Db::update('discipline_cases', ['status' => 'Closed', 'sanction_type' => 'None', 'decision' => $decision], 'id = ?', [$case['id']]);
                Db::update('judicial_case_meta', ['closed_at' => $now], 'case_id = ?', [$case['id']]);
                $this->restoreMember($case);
            } else {
                Db::update('discipline_cases', ['status' => 'Trial'], 'id = ?', [$case['id']]);
                Db::update('judicial_case_meta', [
                    'trial_started_at' => null, 'judgment_at' => null, 'judgment_published_at' => null,
                    'appeal_deadline' => null, 'effective_at' => null,
                ], 'case_id = ?', [$case['id']]);
            }
            $this->log((int) $case['id'], '上诉/再审', $type, (int) $member['id'], $decision);
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        $this->app->notify((int) $appeal['member_id'], '上诉裁决',
            "{$case['code']} 裁决：{$type}。{$decision}", 'System', 'judicial', (int) $case['id']);
        return $this->ok(['status' => $type]);
    }

    public function retrial(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        if (!Auth::isBureau((int) $member['id'])) throw new ForbiddenException('再审属中央工作局职权。');
        $case = $this->loadCase((int) $id);
        $grounds = Support::str($this->app->request->input('grounds', ''));
        if ($grounds === '') throw new DomainException('须载明再审事由。');
        Db::insert('judicial_appeals', [
            'case_id' => $case['id'], 'member_id' => $case['subject_member_id'], 'kind' => 'Retrial',
            'content' => $grounds, 'grounds' => $grounds, 'original_decision' => $case['decision'] ?? '',
            'status' => 'Pending', 'decision_type' => 'Pending', 'decision' => '',
            'reviewed_by_member_id' => null, 'filed_at' => Support::now(),
            'deadline' => Support::afterDays(15), 'decided_at' => '', 'hearing_note' => '',
        ]);
        Db::update('discipline_cases', ['status' => 'Retrial'], 'id = ?', [$case['id']]);
        $this->log((int) $case['id'], '再审', '启动', (int) $member['id'], $grounds);
        return $this->ok(['status' => 'Retrial']);
    }

    public function execute(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if (($case['sanction_type'] ?? 'None') === 'None' || $case['status'] === 'NoViolation') throw new DomainException('无处罚内容，无需执行。');
        if (!in_array($case['status'], ['Decided', 'Executing'], true)) throw new DomainException('仅已决且生效之案件可以执行。');
        if (Db::exists('judicial_appeals', "case_id = ? AND status = 'Pending'", [$case['id']])) throw new DomainException('上诉或者申诉未决，不得执行。');
        if (empty($case['effective_at']) && empty($case['appeal_waived'])
            && (empty($case['appeal_deadline']) || strtotime($case['appeal_deadline']) > time())) {
            throw new DomainException('上诉期未满且未放弃上诉，不得执行。');
        }
        $data = $this->app->request->body;
        $execution = Db::one("SELECT * FROM judicial_executions WHERE case_id = ? AND status IN ('Pending','Serving') ORDER BY id DESC", [$case['id']]);
        $now = Support::now();
        Db::begin();
        try {
            if ($execution) {
                Db::update('judicial_executions', [
                    'status' => 'Serving', 'measures' => Support::str($data['measures'] ?? ''),
                    'fine_amount' => (float) ($data['fineAmount'] ?? $case['fine_amount'] ?? 0),
                    'fine_paid' => (float) ($data['finePaid'] ?? 0),
                    'suspended_until' => Support::str($data['suspendedUntil'] ?? ''),
                    'note' => Support::str($data['note'] ?? ''), 'started_at' => $now,
                ], 'id = ?', [$execution['id']]);
            } else {
                $eid = Db::insert('judicial_executions', [
                    'case_id' => $case['id'], 'status' => 'Serving',
                    'measures' => Support::str($data['measures'] ?? ''),
                    'fine_amount' => (float) ($data['fineAmount'] ?? $case['fine_amount'] ?? 0),
                    'fine_paid' => (float) ($data['finePaid'] ?? 0),
                    'suspended_until' => Support::str($data['suspendedUntil'] ?? ''),
                    'started_at' => $now, 'completed_at' => '', 'note' => Support::str($data['note'] ?? ''),
                    'published_at' => '', 'created_by_id' => $member['id'],
                ]);
                $execution = ['id' => $eid];
            }
            Db::update('discipline_cases', ['status' => 'Executing'], 'id = ?', [$case['id']]);
            Db::update('judicial_case_meta', [
                'execution_started_at' => $now, 'effective_at' => $case['effective_at'] ?: $now,
            ], 'case_id = ?', [$case['id']]);
            $sanction = (string) ($case['sanction_type'] ?? 'None');
            if (in_array($sanction, ['Expulsion', 'Suspension', 'ExpulsionSuspended'], true)) {
                $status = $sanction === 'Expulsion' ? 'Banned' : 'Suspended';
                Db::update('members', ['status' => $status], 'id = ?', [$case['subject_member_id']]);
            }
            if ($sanction === 'Expulsion') $this->createExpulsionVote($case);
            $months = (int) ($case['unwelcome_months'] ?? 0);
            if ($months > 0) {
                Db::insert('unwelcome_list_entries', [
                    'member_id' => $case['subject_member_id'], 'case_id' => $case['id'],
                    'reason' => (string) ($case['decision'] ?? ''),
                    'start_at' => $now, 'end_at' => gmdate(Support::DATE_FORMAT, strtotime("+{$months} months")),
                    'is_active' => 1, 'removed_at' => '', 'created_at' => $now,
                ]);
            }
            $this->log((int) $case['id'], '执行', '启动', (int) $member['id'], Support::str($data['measures'] ?? ''));
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        $this->app->notify((int) $case['subject_member_id'], '执行通知',
            "{$case['code']} 已进入执行程序：" . Support::str($data['measures'] ?? ''), 'System', 'judicial', (int) $case['id']);
        return $this->ok(['id' => $execution['id'], 'status' => 'Serving']);
    }

    public function completeExecution(string $executionId): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $execution = $this->find('judicial_executions', (int) $executionId, '执行记录不存在。');
        if (in_array($execution['status'], ['Completed', 'Corrected'], true)) throw new DomainException('执行已终结。');
        $case = $this->loadCase((int) $execution['case_id']);
        if (($case['sanction_type'] ?? '') === 'Expulsion'
            && Db::exists('votes', "related_type = 'discipline' AND related_id = ? AND status = 'Active'", [$case['id']])) {
            throw new DomainException('除名表决尚未结束，不能终结执行。');
        }
        $now = Support::now();
        Db::update('judicial_executions', ['status' => 'Completed', 'completed_at' => $now], 'id = ?', [$execution['id']]);
        Db::update('discipline_cases', ['status' => 'Closed'], 'id = ?', [$case['id']]);
        Db::update('judicial_case_meta', ['execution_completed_at' => $now, 'closed_at' => $now], 'case_id = ?', [$case['id']]);
        if (in_array($case['sanction_type'] ?? '', ['Suspension', 'ExpulsionSuspended'], true)) $this->restoreMember($case);
        $this->log((int) $case['id'], '执行', '终结', (int) $member['id'], (string) $execution['measures']);
        return $this->ok(['status' => 'Completed']);
    }

    public function objection(string $executionId): Response
    {
        $member = $this->app->requireMember();
        $execution = $this->find('judicial_executions', (int) $executionId, '执行记录不存在。');
        $case = $this->loadCase((int) $execution['case_id']);
        if (!in_array((int) $member['id'], [(int) $case['subject_member_id'], (int) $case['complainant_id']], true)) {
            throw new ForbiddenException('仅当事人或者利害关系人可以提出执行异议。');
        }
        $reason = Support::str($this->app->request->input('reason', ''));
        if ($reason === '') throw new DomainException('须载明异议理由。');
        $oid = Db::insert('execution_objections', [
            'execution_id' => $execution['id'], 'member_id' => $member['id'], 'reason' => $reason,
            'status' => 'Pending', 'decision' => '', 'created_at' => Support::now(),
            'decided_at' => '', 'decided_by_id' => null,
        ]);
        Db::update('judicial_executions', ['status' => 'Objected'], 'id = ?', [$execution['id']]);
        $this->log((int) $case['id'], '执行', '异议', (int) $member['id'], $reason);
        return $this->ok(['id' => $oid], 201);
    }

    public function decideObjection(string $objectionId): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $objection = $this->find('execution_objections', (int) $objectionId, '执行异议不存在。');
        if ($objection['status'] !== 'Pending') throw new DomainException('异议已处理。');
        $data = $this->app->request->body;
        $sustained = Support::bool($data['sustained'] ?? false);
        $decision = Support::str($data['decision'] ?? '');
        if ($decision === '') throw new DomainException('须载明异议裁决。');
        $execution = $this->find('judicial_executions', (int) $objection['execution_id'], '执行记录不存在。');
        $case = $this->loadCase((int) $execution['case_id']);
        Db::begin();
        try {
            Db::update('execution_objections', [
                'status' => $sustained ? 'Sustained' : 'Dismissed', 'decision' => $decision,
                'decided_at' => Support::now(), 'decided_by_id' => $member['id'],
            ], 'id = ?', [$objection['id']]);
            Db::update('judicial_executions', ['status' => $sustained ? 'Corrected' : 'Serving'], 'id = ?', [$execution['id']]);
            if ($sustained) {
                $now = Support::now();
                Db::update('judicial_executions', ['completed_at' => $now], 'id = ?', [$execution['id']]);
                Db::update('discipline_cases', ['status' => 'Closed'], 'id = ?', [$case['id']]);
                Db::update('judicial_case_meta', ['execution_completed_at' => $now, 'closed_at' => $now], 'case_id = ?', [$case['id']]);
                $this->restoreMember($case);
            }
            $this->log((int) $case['id'], '执行', '异议裁决', (int) $member['id'], $decision);
            Db::commit();
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
        return $this->ok(['status' => $sustained ? 'Sustained' : 'Dismissed']);
    }

    public function pardon(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        if (!Auth::isBureau((int) $member['id'])) throw new ForbiddenException('赦免属中央工作局职权。');
        $case = $this->loadCase((int) $id);
        if ((int) $case['subject_member_id'] === (int) $member['id']) throw new DomainException('不得赦免自身案件。');
        if (Db::exists('judicial_appeals', "case_id = ? AND status = 'Pending'", [$case['id']])) {
            throw new DomainException('上诉或者申诉未决，不得赦免。');
        }
        if (Auth::isFounder((int) $case['subject_member_id'])) throw new DomainException('赦免不适用于会长与副会长。');
        $data = $this->app->request->body;
        $reason = Support::str($data['reason'] ?? '');
        if ($reason === '') throw new DomainException('须载明赦免理由。');
        $type = Support::str($data['type'] ?? 'Special');
        $code = 'PA-' . date('Y') . '-' . str_pad((string) $case['id'], 4, '0', STR_PAD_LEFT);
        $pid = Db::insert('pardon_orders', [
            'code' => $code, 'type' => $type, 'target_member_id' => $case['subject_member_id'],
            'scope' => Support::str($data['scope'] ?? $case['offense_name'] ?? ''), 'reason' => $reason,
            'effective_at' => Support::now(), 'order_text' => Support::str($data['orderText'] ?? $reason),
            'case_id' => $case['id'], 'created_by_id' => $member['id'], 'created_at' => Support::now(),
        ]);
        Db::update('discipline_cases', ['status' => 'Pardoned', 'sanction_type' => 'None'], 'id = ?', [$case['id']]);
        Db::update('judicial_case_meta', ['pardon_id' => $pid], 'case_id = ?', [$case['id']]);
        $this->restoreMember($case);
        $this->log((int) $case['id'], '赦免', $type, (int) $member['id'], $reason);
        return $this->ok(['id' => $pid, 'code' => $code]);
    }

    public function close(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $case = $this->loadCase((int) $id);
        if ($case['status'] === 'Closed') throw new DomainException('案件已结案。');
        if (!in_array($case['status'], ['Decided', 'NoViolation', 'Pardoned'], true)) {
            throw new DomainException('仅已决、无违规或者已赦免之案件可以结案。');
        }
        if (Db::exists('judicial_appeals', "case_id = ? AND status = 'Pending'", [$case['id']])) {
            throw new DomainException('上诉或者申诉未决，不得结案。');
        }
        if (($case['sanction_type'] ?? 'None') !== 'None' && !in_array($case['status'], ['Closed', 'NoViolation'], true)) {
            throw new DomainException('有处罚内容之案件须完成执行或者赦免后方可结案。');
        }
        Db::update('discipline_cases', ['status' => 'Closed'], 'id = ?', [$case['id']]);
        Db::update('judicial_case_meta', ['closed_at' => Support::now()], 'case_id = ?', [$case['id']]);
        $this->log((int) $case['id'], '结案', '终结', (int) $member['id'], '');
        return $this->ok(['status' => 'Closed']);
    }

    // ── 辅助程序：调解、抗诉、回避、罪名、名单 ─────────────

    public function offenses(): Response
    {
        $this->app->requireMember();
        return $this->ok(Db::all('SELECT * FROM offense_definitions ORDER BY code'));
    }

    public function upsertOffense(): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $data = $this->app->request->body;
        $code = Support::str($data['code'] ?? '');
        $name = Support::str($data['name'] ?? '');
        if ($code === '' || $name === '') throw new DomainException('罪名代码与名称不能为空。');
        $row = Db::one('SELECT * FROM offense_definitions WHERE code = ?', [$code]);
        $payload = [
            'name' => $name, 'article' => Support::str($data['article'] ?? ''),
            'min_sanction' => Support::str($data['minSanction'] ?? 'Warning'),
            'max_sanction' => Support::str($data['maxSanction'] ?? 'Warning'),
            'fine_min' => (float) ($data['fineMin'] ?? 0), 'fine_max' => (float) ($data['fineMax'] ?? 0),
            'suspension_min_days' => Support::int($data['suspensionMinDays'] ?? 0),
            'suspension_max_days' => Support::int($data['suspensionMaxDays'] ?? 0),
            'allows_confiscation' => Support::bool($data['allowsConfiscation'] ?? false) ? 1 : 0,
            'allows_expulsion' => Support::bool($data['allowsExpulsion'] ?? false) ? 1 : 0,
            'allows_unwelcome_list' => Support::bool($data['allowsUnwelcomeList'] ?? false) ? 1 : 0,
            'is_active' => Support::bool($data['isActive'] ?? true) ? 1 : 0,
            'notes' => Support::str($data['notes'] ?? ''),
        ];
        if ($row) { Db::update('offense_definitions', $payload, 'id = ?', [$row['id']]); $id = $row['id']; }
        else { $payload['code'] = $code; $id = Db::insert('offense_definitions', $payload); }
        $this->app->audit('维护罪名目录', 'judicial', $code);
        return $this->ok(['id' => $id, 'code' => $code]);
    }

    public function mediations(): Response
    {
        $member = $this->app->requireMember();
        $judicial = Auth::isJudicial((int) $member['id']);
        $sql = "SELECT m.*, a.display_name AS applicant, r.display_name AS respondent, d.display_name AS mediator
                FROM mediation_cases m JOIN members a ON a.id = m.applicant_id
                JOIN members r ON r.id = m.respondent_id LEFT JOIN members d ON d.id = m.mediator_id";
        $params = [];
        if (!$judicial || Support::str($this->app->request->query('scope')) === 'mine') {
            $sql .= ' WHERE m.applicant_id = ? OR m.respondent_id = ? OR m.mediator_id = ?';
            $params = [$member['id'], $member['id'], $member['id']];
        }
        return $this->ok(Db::all($sql . ' ORDER BY m.id DESC LIMIT 200', $params));
    }

    public function createMediation(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $data = $this->app->request->body;
        $respondent = Db::one("SELECT * FROM members WHERE handle = ? AND status = 'Active'", [Support::str($data['respondentHandle'] ?? '')]);
        if (!$respondent) throw new DomainException('调解相对方不存在。');
        if ((int) $respondent['id'] === (int) $member['id']) throw new DomainException('不能与自身调解。');
        $subject = Support::str($data['subject'] ?? '');
        if ($subject === '') throw new DomainException('须叙明纠纷事项。');
        $code = Sequence::next('M', (int) date('Y'));
        $id = Db::insert('mediation_cases', [
            'code' => $code, 'applicant_id' => $member['id'], 'respondent_id' => $respondent['id'],
            'subject' => $subject, 'status' => 'Requested', 'mediator_id' => null,
            'agreement' => '', 'failure_note' => '', 'related_case_id' => null,
            'created_at' => Support::now(), 'closed_at' => '',
        ]);
        $this->app->audit('申请调解', 'judicial', $code);
        $this->app->notify((int) $respondent['id'], '调解申请', "{$code}：{$subject}", 'System', 'mediation', $id);
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function assignMediator(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $mediation = $this->find('mediation_cases', (int) $id, '调解不存在。');
        if (in_array($mediation['status'], ['Settled', 'Failed', 'Withdrawn'], true)) throw new DomainException('调解已终结。');
        $mediatorId = Support::int($this->app->request->input('mediatorId', 0));
        $mediator = Db::one("SELECT * FROM members WHERE id = ? AND status = 'Active'", [$mediatorId]);
        if (!$mediator) throw new DomainException('调解员须为在册会员。');
        if (in_array($mediatorId, [(int) $mediation['applicant_id'], (int) $mediation['respondent_id']], true)) {
            throw new DomainException('调解员不得为纠纷当事人。');
        }
        Db::update('mediation_cases', ['mediator_id' => $mediatorId, 'status' => 'Mediating'], 'id = ?', [$mediation['id']]);
        $this->app->audit('指定调解员', 'judicial', $mediation['code']);
        return $this->ok(['status' => 'Mediating', 'mediatorId' => $mediatorId]);
    }

    public function settleMediation(string $id): Response
    {
        $member = $this->app->requireMember();
        $mediation = $this->find('mediation_cases', (int) $id, '调解不存在。');
        if (!Auth::isJudicial((int) $member['id']) && (int) ($mediation['mediator_id'] ?? 0) !== (int) $member['id']) {
            throw new ForbiddenException('仅调解员或者司法人员可以记录调解结果。');
        }
        if (in_array($mediation['status'], ['Settled', 'Failed'], true)) throw new DomainException('调解已终结。');
        $data = $this->app->request->body;
        $settled = Support::bool($data['settled'] ?? false);
        Db::update('mediation_cases', [
            'status' => $settled ? 'Settled' : 'Failed',
            'agreement' => $settled ? Support::str($data['agreement'] ?? '') : '',
            'failure_note' => $settled ? '' : Support::str($data['failureNote'] ?? ''),
            'closed_at' => Support::now(),
        ], 'id = ?', [$mediation['id']]);
        $this->app->audit('记录调解结果', 'judicial', $mediation['code']);
        return $this->ok(['status' => $settled ? 'Settled' : 'Failed']);
    }

    public function protests(): Response
    {
        $member = $this->app->requireMember();
        if (!Auth::isJudicialInspector((int) $member['id']) && !Auth::isBureau((int) $member['id'])) {
            throw new ForbiddenException('仅司法监察员或者中央工作局可以查看抗诉。');
        }
        return $this->ok(Db::all(
            'SELECT p.*, m.display_name AS inspector FROM judicial_protests p JOIN members m ON m.id = p.inspector_id ORDER BY p.id DESC'
        ));
    }

    public function createProtest(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        if (!Auth::isJudicialInspector((int) $member['id'])) throw new ForbiddenException('抗诉须由司法监察员提出。');
        $data = $this->app->request->body;
        $grounds = Support::str($data['grounds'] ?? '');
        if ($grounds === '') throw new DomainException('须载明抗诉事由。');
        $code = Sequence::next('K', (int) date('Y'));
        $id = Db::insert('judicial_protests', [
            'code' => $code, 'inspector_id' => $member['id'], 'scope' => Support::str($data['scope'] ?? ''),
            'grounds' => $grounds, 'status' => 'Filed', 'decision' => '',
            'created_at' => Support::now(), 'decided_at' => '', 'decided_by_id' => null,
        ]);
        $this->app->audit('提出抗诉', 'judicial', $code);
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function reviewProtest(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        if (!Auth::isBureau((int) $member['id'])) throw new ForbiddenException('抗诉由中央工作局审议。');
        $protest = $this->find('judicial_protests', (int) $id, '抗诉不存在。');
        if (in_array($protest['status'], ['Upheld', 'Rejected'], true)) throw new DomainException('抗诉已审议。');
        $data = $this->app->request->body;
        $upheld = Support::bool($data['upheld'] ?? false);
        $decision = Support::str($data['decision'] ?? '');
        if ($decision === '') throw new DomainException('须载明审议结论。');
        Db::update('judicial_protests', [
            'status' => $upheld ? 'Upheld' : 'Rejected', 'decision' => $decision,
            'decided_at' => Support::now(), 'decided_by_id' => $member['id'],
        ], 'id = ?', [$protest['id']]);
        $this->app->audit('审议抗诉', 'judicial', $protest['code']);
        return $this->ok(['status' => $upheld ? 'Upheld' : 'Rejected']);
    }

    public function recusals(): Response
    {
        $member = $this->app->requireMember();
        $judicial = Auth::isJudicial((int) $member['id']);
        $sql = 'SELECT r.*, t.display_name AS target, q.display_name AS requester
                FROM recusal_requests r JOIN members t ON t.id = r.target_member_id
                JOIN members q ON q.id = r.requested_by_id';
        $params = [];
        if (!$judicial) { $sql .= ' WHERE r.target_member_id = ? OR r.requested_by_id = ?'; $params = [$member['id'], $member['id']]; }
        return $this->ok(Db::all($sql . ' ORDER BY r.id DESC LIMIT 200', $params));
    }

    public function createRecusal(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $data = $this->app->request->body;
        $reason = Support::str($data['reason'] ?? '');
        if ($reason === '') throw new DomainException('须载明回避理由。');
        $targetId = Support::int($data['targetMemberId'] ?? 0);
        $target = Db::one("SELECT * FROM members WHERE id = ? AND status = 'Active'", [$targetId]);
        if (!$target) throw new DomainException('被申请回避人须为在册会员。');
        $caseId = Support::int($data['caseId'] ?? 0) ?: null;
        if ($caseId !== null && !Db::exists('discipline_cases', 'id = ?', [$caseId])) throw new NotFoundException('案件不存在。');
        $id = Db::insert('recusal_requests', [
            'case_id' => $caseId, 'target_member_id' => $targetId, 'requested_by_id' => $member['id'],
            'reason' => $reason, 'status' => 'Requested', 'decision' => '',
            'created_at' => Support::now(), 'decided_at' => '', 'decided_by_id' => null,
        ]);
        $this->app->audit('申请回避', 'judicial', "{$target['display_name']}：{$reason}");
        return $this->ok(['id' => $id], 201);
    }

    public function decideRecusal(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $recusal = $this->find('recusal_requests', (int) $id, '回避申请不存在。');
        if ($recusal['status'] !== 'Requested') throw new DomainException('回避申请已处理。');
        if (!Auth::isBureau((int) $member['id']) && !Auth::isJudicial((int) $member['id'])) {
            throw new ForbiddenException('须由司法人员或者中央工作局决定回避。');
        }
        if ((int) $recusal['target_member_id'] === (int) $member['id']) throw new ForbiddenException('不得决定自身回避。');
        $data = $this->app->request->body;
        $granted = Support::bool($data['granted'] ?? false);
        $decision = Support::str($data['decision'] ?? '');
        if ($decision === '') throw new DomainException('须载明回避决定。');
        Db::update('recusal_requests', [
            'status' => $granted ? 'Granted' : 'Denied', 'decision' => $decision,
            'decided_at' => Support::now(), 'decided_by_id' => $member['id'],
        ], 'id = ?', [$recusal['id']]);
        if ($granted && $recusal['case_id']) {
            Db::update('judicial_panel_members', ['is_recused' => 1],
                'case_id = ? AND member_id = ?', [$recusal['case_id'], $recusal['target_member_id']]);
        }
        $this->app->audit('决定回避', 'judicial', $decision);
        return $this->ok(['status' => $granted ? 'Granted' : 'Denied']);
    }

    public function unwelcome(): Response
    {
        $this->app->requireMember();
        return $this->ok(Db::all(
            "SELECT u.*, m.display_name AS member FROM unwelcome_list_entries u JOIN members m ON m.id = u.member_id
             WHERE u.is_active = 1 AND (u.end_at = '' OR u.end_at > ?) ORDER BY u.start_at DESC",
            [Support::now()]
        ));
    }

    public function addUnwelcome(): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $data = $this->app->request->body;
        $mid = Support::int($data['memberId'] ?? 0);
        if (Auth::isFounder($mid)) throw new DomainException('会长、副会长不适用不受欢迎名单。');
        $reason = Support::str($data['reason'] ?? '');
        if ($reason === '') throw new DomainException('须载明列入理由。');
        $months = max(1, min(60, Support::int($data['months'] ?? 12)));
        $id = Db::insert('unwelcome_list_entries', [
            'member_id' => $mid, 'case_id' => Support::int($data['caseId'] ?? 0) ?: null,
            'reason' => $reason, 'start_at' => Support::now(),
            'end_at' => gmdate(Support::DATE_FORMAT, strtotime("+{$months} months")),
            'is_active' => 1, 'removed_at' => '', 'created_at' => Support::now(),
        ]);
        $this->app->audit('列入不受欢迎名单', 'judicial', $reason);
        return $this->ok(['id' => $id], 201);
    }

    public function removeUnwelcome(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->requireJudicial($member);
        $entry = $this->find('unwelcome_list_entries', (int) $id, '名单记录不存在。');
        Db::update('unwelcome_list_entries', ['is_active' => 0, 'removed_at' => Support::now()], 'id = ?', [$entry['id']]);
        $this->app->audit('移出不受欢迎名单', 'judicial', (string) $entry['reason']);
        return $this->ok(['isActive' => false]);
    }

    // ── 内部工具 ────────────────────────────────────────────

    /**
     * 公示后二十四小时内未明确拒绝上诉的，视为提起上诉。
     * 采用读取时补扫，避免 PHP 侧依赖常驻计划任务。
     */
    private function sweepDeemedAppeals(): void
    {
        $cutoff = gmdate(Support::DATE_FORMAT, strtotime('-24 hours'));
        $rows = Db::all(
            "SELECT d.id, d.subject_member_id, d.decision
             FROM discipline_cases d
             JOIN judicial_case_meta m ON m.case_id = d.id
             WHERE m.judgment_published_at <> '' AND m.judgment_published_at < ?
               AND m.appeal_waived = 0
               AND (m.effective_at IS NULL OR m.effective_at = '')
               AND d.status IN ('Decided', 'NoViolation')
               AND NOT EXISTS (
                   SELECT 1 FROM judicial_appeals a WHERE a.case_id = d.id AND a.kind = 'Appeal'
               )
             LIMIT 200",
            [$cutoff]
        );
        if (!$rows) return;
        Db::begin();
        try {
            foreach ($rows as $row) {
                Db::insert('judicial_appeals', [
                    'case_id' => (int) $row['id'],
                    'member_id' => (int) $row['subject_member_id'],
                    'kind' => 'Appeal',
                    'content' => '审判书公示后二十四小时内未明确拒绝上诉，依法视为提起上诉。',
                    'grounds' => '纲要第三十五章：公示后二十四小时内未明确拒绝上诉者，视为上诉。',
                    'original_decision' => (string) ($row['decision'] ?? ''),
                    'status' => 'Pending',
                    'deadline' => Support::afterMinutes(15 * 24 * 60),
                ]);
                Db::update('discipline_cases', ['status' => 'Appealed'], 'id = ?', [(int) $row['id']]);
                $this->log((int) $row['id'], '上诉', '视为上诉', (int) $row['subject_member_id'],
                    '公示期满未明确拒绝，系统自动登记上诉。');
            }
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
    }

    private function loadCase(int $id): array
    {
        $case = Db::one(
            'SELECT d.*, m.procedure_level, m.offense_code, m.offense_name, m.charges_json,
                    m.proposed_sanction, m.fine_amount, m.suspension_days, m.confiscation,
                    m.unwelcome_months, m.guarantee_required, m.prosecutor_id, m.prosecution_status,
                    m.prosecution_decision, m.accepted_at, m.indicted_at, m.indictment_served_at,
                    m.notice_served_at, m.trial_started_at, m.judgment_at, m.judgment_published_at,
                    m.appeal_deadline, m.appeal_waived, m.effective_at, m.execution_started_at,
                    m.execution_completed_at, m.closed_at, m.judgment_no, m.judgment_summary,
                    m.judgment_reasoning, m.defense_agent_id, m.defense_statement, m.trial_panel_size,
                    m.is_published, m.public_summary, m.pardon_id, m.mediation_id, m.procedure_note
             FROM discipline_cases d LEFT JOIN judicial_case_meta m ON m.case_id = d.id WHERE d.id = ?',
            [$id]
        );
        if (!$case) throw new NotFoundException('司法案件不存在。');
        $this->ensureMeta($id);
        $case = Db::one(
            'SELECT d.*, m.procedure_level, m.offense_code, m.offense_name, m.charges_json,
                    m.proposed_sanction, m.fine_amount, m.suspension_days, m.confiscation,
                    m.unwelcome_months, m.guarantee_required, m.prosecutor_id, m.prosecution_status,
                    m.prosecution_decision, m.accepted_at, m.indicted_at, m.indictment_served_at,
                    m.notice_served_at, m.trial_started_at, m.judgment_at, m.judgment_published_at,
                    m.appeal_deadline, m.appeal_waived, m.effective_at, m.execution_started_at,
                    m.execution_completed_at, m.closed_at, m.judgment_no, m.judgment_summary,
                    m.judgment_reasoning, m.defense_agent_id, m.defense_statement, m.trial_panel_size,
                    m.is_published, m.public_summary, m.pardon_id, m.mediation_id, m.procedure_note
             FROM discipline_cases d LEFT JOIN judicial_case_meta m ON m.case_id = d.id WHERE d.id = ?',
            [$id]
        ) ?: throw new NotFoundException('司法案件不存在。');
        $case['procedure_level'] = $case['procedure_level'] ?: self::LEVEL_NORMAL;
        return $case;
    }

    private function ensureMeta(int $caseId): void
    {
        if (!Db::exists('judicial_case_meta', 'case_id = ?', [$caseId])) {
            Db::insert('judicial_case_meta', ['case_id' => $caseId]);
        }
    }

    private function caseView(array $case, array $member): array
    {
        $judicial = Auth::isJudicial((int) $member['id']);
        $bureau = Auth::isBureau((int) $member['id']);
        $inspector = Auth::isJudicialInspector((int) $member['id']);
        $case['subject'] = $this->memberName((int) $case['subject_member_id']);
        $case['complainant'] = ((int) $case['is_anonymous_complainant'] === 1 && !$judicial)
            ? '匿名' : $this->memberName((int) $case['complainant_id']);
        $case['prosecutor'] = $this->memberName((int) ($case['prosecutor_id'] ?? 0));
        $case['defense_agent'] = $this->memberName((int) ($case['defense_agent_id'] ?? 0));
        $case['status_label'] = Labels::of($case['status']);
        $case['panel'] = Db::all(
            'SELECT p.*, m.display_name AS name FROM judicial_panel_members p JOIN members m ON m.id = p.member_id
             WHERE p.case_id = ? ORDER BY p.id', [$case['id']]
        );
        $case['evidence_summary'] = (string) ($case['evidence'] ?? '');
        $case['evidence_items'] = Db::all(
            'SELECT e.*, m.display_name AS collected_by FROM judicial_evidence e LEFT JOIN members m ON m.id = e.collected_by_id
             WHERE e.case_id = ? ORDER BY e.id', [$case['id']]
        );
        $case['hearings'] = Db::all('SELECT * FROM judicial_hearings WHERE case_id = ? ORDER BY scheduled_at', [$case['id']]);
        $case['services'] = Db::all('SELECT * FROM judicial_service_records WHERE case_id = ? ORDER BY id DESC', [$case['id']]);
        $executions = Db::all('SELECT * FROM judicial_executions WHERE case_id = ? ORDER BY id DESC', [$case['id']]);
        foreach ($executions as &$execution) {
            $execution['objections'] = Db::all(
                'SELECT * FROM execution_objections WHERE execution_id = ? ORDER BY id', [$execution['id']]
            );
        }
        $case['executions'] = $executions;
        $case['participants'] = Db::all('SELECT * FROM judicial_participants WHERE case_id = ?', [$case['id']]);
        $case['appeals'] = Db::all('SELECT * FROM judicial_appeals WHERE case_id = ? ORDER BY id DESC', [$case['id']]);
        $case['events'] = Db::all(
            'SELECT e.*, m.display_name AS actor FROM judicial_events e LEFT JOIN members m ON m.id = e.actor_id
             WHERE e.case_id = ? ORDER BY e.id DESC LIMIT 100', [$case['id']]
        );
        $case['can_adjudicate'] = $judicial && (int) $case['subject_member_id'] !== (int) $member['id']
            && (int) $case['complainant_id'] !== (int) $member['id'];
        $case['can_manage'] = $case['can_adjudicate'];
        $case['can_try'] = false;
        foreach ($case['panel'] as $panelMember) {
            if ((int) $panelMember['member_id'] === (int) $member['id']
                && ($panelMember['role'] ?? '') !== 'Jury'
                && (int) ($panelMember['is_recused'] ?? 0) === 0) {
                $case['can_try'] = $case['can_manage'];
                break;
            }
        }
        $case['can_prosecute'] = Auth::isProsecutor((int) $member['id']);
        $case['can_review_appeal'] = $bureau;
        $case['can_pardon'] = $bureau;
        $case['can_inspect'] = $inspector;
        $case['is_subject'] = (int) $case['subject_member_id'] === (int) $member['id'];
        $case['is_complainant'] = (int) $case['complainant_id'] === (int) $member['id'];
        $case['pending_appeal'] = Db::exists('judicial_appeals', "case_id = ? AND status = 'Pending'", [$case['id']]);
        return $case;
    }

    private function canView(array $case, array $member): bool
    {
        if (Auth::isJudicial((int) $member['id']) || Auth::isBureau((int) $member['id']) || Auth::isJudicialInspector((int) $member['id'])) return true;
        return (int) $case['subject_member_id'] === (int) $member['id']
            || (int) $case['complainant_id'] === (int) $member['id']
            || Db::exists('judicial_panel_members', 'case_id = ? AND member_id = ?', [$case['id'], $member['id']]);
    }

    private function requireJudicial(array $member): void
    {
        $this->assertActive($member);
        if (!Auth::isJudicial((int) $member['id'])) {
            throw new ForbiddenException('司法调查、听证、审判与执行属中央工作委员会职权。');
        }
    }

    private function log(int $caseId, string $stage, string $action, int $actorId, string $detail): void
    {
        Db::insert('judicial_events', [
            'case_id' => $caseId, 'stage' => $stage, 'action' => $action,
            'actor_id' => $actorId, 'detail' => $detail, 'created_at' => Support::now(),
        ]);
    }

    private function notifyJudicial(string $title, string $body, int $caseId): void
    {
        $now = Support::now();
        $rows = Db::all(
            "SELECT DISTINCT a.member_id FROM appointments a JOIN roles r ON r.id = a.role_id
             JOIN members m ON m.id = a.member_id AND m.status = 'Active'
             WHERE a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND r.code IN ('COMMITTEE_MEMBER','SECRETARY')",
            [$now, $now]
        );
        foreach ($rows as $row) $this->app->notify((int) $row['member_id'], $title, $body, 'System', 'judicial', $caseId);
    }

    private function offense(string $code): array
    {
        $row = Db::one('SELECT * FROM offense_definitions WHERE code = ? AND is_active = 1', [$code]);
        if (!$row) throw new DomainException('罪名代码不存在或已停用。');
        return $row;
    }

    private function determineLevel(string $proposed, float $fine, int $days, bool $confiscation): string
    {
        if (in_array($proposed, ['Expulsion', 'Confiscation'], true) || $confiscation) return self::LEVEL_COMPLEX;
        if ($proposed === 'Warning' || ($proposed === 'Fine' && $fine <= 50) || ($proposed === 'Suspension' && $days > 0 && $days <= 5)) {
            return self::LEVEL_SIMPLE;
        }
        return self::LEVEL_NORMAL;
    }

    private function levelRank(string $level): int
    {
        return match ($level) { 'Simple' => 1, 'Complex' => 3, default => 2 };
    }

    private function panelSizeValid(string $level, int $size): bool
    {
        return match ($level) {
            'Simple' => in_array($size, [1, 3], true),
            'Normal' => in_array($size, [1, 2, 3], true),
            'Complex' => $size === 3,
            default => false,
        };
    }

    private function panelPassed(int $size, int $guilty): bool
    {
        if ($size <= 1) return $guilty >= 1;
        if ($size === 2) return $guilty === 2;
        return $guilty * 3 >= $size * 2;
    }

    private function withinOffense(array $offense, string $sanction, float $fine, int $days): bool
    {
        $order = ['None' => 0, 'Warning' => 1, 'Fine' => 2, 'Suspension' => 3, 'ExpulsionSuspended' => 4, 'Expulsion' => 5];
        if (in_array($sanction, ['None', 'Warning'], true)) {
            return ($order[$sanction] ?? 0) >= ($order[$offense['min_sanction']] ?? 0)
                && ($order[$sanction] ?? 0) <= ($order[$offense['max_sanction']] ?? 0);
        }
        if ($sanction === 'Fine') return (float) $offense['fine_max'] > 0 && $fine >= (float) $offense['fine_min'] && $fine <= (float) $offense['fine_max'];
        if ($sanction === 'Suspension') return (int) $offense['suspension_max_days'] > 0 && $days >= (int) $offense['suspension_min_days'] && $days <= (int) $offense['suspension_max_days'];
        if ($sanction === 'Confiscation') return (int) $offense['allows_confiscation'] === 1;
        if (in_array($sanction, ['Expulsion', 'ExpulsionSuspended'], true)) return (int) $offense['allows_expulsion'] === 1;
        if ($sanction === 'UnwelcomeList') return (int) $offense['allows_unwelcome_list'] === 1;
        return true;
    }

    private function trialDeadline(string $level, string $acceptedAt): string
    {
        $days = $level === 'Simple' ? 3 : ($level === 'Complex' ? 15 : 10);
        return gmdate(Support::DATE_FORMAT, strtotime($acceptedAt . " +{$days} days"));
    }

    private function restoreMember(array $case): void
    {
        $subject = Db::one('SELECT * FROM members WHERE id = ?', [$case['subject_member_id']]);
        if (!$subject || !in_array($subject['status'], ['Suspended', 'Banned', 'Expelled'], true)) return;
        $other = Db::existsSql(
            "SELECT 1 FROM discipline_cases WHERE id != ? AND subject_member_id = ?
             AND status IN ('Decided','Executing','Appealed')
             AND sanction_type IN ('Suspension','Expulsion','ExpulsionSuspended') LIMIT 1",
            [$case['id'], $case['subject_member_id']]
        );
        $vote = Db::exists('votes', "related_type = 'discipline' AND related_id = ? AND status = 'Active'", [$case['id']]);
        if (!$other && !$vote) Db::update('members', ['status' => 'Active'], 'id = ?', [$case['subject_member_id']]);
    }

    private function createExpulsionVote(array $case): void
    {
        if (Db::exists('votes', "related_type = 'discipline' AND related_id = ? AND status = 'Active'", [$case['id']])) return;
        $hours = (int) Db::val('SELECT value FROM settings WHERE key = ?', ['vote.removal_hours']);
        if ($hours <= 0) $hours = 72;
        $votes = max(1, min(720, $hours));
        $voteId = Db::insert('votes', [
            'title' => '除名表决：' . $case['code'],
            'description' => (string) ($case['decision'] ?? ''),
            'type' => 'Expulsion', 'status' => 'Active', 'is_anonymous' => 1,
            'threshold' => 'SimpleMajority', 'scope' => 'AllMembers', 'org_unit_id' => null,
            'role_code' => '', 'quorum_ratio' => 0.5, 'initiated_by_member_id' => $this->app->member['id'],
            'deadline' => Support::afterMinutes($votes * 60), 'closed_at' => '',
            'related_type' => 'discipline', 'related_id' => $case['id'],
            'total_eligible' => (int) Db::val("SELECT COUNT(*) FROM members WHERE status = 'Active'"),
            'result_summary' => '', 'created_at' => Support::now(),
        ]);
        Db::insert('vote_options', ['vote_id' => $voteId, 'text' => '赞成除名', 'value' => 'yes', 'sort_order' => 1, 'created_at' => Support::now()]);
        Db::insert('vote_options', ['vote_id' => $voteId, 'text' => '反对除名', 'value' => 'no', 'sort_order' => 2, 'created_at' => Support::now()]);
        Db::insert('vote_options', ['vote_id' => $voteId, 'text' => '弃权', 'value' => 'abstain', 'sort_order' => 3, 'created_at' => Support::now()]);
    }
}
