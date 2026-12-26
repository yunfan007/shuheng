<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 制度库：文书与条文。制度原文按需录入，不预置法规全文；
 * 公布后正文冻结，只能暂停、恢复或经废止另拟程序修正。
 */
final class LegalController extends Controller
{
    private const KINDS = ['Charter', 'Statute', 'Order', 'Plan', 'Rule', 'Notice', 'Judgment', 'Treaty'];
    private const RANKS = ['Constitutional', 'Statutory', 'Administrative', 'Plan', 'Internal'];

    public function index(): Response
    {
        $this->app->requireMember();
        $isAdmin = $this->app->member && \Shuheng\Auth::isAdmin((int) $this->app->member['id']);
        $where = ['1=1'];
        $params = [];
        $kind = Support::str($this->app->request->query('kind'));
        if ($kind !== '') { $where[] = 'd.kind = ?'; $params[] = $kind; }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') {
            $where[] = '(d.title LIKE ? OR d.summary LIKE ? OR d.body LIKE ? OR d.doc_number LIKE ?)';
            array_push($params, "%{$q}%", "%{$q}%", "%{$q}%", "%{$q}%");
        }
        if (!$this->app->request->bool('includeRepealed', false)) $where[] = "d.status != 'Repealed'";
        if (!$isAdmin) $where[] = "d.status IN ('Published','Suspended','Repealed')";
        $sqlWhere = implode(' AND ', $where);
        $rows = Db::all(
            "SELECT d.*, (SELECT COUNT(*) FROM legal_articles a WHERE a.document_id = d.id) AS article_count
             FROM legal_documents d WHERE {$sqlWhere} ORDER BY
             CASE d.rank WHEN 'Constitutional' THEN 0 WHEN 'Statutory' THEN 1 WHEN 'Administrative' THEN 2 WHEN 'Plan' THEN 3 ELSE 4 END,
             d.id DESC",
            $params
        );
        foreach ($rows as &$row) $row['status_label'] = Labels::of($row['status']);
        return $this->ok($rows);
    }

    public function show(string $id): Response
    {
        $this->app->requireMember();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        $isAdmin = $this->app->member && \Shuheng\Auth::isAdmin((int) $this->app->member['id']);
        if (!$isAdmin && $doc['status'] === 'Draft') throw new \Shuheng\ForbiddenException('草拟中的制度仅管理员可见。');
        $doc['status_label'] = Labels::of($doc['status']);
        $articles = Db::all('SELECT * FROM legal_articles WHERE document_id = ? ORDER BY order_index, article_number', [$doc['id']]);
        $doc['articles'] = $articles;
        $doc['article_count'] = count($articles);
        $chapters = Db::all(
            'SELECT chapter AS title, MIN(chapter_order) AS "order", COUNT(*) AS count
             FROM legal_articles WHERE document_id = ? GROUP BY chapter ORDER BY MIN(chapter_order), MIN(order_index)',
            [$doc['id']]
        );
        foreach ($chapters as &$chapter) {
            $chapter['title'] = $chapter['title'] ?: '正文';
        }
        $doc['chapters'] = $chapters;
        return $this->ok($doc);
    }

    /**
     * 读取指定制度文书的条文列表，支持按章、关键词或条号筛选并分页。
     * 未公布文书仅管理员可读，避免草稿内容经由条文接口绕过 show() 的可见性检查。
     */
    public function articles(string $id): Response
    {
        $this->app->requireMember();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        $isAdmin = $this->app->member && \Shuheng\Auth::isAdmin((int) $this->app->member['id']);
        // 已废止文书仍可查阅，保留历史文本供检索与沿革对照，不能因状态变化导致条文接口与详情接口可见性不一致。
        if (!$isAdmin && !in_array($doc['status'], ['Published', 'Suspended', 'Repealed'], true)) {
            throw new \Shuheng\ForbiddenException('该制度尚未公布。');
        }

        [$page, $size, $offset] = Support::page(
            $this->app->request->int('page', 1),
            $this->app->request->int('pageSize', 50)
        );
        $where = ['document_id = ?'];
        $params = [$doc['id']];
        $chapter = Support::str($this->app->request->query('chapter'));
        if ($chapter !== '') { $where[] = 'chapter = ?'; $params[] = $chapter; }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') {
            // 兼容“第123条”与纯数字“123”按条号检索，其余按标题或正文关键词匹配。
            $digits = preg_replace('/[^0-9]/', '', $q) ?? '';
            if ($digits !== '' && (str_starts_with($q, '第') || ctype_digit($q))) {
                $where[] = 'article_number = ?';
                $params[] = (int) $digits;
            } else {
                $where[] = '(heading LIKE ? OR text LIKE ?)';
                array_push($params, "%{$q}%", "%{$q}%");
            }
        }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('legal_articles', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT id, chapter, article_number, heading, text FROM legal_articles
             WHERE {$sqlWhere} ORDER BY order_index LIMIT {$size} OFFSET {$offset}",
            $params
        );
        return $this->paged($rows, $total, $page, $size);
    }

    public function store(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $kind = Support::str($data['kind'] ?? 'Rule');
        $rank = Support::str($data['rank'] ?? 'Internal');
        $title = Support::str($data['title'] ?? '');
        if (!in_array($kind, self::KINDS, true)) throw new DomainException('文书种类无效。');
        if (!in_array($rank, self::RANKS, true)) throw new DomainException('效力层级无效。');
        if ($title === '') throw new DomainException('制度标题不能为空。');
        $docNumber = Support::str($data['docNumber'] ?? '');
        if ($docNumber === '') $docNumber = Sequence::next('DOC', (int) date('Y'));
        if (Db::exists('legal_documents', 'doc_number = ?', [$docNumber])) throw new DomainException('文号已存在。');
        $issuingOrgId = !empty($data['issuingOrgUnitId']) ? (int) $data['issuingOrgUnitId'] : null;
        if ($issuingOrgId !== null && !Db::exists('org_units', 'id = ? AND is_active = 1', [$issuingOrgId])) {
            throw new DomainException('发布机关不存在或已停用。');
        }
        $id = Db::insert('legal_documents', [
            'kind' => $kind, 'rank' => $rank, 'title' => $title, 'doc_number' => $docNumber,
            'issuing_org_unit_id' => $issuingOrgId,
            'basis' => Support::str($data['basis'] ?? ''), 'status' => 'Draft',
            'summary' => Support::str($data['summary'] ?? ''), 'body' => Support::str($data['body'] ?? ''),
            'file_path' => '', 'published_at' => null, 'effective_at' => $this->dateTime($data['effectiveAt'] ?? null),
            'repealed_at' => null, 'created_at' => Support::now(),
        ]);
        $this->app->audit('起草制度', 'legal', "{$title}（{$docNumber}）");
        return $this->ok(['id' => $id], 201);
    }

    /**
     * 修改草拟中的制度文书。已公布文书正文冻结，只能通过暂停、恢复或废止另拟修正；
     * 文号变更时校验唯一性，发布机关变更时校验其存在且处于启用状态。
     */
    public function update(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] === 'Repealed') throw new DomainException('已废止之文书不得修改；如需修正，应另拟修正案。');
        if ($doc['status'] !== 'Draft') throw new DomainException('已公布之文书不得直接改写；如需修正，应废止后另拟修正案。');

        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? $doc['title']);
        if ($title === '') throw new DomainException('标题不可为空。');
        $kind = Support::str($data['kind'] ?? $doc['kind']);
        $rank = Support::str($data['rank'] ?? $doc['rank']);
        if (!in_array($kind, self::KINDS, true)) throw new DomainException('文书种类无效。');
        if (!in_array($rank, self::RANKS, true)) throw new DomainException('效力层级无效。');

        $docNumber = array_key_exists('docNumber', $data)
            ? Support::str($data['docNumber'])
            : (string) $doc['doc_number'];
        if (mb_strlen($docNumber) > 100) throw new DomainException('文书编号不应超过一百字符。');
        if ($docNumber !== '' && Db::exists('legal_documents', 'doc_number = ? AND id != ?', [$docNumber, $doc['id']])) {
            throw new DomainException('该文书编号已被占用。');
        }

        // 发布机关：显式传入非空值时更新，未传入或 null 沿用原值；变更时必须是启用中的机关。
        $orgId = $doc['issuing_org_unit_id'] !== null ? (int) $doc['issuing_org_unit_id'] : null;
        if (array_key_exists('issuingOrgUnitId', $data) && $data['issuingOrgUnitId'] !== null && $data['issuingOrgUnitId'] !== '') {
            $candidate = (int) $data['issuingOrgUnitId'];
            if (!Db::exists('org_units', 'id = ? AND is_active = 1', [$candidate])) {
                throw new DomainException('发布机关不存在或已停用。');
            }
            $orgId = $candidate;
        }

        $effectiveAt = $doc['effective_at'];
        if (array_key_exists('effectiveAt', $data) && $data['effectiveAt'] !== null && $data['effectiveAt'] !== '') {
            $parsed = $this->dateTime($data['effectiveAt']);
            if ($parsed === null) throw new DomainException('生效时间格式无效。');
            $effectiveAt = $parsed;
        }

        Db::update('legal_documents', [
            'title' => $title, 'kind' => $kind, 'rank' => $rank, 'doc_number' => $docNumber,
            'issuing_org_unit_id' => $orgId,
            'basis' => Support::str($data['basis'] ?? $doc['basis']),
            'summary' => Support::str($data['summary'] ?? $doc['summary']),
            'body' => Support::str($data['body'] ?? $doc['body']),
            'effective_at' => $effectiveAt,
        ], 'id = ?', [$doc['id']]);
        $this->app->audit('修改文书', 'legal', $title);
        return $this->ok(['ok' => true]);
    }

    public function addArticle(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Draft') throw new DomainException('只有草拟中的制度可录入或删改条文。');
        $items = $this->app->request->input('articles', []);
        if (!is_array($items)) $items = [$items];
        if (!$items) throw new DomainException('没有可录入的条文。');
        if (count($items) > 500) throw new DomainException('一次最多录入五百条。');
        // 批量录入必须整体成功或整体回滚：同一批内重复条号或后项校验失败时，不能留下半截制度。
        Db::transaction(function () use ($doc, $items) {
            $maxOrder = (int) Db::val('SELECT COALESCE(MAX(order_index),0) FROM legal_articles WHERE document_id = ?', [$doc['id']]);
            $batchNumbers = [];
            foreach ($items as $item) {
                if (!is_array($item)) throw new DomainException('条文内容格式无效。');
                $number = Support::int($item['articleNumber'] ?? 0);
                if ($number <= 0) throw new DomainException('条号应为正整数。');
                if (isset($batchNumbers[$number]) || Db::exists('legal_articles', 'document_id = ? AND article_number = ?', [$doc['id'], $number])) {
                    throw new DomainException("第 {$number} 条已存在。");
                }
                $heading = Support::str($item['heading'] ?? '');
                $text = Support::str($item['text'] ?? '');
                if ($heading === '' && $text === '') throw new DomainException("第 {$number} 条标题与正文不可同时为空。");
                $batchNumbers[$number] = true;
                $maxOrder++;
                Db::insert('legal_articles', [
                    'document_id' => $doc['id'], 'chapter' => Support::str($item['chapter'] ?? ''),
                    'chapter_order' => Support::int($item['chapterOrder'] ?? 0), 'article_number' => $number,
                    'heading' => $heading, 'text' => $text,
                    'order_index' => $maxOrder, 'created_at' => Support::now(),
                ]);
            }
        });
        $this->app->audit('录入制度条文', 'legal', $doc['title']);
        return $this->ok(['ok' => true]);
    }

    public function deleteArticle(string $id, string $articleId): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Draft') throw new DomainException('只有草拟中的制度可删改条文。');
        $deleted = Db::delete('legal_articles', 'id = ? AND document_id = ?', [(int) $articleId, $doc['id']]);
        if ($deleted > 0) $this->app->audit('删除制度条文', 'legal', $doc['title'] . ' 条文 #' . $articleId);
        return $this->ok(['ok' => true]);
    }

    public function publish(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Draft') throw new DomainException('只有草拟中的制度可以公布。');
        if ((int) Db::val('SELECT COUNT(*) FROM legal_articles WHERE document_id = ?', [$doc['id']]) === 0 && trim((string) $doc['body']) === '') {
            throw new DomainException('制度至少应有一条条文或正文。');
        }
        $now = Support::now();
        Db::update('legal_documents', [
            'status' => 'Published', 'published_at' => $now,
            'effective_at' => $doc['effective_at'] ?: $now,
        ], 'id = ?', [$doc['id']]);
        $this->app->audit('公布制度', 'legal', $doc['title']);
        return $this->ok(['ok' => true]);
    }

    public function suspend(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Published') throw new DomainException('只有已公布的制度可以暂停施行。');
        $reason = Support::str($this->app->request->input('reason'));
        if ($reason === '') throw new DomainException('暂停施行须说明理由。');
        Db::update('legal_documents', ['status' => 'Suspended'], 'id = ?', [$doc['id']]);
        $this->app->audit('暂停制度施行', 'legal', $doc['title'] . "；理由：{$reason}");
        return $this->ok(['ok' => true]);
    }

    public function resume(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Suspended') throw new DomainException('只有暂停施行的制度可以恢复。');
        Db::update('legal_documents', ['status' => 'Published'], 'id = ?', [$doc['id']]);
        $this->app->audit('恢复制度施行', 'legal', $doc['title']);
        return $this->ok(['ok' => true]);
    }

    public function repeal(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if (!in_array($doc['status'], ['Published', 'Suspended'], true)) throw new DomainException('只有已公布或暂停施行的制度可以废止。');
        $reason = Support::str($this->app->request->input('reason'));
        if ($reason === '') throw new DomainException('废止制度必须说明理由。');
        Db::update('legal_documents', ['status' => 'Repealed', 'repealed_at' => Support::now()], 'id = ?', [$doc['id']]);
        $this->app->audit('废止制度', 'legal', $doc['title'] . "；理由：{$reason}");
        return $this->ok(['ok' => true]);
    }

    public function searchArticles(): Response
    {
        $this->app->requireMember();
        $q = Support::str($this->app->request->query('q'));
        $limit = max(1, min(50, $this->app->request->int('limit', 20)));
        if (mb_strlen($q) < 2) return $this->ok([]);
        $digits = preg_replace('/[^0-9]/', '', $q) ?? '';
        $isArticleNumber = ctype_digit($q) || str_starts_with($q, '第');
        $rows = $isArticleNumber && $digits !== ''
            ? Db::all(
                "SELECT a.id, a.document_id, a.article_number, a.heading, a.text, d.title AS document, d.doc_number
                 FROM legal_articles a JOIN legal_documents d ON d.id = a.document_id
                 WHERE d.status IN ('Published','Suspended') AND a.article_number = ?
                 ORDER BY d.id DESC, a.order_index LIMIT {$limit}", [(int) $digits])
            : Db::all(
                "SELECT a.id, a.document_id, a.article_number, a.heading, a.text, d.title AS document, d.doc_number
                 FROM legal_articles a JOIN legal_documents d ON d.id = a.document_id
                 WHERE d.status IN ('Published','Suspended') AND (a.text LIKE ? OR a.heading LIKE ? OR d.title LIKE ?)
                 ORDER BY d.id DESC, a.order_index LIMIT {$limit}",
                ["%{$q}%", "%{$q}%", "%{$q}%"]);
        foreach ($rows as &$row) $row['excerpt'] = mb_substr(strip_tags((string) $row['text']), 0, 120);
        return $this->ok($rows);
    }

    private function dateTime(mixed $value): ?string
    {
        if (!$value) return null;
        $ts = strtotime((string) $value);
        return $ts ? gmdate(Support::DATE_FORMAT, $ts) : null;
    }
}
