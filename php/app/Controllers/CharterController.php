<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\{Auth, Db, DomainException, ForbiddenException, NotFoundException, Response};

/** 仅登记履办凭证；实际表决、判决、资金操作仍须在对应业务模块完成。 */
final class CharterController extends Controller
{
    private array $chapters;
    private array $queue;
    private int $me;

    public function __construct(\Shuheng\App $app)
    {
        parent::__construct($app);
        $member = $app->requireMember();
        $this->assertActive($member);
        $this->me = (int) $member['id'];
        $this->chapters = json_decode(file_get_contents(SHUHENG_ROOT . '/database/charter.json'), true, 32, JSON_THROW_ON_ERROR);
        $roles = Auth::roleCodes($this->me);
        $bureau = array_intersect($roles, ['FOUNDER', 'VICE_FOUNDER']);
        $this->queue = array_column(array_filter($this->chapters,
            fn ($c) => $bureau || array_intersect($roles, $c['roles'])), 'id');
    }

    public function catalog(): Response
    {
        return $this->ok(['chapters' => $this->chapters, 'queue' => $this->queue]);
    }

    public function index(): Response
    {
        $req = $this->app->request;
        $page = max(1, min(1000000, (int) $req->query('page', 1)));
        $chapter = (int) $req->query('chapter', 0);
        $scope = $req->query('scope', 'mine');
        $params = [$this->me];
        $where = 'applicant_id = ?';
        if ($scope !== 'mine') {
            // 章号只取自服务端的授权目录，不能让前端选择经办权限。
            $where = 'applicant_id <> ? AND chapter IN (' . implode(',', $this->queue ?: [0]) . ')';
            if ($scope !== 'handled') $where .= " AND state = 'Open'";
        }
        if ($chapter > 0) { $where .= ' AND chapter = ?'; $params[] = $chapter; }
        $total = Db::count('charter_records', $where, $params);
        $items = Db::all("SELECT id,chapter,article,subject,stage,state,created,due FROM charter_records
            WHERE $where ORDER BY id DESC LIMIT 15 OFFSET " . (($page - 1) * 15), $params);
        return $this->paged($items, $total, $page, 15);
    }

    private function visible(string $id): array
    {
        $r = ctype_digit($id) ? Db::one('SELECT * FROM charter_records WHERE id = ?', [$id]) : null;
        if (!$r || ($r['applicant_id'] !== $this->me && !in_array($r['chapter'], $this->queue, true)))
            throw new NotFoundException('记录不存在。');
        return $r;
    }

    public function show(string $id): Response
    {
        $r = $this->visible($id);
        $r['fields'] = json_decode($r['fields_json'], true, 32, JSON_THROW_ON_ERROR);
        $r['mine'] = $r['applicant_id'] === $this->me;
        $r['applicantId'] = $r['applicant_id'];
        $r['extended'] = (bool) $r['extended'];
        unset($r['fields_json'], $r['applicant_id']);
        $r['events'] = Db::all('SELECT id, record_id AS recordId, actor_id AS actorId, label, note, at
            FROM charter_events WHERE record_id = ? ORDER BY id', [$id]);
        return $this->ok($r);
    }

    private static function workdays(int $start, int $days): int
    {
        // PHP 默认时区 Asia/Shanghai；不把自然日当作工作日。
        while ($days > 0) {
            $start += 86400;
            if ((int) date('N', $start) <= 5) --$days;
        }
        return $start;
    }

    private function text(mixed $value, int $max): string
    {
        if (!is_string($value) || trim($value) === '' || mb_strlen($value) > $max)
            throw new DomainException("请填写必填内容，最多 {$max} 字。");
        return trim($value);
    }

    public function store(): Response
    {
        $req = $this->app->request;
        $chapter = $req->input('chapter');
        $article = $req->input('article');
        $c = is_int($chapter) ? ($this->chapters[$chapter - 1] ?? null) : null;
        if (!$c || !is_int($article) || !isset($c['articles'][$article - $c['first']]))
            throw new DomainException('请选择本章的有效条款。');
        $fields = $this->requireArray($req->input('fields'));
        if (!array_is_list($fields) || count($fields) !== count($c['fields'])) throw new DomainException('请填写本章全部字段。');
        $now = time();
        $row = ['applicant_id' => $this->me, 'subject' => $this->text($req->input('subject'), 120),
            'chapter' => $chapter, 'article' => $article, 'created' => $now,
            'fields_json' => json_encode(array_map(fn ($v) => $this->text($v, 1000), $fields), JSON_THROW_ON_ERROR)];
        $label = '登记';
        if ($chapter === 71) {
            $level = $req->input('severity');
            $known = $req->input('known');
            if (!in_array($level, [1, 2, 3], true) || !is_int($known) || $known <= 0 || $known > $now)
                throw new DomainException('请选择事故等级并填写不晚于当前的知悉时间。');
            $row += ['severity' => $level, 'known' => $known, 'due' => self::workdays($now, $level === 1 ? 5 : 10)];
            $label = $level === 3 ? '即时首报（核对时差）' : ($now > $known + ($level === 1 ? 86400 : 7200) ? '首报超时' : '首报');
        }
        Db::begin();
        try {
            $row['id'] = Db::insert('charter_records', $row);
            $this->record($row, $label, '', $now);
            Db::commit();
            return $this->ok(['id' => $row['id']]);
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
    }

    public function act(string $id): Response
    {
        $r = $this->visible($id);
        $req = $this->app->request;
        $conflict = fn () => $this->ok(['detail' => '状态已变更，请刷新后重试。'], 409);
        if ($r['revision'] !== $req->input('revision')) return $conflict();
        if ($r['state'] !== 'Open') throw new DomainException('仅能操作在办记录。');
        $note = $this->text($req->input('note'), 2000);
        $mine = $r['applicant_id'] === $this->me;
        $now = time();
        $incident = $r['chapter'] === 71;
        $stages = $this->chapters[$r['chapter'] - 1]['stages'];
        $update = ['revision' => $r['revision'] + 1];
        $action = $req->input('action');
        if ($action === 'supplement') {
            $label = '补充材料';
        } elseif ($action === 'withdraw' && $mine && !$incident && $r['stage'] === 0) {
            $label = '撤回'; $update['state'] = 'Withdrawn';
        } elseif ($action === 'reject' && !$mine && !$incident) {
            $label = '退结'; $update['state'] = 'Rejected';
        } elseif ($action === 'extend' && !$mine && $incident && !$r['extended'] && $r['stage'] < 2 && $r['due'] >= $now) {
            $label = '调查延期十日'; $update += ['extended' => 1, 'due' => $r['due'] + 864000];
        } elseif ($action === 'advance' && !$mine) {
            $label = $stages[$r['stage']];
            $stage = $update['stage'] = $r['stage'] + 1;
            if ($stage === count($stages)) $update['state'] = 'Closed';
            if ($incident && $stage >= 2) $update['due'] = $stage === 2 ? self::workdays($now, 3) : null;
        } else throw new ForbiddenException('本人须回避，或此环节不允许该操作。');

        Db::begin();
        try {
            // 不能依靠按钮禁用防重：用版本条件保证两个经办人不能同时推进同一环节。
            if (Db::update('charter_records', $update, 'id = ? AND revision = ?', [$id, $r['revision']]) !== 1) {
                Db::rollback(); return $conflict();
            }
            $this->record($r, $label, $note, $now);
            Db::commit();
            return $this->ok(['id' => $r['id'], 'revision' => $update['revision']]);
        } catch (\Throwable $e) { Db::rollback(); throw $e; }
    }

    private function record(array $r, string $label, string $note, int $now): void
    {
        Db::insert('charter_events', ['record_id' => $r['id'], 'actor_id' => $this->me,
            'label' => $label, 'note' => $note, 'at' => $now]);
        if ($r['applicant_id'] !== $this->me)
            $this->app->notify($r['applicant_id'], '纲要履办进度', "登记 #{$r['id']}：{$label}", 'System', 'Charter', $r['id']);
        $this->app->audit('charter.record', 'Charter', "#{$r['id']} 第{$r['article']}条 {$label}");
    }
}
