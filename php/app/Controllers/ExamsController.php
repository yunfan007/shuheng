<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\ExamScoring;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 在线考试：命题 → 审定 → 设考场 → 报名 → 核发准考证 → 入场答题 → 交卷评阅 → 出证。
 * 试卷分值必须等于卷面总分才能审定；补考间隔按“最近一次未通过”计算，连续两次未通过延长到三十日。
 */
final class ExamsController extends Controller
{
    public function sessions(): Response
    {
        $member = $this->app->requireMember();
        $isAdmin = Auth::isAdmin((int) $member['id']);
        $rows = Db::all(
            'SELECT s.id, s.paper_id, s.title, s.starts_at, s.ends_at, s.status, s.venue, s.entry_url, s.created_at,
                    p.title AS paper, p.pass_score, p.total_score,
                    (SELECT COUNT(*) FROM exam_registrations r WHERE r.session_id = s.id) AS registered
             FROM exam_sessions s JOIN exam_papers p ON p.id = s.paper_id ORDER BY s.id DESC'
        );
        $now = Support::now();
        foreach ($rows as &$row) {
            // 报名在开考前即可进行；开考后仍保留已报名者的入场窗口。
            $row['is_open'] = in_array($row['status'], ['Scheduled', 'Ongoing'], true)
                && $row['ends_at'] >= $now;
            $row['status_label'] = Labels::of($row['status']);
            // 纲要第 7 章：线上入口仅通过准考证向已报名考生载明，不对全员广播。
            if (!$isAdmin) $row['entry_url'] = '';
        }
        unset($row);
        return $this->ok($rows);
    }

    public function storeSession(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $paper = $this->find('exam_papers', Support::int($data['paperId'] ?? 0), '试卷不存在。');
        if ($paper['status'] !== 'Approved') throw new DomainException('只有已审定试卷可以设考场。');
        $starts = Support::str($data['startsAt'] ?? '');
        $ends = Support::str($data['endsAt'] ?? '');
        if ($starts === '' || $ends === '' || $ends <= $starts) throw new DomainException('结束时间必须晚于开始时间。');
        $id = Db::insert('exam_sessions', [
            'paper_id' => $paper['id'], 'title' => Support::str($data['title'] ?? $paper['title']),
            'starts_at' => $starts, 'ends_at' => $ends, 'status' => 'Scheduled',
            'entry_url' => '', 'venue' => Support::str($data['venue'] ?? '线上考场'), 'created_at' => Support::now(),
        ]);
        return $this->ok(['id' => $id], 201);
    }

    public function closeSession(string $id): Response
    {
        $this->app->requireAdmin();
        $session = $this->find('exam_sessions', (int) $id, '考场不存在。');
        if ($session['status'] === 'Cancelled') throw new DomainException('已取消的场次不能结束。');
        if ($session['status'] === 'Published') throw new DomainException('该场次已经结束并公布。');
        // 结束考场只改变场次状态，不替考生强制交卷：未交卷者在截止时间后
        // 仍可通过交卷接口提交已保存答案，保留与 ASP.NET 版一致的行为。
        Db::update('exam_sessions', ['status' => 'Published'], 'id = ?', [$session['id']]);
        $this->app->audit('结束考场', 'exam', $session['title']);
        return $this->ok(['ok' => true]);
    }

    public function papers(): Response
    {
        $member = $this->app->requireMember();
        $where = Auth::isAdmin((int) $member['id']) ? '' : " WHERE p.status = 'Approved'";
        $rows = Db::all(
            "SELECT p.*, c.name AS certification, (SELECT COUNT(*) FROM exam_questions q WHERE q.paper_id = p.id) AS questions
             FROM exam_papers p LEFT JOIN certifications c ON c.id = p.certification_id{$where} ORDER BY p.id DESC"
        );
        foreach ($rows as &$row) $row['status_label'] = Labels::of($row['status']);
        return $this->ok($rows);
    }

    /**
     * 读取试卷详情与题目。普通会员只能查看已审定试卷，且不返回标准答案与解析；
     * 管理员可查看草稿试卷及完整答案，用于命题与审卷。
     */
    public function paper(string $id): Response
    {
        $member = $this->app->requireMember();
        $isAdmin = Auth::isAdmin((int) $member['id']);
        $paper = Db::one(
            'SELECT p.*, c.name AS certification FROM exam_papers p
             LEFT JOIN certifications c ON c.id = p.certification_id WHERE p.id = ?',
            [(int) $id]
        );
        if (!$paper) throw new \Shuheng\NotFoundException('试卷不存在。');
        if (!$isAdmin && $paper['status'] !== 'Approved') {
            throw new \Shuheng\ForbiddenException('该试卷尚未公布。');
        }
        $questions = Db::all(
            'SELECT id, section, number, stem, options_json, score, cloze_group, answer, explanation
             FROM exam_questions WHERE paper_id = ? ORDER BY section, number',
            [$paper['id']]
        );
        foreach ($questions as &$question) {
            $question['options'] = Support::decodeJson($question['options_json'] ?? '[]', []);
            if (!$isAdmin) {
                // 考生视角必须剔除标准答案与解析，防止从试卷详情接口直接读取答案。
                $question['answer'] = null;
                $question['explanation'] = null;
            }
        }
        unset($question);
        $paper['questions'] = $questions;
        return $this->ok($paper);
    }

    public function storePaper(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('试卷名称不能为空。');
        $total = Support::float($data['totalScore'] ?? 160, 160);
        $pass = Support::float($data['passScore'] ?? 96, 96);
        if ($total <= 0 || $pass <= 0 || $pass > $total) throw new DomainException('及格分必须大于零且不超过卷面总分。');
        $duration = Support::int($data['durationMinutes'] ?? 90, 90);
        if ($duration <= 0 || $duration > 180) throw new DomainException('考试时长必须在 1 至 180 分钟之间。');
        $certId = Support::int($data['certificationId'] ?? 0) ?: null;
        if ($certId) $this->find('certifications', $certId, '认证项目不存在。');
        $id = Db::insert('exam_papers', [
            'title' => $title, 'type' => Support::str($data['type'] ?? 'JointA'), 'certification_id' => $certId,
            'duration_minutes' => $duration,
            'total_score' => $total, 'pass_score' => $pass, 'status' => 'Draft',
            'basis' => Support::str($data['basis'] ?? ''), 'approved_at' => '', 'created_at' => Support::now(),
        ]);
        return $this->ok(['id' => $id], 201);
    }

    public function question(string $id): Response
    {
        $this->app->requireAdmin();
        $paper = $this->find('exam_papers', (int) $id, '试卷不存在。');
        if ($paper['status'] !== 'Draft') throw new DomainException('只有草拟试卷可以增题。');
        $data = $this->app->request->body;
        $section = Support::str($data['section'] ?? 'SingleChoice');
        if (!in_array($section, ['SingleChoice', 'MultipleChoice', 'TrueFalse', 'Cloze', 'Essay'], true)) throw new DomainException('题型无效。');
        $number = Support::int($data['number'] ?? 0);
        if ($number <= 0) throw new DomainException('题号必须为正整数。');
        $options = $data['options'] ?? [];
        if (!is_array($options)) $options = [];
        if (Support::str($data['stem'] ?? '') === '') throw new DomainException('题干不能为空。');
        $answer = trim(Support::str($data['answer'] ?? ''));
        if ($section !== 'Essay' && $answer === '') throw new DomainException('客观题必须填写标准答案。');
        if (in_array($section, ['SingleChoice', 'MultipleChoice', 'Cloze'], true) && count($options) < 2) throw new DomainException('选择题至少需要两个选项。');
        $score = Support::float($data['score'] ?? 0);
        if ($score <= 0) throw new DomainException('题目分值必须大于零。');
        $qid = Db::insert('exam_questions', [
            'paper_id' => $paper['id'], 'section' => $section, 'number' => $number,
            'stem' => Support::str($data['stem'] ?? ''), 'options_json' => Support::encodeJson($options),
            'answer' => $answer, 'score' => $score,
            'cloze_group' => Support::str($data['clozeGroup'] ?? ''), 'explanation' => Support::str($data['explanation'] ?? ''),
            'created_at' => Support::now(),
        ]);
        return $this->ok(['id' => $qid], 201);
    }

    public function approvePaper(string $id): Response
    {
        $this->app->requireAdmin();
        $paper = $this->find('exam_papers', (int) $id, '试卷不存在。');
        if ($paper['status'] !== 'Draft') throw new DomainException('只有草拟试卷可以审定。');
        $questions = Db::all('SELECT * FROM exam_questions WHERE paper_id = ?', [$paper['id']]);
        if (!$questions) throw new DomainException('试卷尚无题目。');
        $sum = array_sum(array_map(fn($q) => (float) $q['score'], $questions));
        if (abs($sum - (float) $paper['total_score']) > 0.001) throw new DomainException('题目分值合计 ' . $sum . ' 与卷面总分 ' . $paper['total_score'] . ' 不一致。');
        Db::update('exam_papers', ['status' => 'Approved', 'approved_at' => Support::now()], 'id = ?', [$paper['id']]);
        $this->app->audit('审定试卷', 'exam', $paper['title']);
        return $this->ok(['ok' => true]);
    }

    public function register(string $sessionId): Response
    {
        $member = $this->app->requireMember();
        if (!in_array($member['status'], ['Active'], true)) throw new DomainException('当前会员状态不能报名考试。');
        $session = $this->find('exam_sessions', (int) $sessionId, '考场不存在。');
        $now = Support::now();
        if (!in_array($session['status'], ['Scheduled', 'Ongoing'], true) || $session['ends_at'] < $now) throw new DomainException('该考场当前不接受报名。');
        $data = $this->app->request->body;
        $levelRank = max(1, min(3, Support::int($data['levelRank'] ?? 1, 1)));
        $paper = $this->find('exam_papers', (int) $session['paper_id'], '试卷不存在。');
        if ($paper['status'] !== 'Approved') throw new DomainException('试卷未审定，不得开考。');
        if (Db::exists('exam_registrations', 'session_id = ? AND member_id = ?', [$session['id'], $member['id']])) throw new DomainException('您已报名本场考试。');
        $prior = (int) Db::val('SELECT COUNT(*) FROM exam_attempts a JOIN exam_registrations r ON r.id = a.registration_id WHERE r.member_id = ? AND r.session_id IN (SELECT id FROM exam_sessions WHERE paper_id = ?)', [$member['id'], $paper['id']]);
        // 与 ASP.NET 版一致：是否补考由已评阅历史决定，不能由客户端传 false 绕过间隔与已通过限制。
        $graded = Db::all(
            "SELECT a.passed, COALESCE(NULLIF(a.submitted_at, ''), a.started_at) AS finished_at
             FROM exam_attempts a JOIN exam_registrations r ON r.id = a.registration_id
             WHERE r.member_id = ? AND r.session_id IN (SELECT id FROM exam_sessions WHERE paper_id = ?)
               AND a.status = 'Graded'
             ORDER BY a.id DESC",
            [$member['id'], $paper['id']]
        );
        $isRetake = count($graded) > 0;
        if ($isRetake) {
            if ((int) $graded[0]['passed'] === 1) throw new DomainException('该科目已通过，无需补考；如需更高等级，应报考上级。');
            $consecutiveFails = 0;
            foreach ($graded as $item) {
                if ((int) $item['passed'] === 1) break;
                $consecutiveFails++;
            }
            $baseGap = max(1, min(365, (int) Db::val('SELECT value FROM settings WHERE key = ?', ['exam.retake_gap_days'])));
            if ($baseGap <= 0) $baseGap = 7;
            $gapDays = $consecutiveFails >= 2 ? max(30, $baseGap) : $baseGap;
            $finished = (new \DateTimeImmutable($graded[0]['finished_at'], new \DateTimeZone('UTC')))->modify("+{$gapDays} days");
            if ($finished > new \DateTimeImmutable($now, new \DateTimeZone('UTC'))) {
                throw new DomainException('补考间隔不足：须于 ' . $finished->format('Y-m-d H:i') . " 之后方可再次报考（间隔 {$gapDays} 日）。");
            }
        }
        if ($paper['certification_id']) {
            $level = Db::one('SELECT * FROM certification_levels WHERE certification_id = ? AND rank = ?', [$paper['certification_id'], $levelRank]);
            if (!$level) throw new DomainException('该场次不接受此报考级别。');
            $prerequisite = trim((string) ($level['prerequisite_level'] ?? ''));
            if ($prerequisite !== '') {
                $held = Db::existsSql(
                    "SELECT 1 FROM certification_holders h JOIN certification_levels l ON l.id = h.level_id
                     WHERE h.member_id = ? AND h.certification_id = ? AND l.name = ? AND h.status = 'Valid' AND h.expires_at > ?",
                    [$member['id'], $paper['certification_id'], $prerequisite, $now]
                );
                if (!$held) throw new DomainException('报考' . $level['name'] . '须先取得' . $prerequisite . '。');
            }
        }
        $id = Db::insert('exam_registrations', [
            'session_id' => $session['id'], 'member_id' => $member['id'], 'is_retake' => $isRetake ? 1 : 0,
            'attempt_no' => $prior + 1, 'level_rank' => $levelRank, 'status' => 'Registered', 'ticket_no' => '',
            'contact' => Support::str($data['contact'] ?? ''), 'note' => '', 'created_at' => $now,
        ]);
        return $this->ok(['id' => $id, 'attemptNo' => $prior + 1], 201);
    }

    public function myRegistrations(): Response
    {
        $member = $this->app->requireMember();
        $rows = Db::all(
            'SELECT r.*, s.title AS session, p.title AS paper, p.pass_score, p.total_score,
                    (SELECT a.id FROM exam_attempts a WHERE a.registration_id = r.id ORDER BY a.id DESC LIMIT 1) AS attempt_id
             FROM exam_registrations r JOIN exam_sessions s ON s.id = r.session_id JOIN exam_papers p ON p.id = s.paper_id
             WHERE r.member_id = ? ORDER BY r.id DESC',
            [$member['id']]
        );
        foreach ($rows as &$row) $row['status_label'] = Labels::of($row['status']);
        return $this->ok($rows);
    }

    public function myAttempts(): Response
    {
        $member = $this->app->requireMember();
        $rows = Db::all(
            'SELECT a.*, p.title AS paper, s.title AS session, r.level_rank FROM exam_attempts a
             JOIN exam_registrations r ON r.id = a.registration_id JOIN exam_sessions s ON s.id = r.session_id
             JOIN exam_papers p ON p.id = s.paper_id WHERE r.member_id = ? ORDER BY a.id DESC',
            [$member['id']]
        );
        foreach ($rows as &$row) $row['status_label'] = Labels::of($row['status']);
        return $this->ok($rows);
    }

    public function sessionRegistrations(string $id): Response
    {
        $this->app->requireAdmin();
        $session = $this->find('exam_sessions', (int) $id, '考场不存在。');
        $rows = Db::all(
            'SELECT r.*, m.display_name AS member, m.handle, (SELECT a.id FROM exam_attempts a WHERE a.registration_id = r.id ORDER BY a.id DESC LIMIT 1) AS attempt_id
             FROM exam_registrations r JOIN members m ON m.id = r.member_id WHERE r.session_id = ? ORDER BY r.id',
            [$session['id']]
        );
        return $this->ok($rows);
    }

    /**
     * 读取单条报名记录（准考证详情）。
     * 仅报名者本人或管理员可读，附带考场、试卷与准考证规则，不泄露其他考生信息。
     */
    public function registration(string $id): Response
    {
        $member = $this->app->requireMember();
        $reg = Db::one(
            'SELECT r.*, m.display_name AS holder, m.handle, s.title AS session,
                    s.starts_at AS held_at, s.ends_at, s.venue, p.title AS paper,
                    p.duration_minutes AS duration, p.pass_score, p.total_score
             FROM exam_registrations r
             JOIN exam_sessions s ON s.id = r.session_id
             JOIN exam_papers p ON p.id = s.paper_id
             JOIN members m ON m.id = r.member_id
             WHERE r.id = ?',
            [(int) $id]
        );
        if (!$reg) throw new \Shuheng\NotFoundException('报名记录不存在。');
        if ((int) $reg['member_id'] !== (int) $member['id'] && !Auth::isAdmin((int) $member['id'])) {
            throw new \Shuheng\ForbiddenException('无权查看他人报名。');
        }
        $reg['rules'] = [
            '一、凭本准考证及有效身份证明入场，二者缺一不得应考。',
            '二、闭卷考试，不得携带书籍、笔记、电子设备。',
            '三、开考十五分钟后不得入场；开考三十分钟后方可交卷。',
            '四、卷面总分与及格线以卷首所载为准。',
            '五、违纪者本次成绩无效，并依纲要处罚条款处理。',
        ];
        return $this->ok($reg);
    }

    public function admit(string $id): Response
    {
        $this->app->requireAdmin();
        $reg = $this->find('exam_registrations', (int) $id, '报名记录不存在。');
        if ($reg['status'] !== 'Registered') throw new DomainException('当前报名状态不能核发准考证。');
        $session = $this->find('exam_sessions', (int) $reg['session_id'], '考场不存在。');
        if (in_array($session['status'], ['Cancelled', 'Published'], true)) throw new DomainException('场次已取消或结束，不能核发准考证。');
        $ticket = Sequence::next('ADM', (int) date('Y'));
        Db::update('exam_registrations', ['status' => 'Admitted', 'ticket_no' => $ticket], 'id = ?', [$reg['id']]);
        $this->app->notify((int) $reg['member_id'], '准考证已核发', '准考证号 ' . $ticket, 'Exam', 'exam_registration', (int) $reg['id']);
        return $this->ok(['ticketNo' => $ticket]);
    }

    public function startAttempt(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $reg = $this->find('exam_registrations', (int) $id, '报名记录不存在。');
        if ((int) $reg['member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能进入本人的考场。');
        if ($reg['status'] !== 'Admitted') throw new DomainException('尚未核发准考证或已入场。');
        $session = $this->find('exam_sessions', (int) $reg['session_id'], '考场不存在。');
        if (!in_array($session['status'], ['Scheduled', 'Ongoing'], true)) {
            throw new DomainException('本场考试已结束或取消。');
        }
        $now = time();
        $starts = strtotime($session['starts_at']);
        $ends = strtotime($session['ends_at']);
        // 入场窗口与 ASP.NET 版一致：开考前十分钟开始入场，开考十五分钟后迟到不得入场。
        if ($now < $starts - 600) throw new DomainException('尚未到入场时间。');
        if ($now > $ends) throw new DomainException('本场考试已结束。');
        if ($now > $starts + 900) throw new DomainException('开考十五分钟后不得入场。');
        $existing = Db::one('SELECT * FROM exam_attempts WHERE registration_id = ? ORDER BY id DESC LIMIT 1', [$reg['id']]);
        if ($existing) return $this->ok(['id' => $existing['id'], 'resumed' => true]);
        $id2 = Db::insert('exam_attempts', [
            'registration_id' => $reg['id'], 'started_at' => Support::now(), 'submitted_at' => '',
            'objective_score' => 0, 'subjective_score' => 0, 'total_score' => 0, 'passed' => 0,
            'grader_id' => null, 'graded_at' => '', 'answers_json' => '{}', 'status' => 'InProgress',
            'remark' => '', 'created_at' => Support::now(),
        ]);
        // 首名考生入场后场次进入进行中，后续考生仍可凭准考证在窗口内入场。
        Db::update('exam_sessions', ['status' => 'Ongoing'], 'id = ?', [$session['id']]);
        $this->app->audit('开始答卷', 'member', (string) $session['title'], (int) $member['id']);
        return $this->ok(['id' => $id2, 'resumed' => false]);
    }

    public function attempts(): Response
    {
        $this->app->requireAdmin();
        $status = Support::str($this->app->request->query('status'));
        $where = "a.status <> 'InProgress'";
        $params = [];
        if ($status !== '') { $where = 'a.status = ?'; $params[] = $status; }
        $rows = Db::all(
            "SELECT a.*, m.display_name AS member, m.handle, p.title AS paper, s.title AS session,
                    (SELECT COALESCE(SUM(q.score),0) FROM exam_questions q WHERE q.paper_id = p.id AND q.section = 'Essay') AS essay_max
             FROM exam_attempts a JOIN exam_registrations r ON r.id = a.registration_id JOIN members m ON m.id = r.member_id
             JOIN exam_sessions s ON s.id = r.session_id JOIN exam_papers p ON p.id = s.paper_id
             WHERE {$where} ORDER BY a.id DESC",
            $params
        );
        return $this->ok($rows);
    }

    public function attempt(string $id): Response
    {
        $member = $this->app->requireMember();
        $attempt = $this->find('exam_attempts', (int) $id, '答卷不存在。');
        $reg = $this->find('exam_registrations', (int) $attempt['registration_id'], '报名记录不存在。');
        $isOwner = (int) $reg['member_id'] === (int) $member['id'];
        if (!$isOwner && !Auth::isAdmin((int) $member['id'])) throw new \Shuheng\ForbiddenException('无权查看他人答卷。');
        $session = $this->find('exam_sessions', (int) $reg['session_id'], '考场不存在。');
        $paper = $this->find('exam_papers', (int) $session['paper_id'], '试卷不存在。');
        $questions = Db::all('SELECT * FROM exam_questions WHERE paper_id = ? ORDER BY number, id', [$paper['id']]);
        $answers = Support::decodeJson($attempt['answers_json'] ?? '{}', []);
        $inProgress = $attempt['status'] === 'InProgress';
        // 交卷后到人工评阅完成前，标准答案和解析仍属于考务资料；
        // 不能只判断 InProgress，否则 Submitted（待评阅）会直接泄露答案。
        $showSolutions = Auth::isAdmin((int) $member['id']) || $attempt['status'] === 'Graded';
        foreach ($questions as &$question) {
            $question['my_answer'] = (string) ($answers[(string) $question['id']] ?? '');
            if (!$showSolutions) { $question['answer'] = ''; $question['explanation'] = ''; }
        }
        $remaining = 0;
        if ($inProgress) {
            $endByDuration = (new \DateTimeImmutable($attempt['started_at'], new \DateTimeZone('UTC')))->modify('+' . (int) $paper['duration_minutes'] . ' minutes')->format(Support::DATE_FORMAT);
            $limit = min($endByDuration, $session['ends_at']);
            $remaining = max(0, strtotime($limit) - time());
        }
        return $this->ok([
            'id' => $attempt['id'], 'paper' => $paper['title'], 'pass_score' => $paper['pass_score'], 'total_score' => $paper['total_score'],
            'status' => $attempt['status'], 'status_label' => Labels::of($attempt['status']), 'questions' => $questions,
            'objective_score' => $attempt['objective_score'], 'subjective_score' => $attempt['subjective_score'], 'passed' => (bool) $attempt['passed'],
            'remaining_seconds' => $remaining, 'in_progress' => $inProgress, 'member_id' => (int) $reg['member_id'],
        ]);
    }

    public function saveAnswers(string $id): Response
    {
        $member = $this->app->requireMember();
        $attempt = $this->find('exam_attempts', (int) $id, '答卷不存在。');
        $reg = $this->find('exam_registrations', (int) $attempt['registration_id'], '报名记录不存在。');
        if ((int) $reg['member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能保存本人答卷。');
        if ($attempt['status'] !== 'InProgress') throw new DomainException('答卷已冻结，不能修改。');
        $session = $this->find('exam_sessions', (int) $reg['session_id'], '考场不存在。');
        $paper = $this->find('exam_papers', (int) $session['paper_id'], '试卷不存在。');
        $validIds = array_fill_keys(array_map('strval', array_column(Db::all('SELECT id FROM exam_questions WHERE paper_id = ?', [$paper['id']]), 'id')), true);
        $deadline = min(
            strtotime((new \DateTimeImmutable($attempt['started_at'], new \DateTimeZone('UTC')))->modify('+' . (int) $paper['duration_minutes'] . ' minutes')->format(Support::DATE_FORMAT)),
            strtotime($session['ends_at'])
        );
        if (time() > $deadline + 5) throw new DomainException('已到交卷时间，不能再修改答案。');
        $items = $this->app->request->input('answers', []);
        if (!is_array($items)) throw new DomainException('答案格式无效。');
        $answers = Support::decodeJson($attempt['answers_json'] ?? '{}', []);
        foreach ($items as $item) {
            $qid = Support::int($item['questionId'] ?? 0);
            if ($qid <= 0 || !isset($validIds[(string) $qid])) continue;
            $answer = (string) ($item['answer'] ?? '');
            if (mb_strlen($answer) > 10000) throw new DomainException('单题答案过长。');
            $answers[(string) $qid] = $answer;
        }
        Db::update('exam_attempts', ['answers_json' => Support::encodeJson($answers)], 'id = ?', [$attempt['id']]);
        return $this->ok(['ok' => true]);
    }

    public function submit(string $id): Response
    {
        $member = $this->app->requireMember();
        $attempt = $this->find('exam_attempts', (int) $id, '答卷不存在。');
        $reg = $this->find('exam_registrations', (int) $attempt['registration_id'], '报名记录不存在。');
        if ((int) $reg['member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('只能提交本人答卷。');
        if ($attempt['status'] !== 'InProgress') throw new DomainException('答卷已提交。');
        $items = $this->app->request->input('answers', []);
        $answers = Support::decodeJson($attempt['answers_json'] ?? '{}', []);
        $session = $this->find('exam_sessions', (int) $reg['session_id'], '考场不存在。');
        $paper = $this->find('exam_papers', (int) $session['paper_id'], '试卷不存在。');
        $questions = Db::all('SELECT * FROM exam_questions WHERE paper_id = ?', [$paper['id']]);
        $validIds = array_fill_keys(array_map('strval', array_column($questions, 'id')), true);
        $deadline = min(
            strtotime((new \DateTimeImmutable($attempt['started_at'], new \DateTimeZone('UTC')))->modify('+' . (int) $paper['duration_minutes'] . ' minutes')->format(Support::DATE_FORMAT)),
            strtotime($session['ends_at'])
        );
        // 超时交卷只评阅已保存答案，不接受超时请求中夹带的新答案。
        if (time() <= $deadline + 5 && is_array($items)) foreach ($items as $item) {
            $qid = Support::int($item['questionId'] ?? 0);
            if ($qid > 0 && isset($validIds[(string) $qid])) $answers[(string) $qid] = (string) ($item['answer'] ?? '');
        }
        $graded = ExamScoring::grade($questions, $answers);
        $status = $graded['manualPending'] > 0 ? 'Submitted' : 'Graded';
        $total = $graded['objectiveScore'];
        $passed = $status === 'Graded' && $total >= (float) $paper['pass_score'];
        // 提交答卷、发证与通知需要同一事务；并用状态条件更新防止重复提交并发时重复发证。
        Db::transaction(function () use ($attempt, $reg, $paper, $answers, $graded, $status, $total, $passed) {
            $changed = Db::update('exam_attempts', [
                'answers_json' => Support::encodeJson($answers), 'submitted_at' => Support::now(),
                'objective_score' => $graded['objectiveScore'], 'total_score' => $total, 'passed' => $passed ? 1 : 0,
                'status' => $status,
            ], "id = ? AND status = 'InProgress'", [$attempt['id']]);
            if ($changed !== 1) throw new DomainException('答卷已提交。');
            Db::update('exam_registrations', ['status' => 'Admitted'], 'id = ?', [$reg['id']]);
            if ($status === 'Graded') $this->issueCertificateIfPassed($reg, $paper, $total);
            $this->app->notify((int) $reg['member_id'], '答卷已提交', $status === 'Graded' ? '客观题已自动评阅。' : '简答题待人工评阅。', 'Exam', 'exam_attempt', (int) $attempt['id']);
        });
        return $this->ok(['objectiveScore' => $graded['objectiveScore'], 'pending' => $graded['manualPending'], 'status' => $status]);
    }

    public function grade(string $id): Response
    {
        $this->app->requireAdmin();
        $attempt = $this->find('exam_attempts', (int) $id, '答卷不存在。');
        if ($attempt['status'] !== 'Submitted') throw new DomainException('只有待评阅答卷可以评分。');
        $reg = $this->find('exam_registrations', (int) $attempt['registration_id'], '报名记录不存在。');
        $session = $this->find('exam_sessions', (int) $reg['session_id'], '考场不存在。');
        $paper = $this->find('exam_papers', (int) $session['paper_id'], '试卷不存在。');
        $essayMax = (float) Db::val("SELECT COALESCE(SUM(score),0) FROM exam_questions WHERE paper_id = ? AND section = 'Essay'", [$paper['id']]);
        $subjective = Support::float($this->app->request->input('subjectiveScore', 0));
        if ($subjective < 0 || $subjective > $essayMax) throw new DomainException('主观分应在 0 到 ' . $essayMax . ' 之间。');
        $total = (float) $attempt['objective_score'] + $subjective;
        $passed = $total >= (float) $paper['pass_score'];
        // 人工评分、发证、通知与审计同事务，且用条件更新避免两位管理员同时评分造成重复发证。
        Db::transaction(function () use ($attempt, $reg, $paper, $subjective, $total, $passed) {
            $changed = Db::update('exam_attempts', [
                'subjective_score' => $subjective, 'total_score' => $total, 'passed' => $passed ? 1 : 0,
                'grader_id' => $this->app->member['id'], 'graded_at' => Support::now(), 'status' => 'Graded',
                'remark' => Support::str($this->app->request->input('remark', '')),
            ], "id = ? AND status = 'Submitted'", [$attempt['id']]);
            if ($changed !== 1) throw new DomainException('该答卷已被其他管理员评阅。');
            if ($passed) $this->issueCertificateIfPassed($reg, $paper, $total);
            $this->app->notify((int) $reg['member_id'], '考试成绩已发布', '总分 ' . $total . ($passed ? '，通过。' : '，未通过。'), 'Exam', 'exam_attempt', (int) $attempt['id']);
            $this->app->audit('评阅答卷', 'exam', '答卷 ' . $attempt['id']);
        });
        return $this->ok(['totalScore' => $total, 'passed' => $passed]);
    }

    private function issueCertificateIfPassed(array $reg, array $paper, float $total): void
    {
        if (!$paper['certification_id'] || (int) $reg['level_rank'] <= 0) return;
        // 只有当前在册会员才能获发证书；停权、封禁或已注销者成绩有效但暂不发证。
        if (Db::val('SELECT status FROM members WHERE id = ?', [$reg['member_id']]) !== 'Active') return;
        $level = Db::one('SELECT * FROM certification_levels WHERE certification_id = ? AND rank = ?', [$paper['certification_id'], $reg['level_rank']]);
        if (!$level) return;
        if (Db::exists('certification_holders', "member_id = ? AND certification_id = ? AND level_id = ? AND status = 'Valid' AND expires_at > ?",
            [$reg['member_id'], $paper['certification_id'], $level['id'], Support::now()])) return;
        $cert = $this->find('certifications', (int) $paper['certification_id'], '认证项目不存在。');
        $no = Sequence::next('CERT-' . $cert['code'], (int) date('Y'));
        Db::insert('certification_holders', [
            'certification_id' => $cert['id'], 'level_id' => $level['id'], 'member_id' => $reg['member_id'],
            'certificate_no' => $no, 'issued_at' => Support::now(), 'expires_at' => Support::afterMonths((int) $level['valid_months']),
            'status' => 'Valid', 'status_reason' => '', 'revoked_at' => '', 'created_at' => Support::now(),
        ]);
        $this->app->notify((int) $reg['member_id'], '证书已核发：' . $cert['name'], '证书编号 ' . $no, 'Certification', 'certification_holder', 0);
    }
}
