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
        $id = Db::insert('legal_documents', [
            'kind' => $kind, 'rank' => $rank, 'title' => $title, 'doc_number' => $docNumber,
            'issuing_org_unit_id' => !empty($data['issuingOrgUnitId']) ? (int) $data['issuingOrgUnitId'] : null,
            'basis' => Support::str($data['basis'] ?? ''), 'status' => 'Draft',
            'summary' => Support::str($data['summary'] ?? ''), 'body' => Support::str($data['body'] ?? ''),
            'file_path' => '', 'published_at' => null, 'effective_at' => $this->dateTime($data['effectiveAt'] ?? null),
            'repealed_at' => null, 'created_at' => Support::now(),
        ]);
        $this->app->audit('起草制度', 'legal', "{$title}（{$docNumber}）");
        return $this->ok(['id' => $id], 201);
    }

    public function addArticle(string $id): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Draft') throw new DomainException('只有草拟中的制度可录入或删改条文。');
        $items = $this->app->request->input('articles', []);
        if (!is_array($items)) $items = [$items];
        if (!$items) throw new DomainException('没有可录入的条文。');
        $maxOrder = (int) Db::val('SELECT COALESCE(MAX(order_index),0) FROM legal_articles WHERE document_id = ?', [$doc['id']]);
        foreach ($items as $item) {
            if (!is_array($item)) continue;
            $number = Support::int($item['articleNumber'] ?? 0);
            if ($number <= 0) throw new DomainException('条号应为正整数。');
            if (Db::exists('legal_articles', 'document_id = ? AND article_number = ?', [$doc['id'], $number])) {
                throw new DomainException("第 {$number} 条已存在。");
            }
            $maxOrder++;
            Db::insert('legal_articles', [
                'document_id' => $doc['id'], 'chapter' => Support::str($item['chapter'] ?? ''),
                'chapter_order' => Support::int($item['chapterOrder'] ?? 0), 'article_number' => $number,
                'heading' => Support::str($item['heading'] ?? ''), 'text' => Support::str($item['text'] ?? ''),
                'order_index' => $maxOrder, 'created_at' => Support::now(),
            ]);
        }
        $this->app->audit('录入制度条文', 'legal', $doc['title']);
        return $this->ok(['ok' => true]);
    }

    public function deleteArticle(string $id, string $articleId): Response
    {
        $this->app->requireAdmin();
        $doc = $this->find('legal_documents', (int) $id, '制度文书不存在。');
        if ($doc['status'] !== 'Draft') throw new DomainException('只有草拟中的制度可删改条文。');
        Db::delete('legal_articles', 'id = ? AND document_id = ?', [(int) $articleId, $doc['id']]);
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
