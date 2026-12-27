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
 * 书籍号编定。号码规则：语言码一位 + 内容码两位 + “-” + 年份两位 + 流水三位，
 * 例如 915-26001。流水按“语言/内容/年度”独立递增；作废号码保留占位，不回收复用。
 */
final class BookNumbersController extends Controller
{
    public function codes(): Response
    {
        $this->app->requireMember();
        return $this->ok([
            'languages' => Db::all("SELECT code, label, description FROM code_table_entries WHERE table_type = 'Language' AND is_active = 1 ORDER BY code"),
            'contents' => Db::all("SELECT code, label, description FROM code_table_entries WHERE table_type = 'Content' AND is_active = 1 ORDER BY code"),
        ]);
    }

    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $where = ['1=1'];
        $params = [];
        if (!Auth::isAdmin((int) $member['id'])) {
            $scope = array_values(array_unique(array_map('intval', Auth::managedScope((int) $member['id']))));
            if ($scope) {
                $placeholders = implode(',', array_fill(0, count($scope), '?'));
                $where[] = "(b.applicant_member_id = ? OR b.applicant_org_unit_id IN ({$placeholders}))";
                $params[] = (int) $member['id'];
                array_push($params, ...$scope);
            } else {
                $where[] = 'b.applicant_member_id = ?';
                $params[] = (int) $member['id'];
            }
        }
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') { $where[] = '(b.number LIKE ? OR b.title LIKE ?)'; array_push($params, "%{$q}%", "%{$q}%"); }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'b.status = ?'; $params[] = $status; }
        $whereSql = implode(' AND ', $where);
        $total = Db::count('book_numbers b', $whereSql, $params);
        $rows = Db::all(
            "SELECT b.*, o.name AS org_unit FROM book_numbers b LEFT JOIN org_units o ON o.id = b.applicant_org_unit_id
             WHERE {$whereSql} ORDER BY b.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        foreach ($rows as &$row) {
            $row['overdue'] = $row['status'] === 'Allocated' && $row['deadline'] !== '' && $row['deadline'] < Support::now();
            $row['status_label'] = Labels::of($row['status']);
        }
        return $this->paged($rows, $total, $page, $size);
    }

    /**
     * 读取单个书籍号详情。会员可读，返回申请机关、申请人及按规则重组的号码构成。
     */
    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $item = Db::one(
            "SELECT b.*, m.display_name AS applicant, o.name AS org_unit
             FROM book_numbers b
             LEFT JOIN members m ON m.id = b.applicant_member_id
             LEFT JOIN org_units o ON o.id = b.applicant_org_unit_id
             WHERE b.id = ?",
            [(int) $id]
        );
        if (!$item) throw new \Shuheng\NotFoundException('书籍号不存在。');
        if (!$this->canRead($item, $member)) {
            throw new \Shuheng\ForbiddenException('无权查看该书籍号申请。');
        }
        $item['overdue'] = $item['status'] === 'Allocated' && $item['deadline'] !== '' && $item['deadline'] < Support::now();
        $item['status_label'] = Labels::of($item['status']);
        $item['composition'] = sprintf(
            '%d｜%02d－%02d%03d',
            (int) $item['language_code'],
            (int) $item['content_code'],
            ((int) $item['year']) % 100,
            (int) $item['serial']
        );
        return $this->ok($item);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $data = $this->app->request->body;
        $orgId = Support::int($data['applicantOrgUnitId'] ?? 0);
        // 与 ASP.NET 对齐：书籍号只能由申请机关管理员或平台管理员编定，普通会员不得替他机关占号。
        if (!Auth::isAdmin((int) $member['id']) && !Auth::canManage((int) $member['id'], $orgId)) {
            throw new \Shuheng\ForbiddenException('仅本机关管理员可申请书籍号。');
        }
        $title = Support::str($data['title'] ?? '');
        if ($title === '') throw new DomainException('书名不能为空。');
        $wordCount = Support::int($data['wordCount'] ?? 0);
        if ($wordCount <= 0) throw new DomainException('字数必须大于零。');
        $currentYear = (int) date('Y');
        $firstPrintYear = Support::int($data['firstPrintYear'] ?? $currentYear, $currentYear);
        if ($firstPrintYear < 1900 || $firstPrintYear > $currentYear + 1) {
            throw new DomainException('首印年份不合法。');
        }
        $org = $this->requireOrg($orgId);
        if (!$org['is_active']) throw new DomainException('申请机关已停用。');
        if (in_array($org['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) {
            throw new DomainException('大会、常委会与审计席不编定书籍号；请选择常设业务机关。');
        }
        $langCode = Support::int($data['languageCode'] ?? 0);
        $contentCode = Support::int($data['contentCode'] ?? 0);
        $lang = Db::one("SELECT * FROM code_table_entries WHERE table_type = 'Language' AND code = ? AND is_active = 1", [$langCode]);
        $content = Db::one("SELECT * FROM code_table_entries WHERE table_type = 'Content' AND code = ? AND is_active = 1", [$contentCode]);
        if (!$lang || !$content) throw new DomainException('语言类别或内容类别无效。');
        $year = (int) date('Y');
        $slaText = (string) (Db::val('SELECT value FROM settings WHERE key = ?', ['book.sla_workdays']) ?? '');
        $slaDays = preg_match('/^\d+$/', $slaText) && (int) $slaText > 0 && (int) $slaText <= 3650 ? (int) $slaText : 30;
        $serial = 0;
        Db::begin();
        try {
            // 先以现有最大序号校准流水，兼容种子与旧数据；之后使用持久化序号原子递增，避免并发撞号。
            $existingMax = (int) Db::val('SELECT COALESCE(MAX(serial), 0) FROM book_numbers
                WHERE language_code = ? AND content_code = ? AND year = ?', [$langCode, $contentCode, $year]);
            Sequence::ensureAtLeast("BN-{$langCode}-{$contentCode}", $year, $existingMax);
            $serial = Sequence::nextNumber("BN-{$langCode}-{$contentCode}", $year);
            if ($serial > 999) throw new DomainException('本年度该类别流水号已用尽。');
            $number = sprintf('%d%02d-%02d%03d', $langCode, $contentCode, $year % 100, $serial);
            $id = Db::insert('book_numbers', [
                'number' => $number, 'language_code' => $langCode, 'content_code' => $contentCode, 'year' => $year,
                'serial' => $serial, 'title' => $title, 'language' => $lang['label'], 'category' => $content['label'],
                'word_count' => $wordCount, 'first_print_year' => $firstPrintYear,
                'applicant_org_unit_id' => $org['id'], 'applicant_member_id' => $member['id'], 'status' => 'Allocated',
                'allocated_at' => Support::now(), 'deadline' => Support::addWorkdays(Support::now(), $slaDays),
                'note' => Support::str($data['note'] ?? ''), 'created_at' => Support::now(),
            ]);
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $composition = $lang['label'] . ' · ' . $content['label'];
        $this->app->audit('编定书籍号', 'book', "{$number} {$title}");
        return $this->ok(['id' => $id, 'number' => $number, 'composition' => $composition], 201);
    }

    public function printNumber(string $id): Response
    {
        $member = $this->app->requireMember();
        $book = $this->find('book_numbers', (int) $id, '书籍号不存在。');
        if ($book['status'] === 'Voided') throw new DomainException('已作废书籍号不能登记编印。');
        if ($book['status'] === 'Printed') throw new DomainException('该书籍号已登记编印。');
        // 与作废/ASP.NET 一致：申请编印是机关管理行为，普通申请人不能自行确认编印。
        if (!Auth::isAdmin((int) $member['id']) && !Auth::canManage((int) $member['id'], (int) $book['applicant_org_unit_id'])) {
            throw new \Shuheng\ForbiddenException('只有申请机关或管理员可以登记编印。');
        }
        Db::update('book_numbers', ['status' => 'Printed'], 'id = ?', [$book['id']]);
        $this->app->audit('登记编印', 'book', (string) $book['number']);
        return $this->ok(['ok' => true]);
    }

    public function void(string $id): Response
    {
        $member = $this->app->requireMember();
        $book = $this->find('book_numbers', (int) $id, '书籍号不存在。');
        if ($book['status'] !== 'Allocated') throw new DomainException('只有已编定未使用的书籍号可以作废。');
        if (!Auth::isAdmin((int) $member['id']) && !Auth::canManage((int) $member['id'], (int) $book['applicant_org_unit_id'])) {
            throw new \Shuheng\ForbiddenException('只有申请机关或管理员可以作废书籍号。');
        }
        $reason = Support::str($this->app->request->input('reason'));
        if ($reason === '') throw new DomainException('请填写作废理由。');
        Db::update('book_numbers', ['status' => 'Voided', 'note' => trim($book['note'] . '；作废：' . $reason, '；')], 'id = ?', [$book['id']]);
        $this->app->audit('作废书籍号', 'book', (string) $book['number'] . ' ' . $reason);
        return $this->ok(['ok' => true]);
    }

    private function canRead(array $book, array $member): bool
    {
        return Auth::isAdmin((int) $member['id'])
            || (int) $book['applicant_member_id'] === (int) $member['id']
            || Auth::canManage((int) $member['id'], (int) $book['applicant_org_unit_id']);
    }
}
