<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\OrgRules;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 机关树。大会、常委会、审计席、中央工作局为纲要特设机构：
 * 不得改性质、改上级或停用；常委会与审计席的席位只能由选举产生。
 */
final class OrgUnitsController extends Controller
{
    private const TYPES = ['Assembly', 'StandingCommittee', 'Bureau', 'Committee', 'Secretariat', 'AuditBoard', 'Corps', 'Agency', 'Department', 'Branch'];

    public function index(): Response
    {
        $this->app->requireMember();
        $operational = $this->app->request->bool('operational', false);
        $sql = 'SELECT * FROM org_units WHERE is_active = 1';
        if ($operational) $sql .= " AND type NOT IN ('Assembly','StandingCommittee','AuditBoard') AND code != 'BUREAU'";
        $sql .= ' ORDER BY level, sort_order, id';
        $rows = Db::all($sql);
        $now = Support::now();
        foreach ($rows as &$row) {
            $row['seats_filled'] = (int) Db::val(
                "SELECT COUNT(*) FROM appointments WHERE org_unit_id = ? AND revoked_at IS NULL AND (end_at IS NULL OR end_at = '' OR end_at > ?)",
                [$row['id'], $now]
            );
            $row['member_count'] = (int) Db::val("SELECT COUNT(*) FROM members WHERE org_unit_id = ? AND status = 'Active'", [$row['id']]);
            $row['admin_count'] = (int) Db::val(
                "SELECT COUNT(DISTINCT a.member_id) FROM appointments a JOIN roles r ON r.id = a.role_id
                 WHERE a.org_unit_id = ? AND a.revoked_at IS NULL AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) AND r.is_administrative = 1",
                [$row['id'], $now]
            );
        }
        return $this->ok($rows);
    }

    public function publicList(): Response
    {
        $rows = Db::all('SELECT id, name, short_name, code, type, level, parent_id FROM org_units WHERE is_active = 1 ORDER BY level, sort_order, id');
        return $this->ok($rows);
    }

    /**
     * 读取机关详情：基本信息、上级路径、在册成员与当前有效席位。
     * 与 ASP.NET 版的 Detail 接口保持一致，供组织架构页按需展开。
     */
    public function show(string $id): Response
    {
        $this->app->requireMember();
        $unit = $this->find('org_units', (int) $id, '机关不存在。');

        // 自下而上回溯上级链，再反转为“根 → 直接上级”的正序路径；带环路保护，避免脏数据死循环。
        $path = [];
        $seen = [];
        $parentId = $unit['parent_id'] ? (int) $unit['parent_id'] : 0;
        while ($parentId > 0 && !isset($seen[$parentId])) {
            $seen[$parentId] = true;
            $ancestor = Db::one('SELECT id, name, type, parent_id FROM org_units WHERE id = ?', [$parentId]);
            if (!$ancestor) break;
            $path[] = ['id' => (int) $ancestor['id'], 'name' => $ancestor['name'], 'type' => $ancestor['type']];
            $parentId = $ancestor['parent_id'] ? (int) $ancestor['parent_id'] : 0;
        }
        $path = array_reverse($path);

        $members = Db::all(
            "SELECT id, handle, display_name, status FROM members
             WHERE org_unit_id = ? AND status != 'Deleted' ORDER BY id",
            [$unit['id']]
        );
        $now = Support::now();
        $seats = Db::all(
            "SELECT a.id, a.member_id, m.display_name AS member, r.name AS role, r.code AS role_code,
                    a.start_at, a.end_at, a.term_no
             FROM appointments a
             JOIN roles r ON r.id = a.role_id
             LEFT JOIN members m ON m.id = a.member_id
             WHERE a.org_unit_id = ? AND a.revoked_at IS NULL
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
             ORDER BY a.id",
            [$unit['id'], $now]
        );

        $unit['path'] = $path;
        $unit['members'] = $members;
        $unit['seats'] = $seats;
        return $this->ok($unit);
    }

    public function store(): Response
    {
        $member = $this->app->requireAdmin();
        $data = $this->app->request->body;
        $name = Support::str($data['name'] ?? '');
        $code = strtoupper(Support::str($data['code'] ?? ''));
        $type = Support::str($data['type'] ?? 'Department');
        $parentId = !empty($data['parentId']) ? (int) $data['parentId'] : null;
        if ($name === '' || $code === '') throw new DomainException('机关名称与代码不能为空。');
        if (!preg_match('/^[A-Z0-9_\-]{2,40}$/', $code)) throw new DomainException('机关代码应为 2 至 40 位大写字母、数字、下划线或连字符。');
        if (!in_array($type, self::TYPES, true)) throw new DomainException('机关类型无效。');
        if (Db::exists('org_units', 'code = ?', [$code])) throw new DomainException('机关代码已存在。');
        if (in_array($type, ['Assembly', 'StandingCommittee', 'AuditBoard', 'Bureau'], true) && !Auth::isFounder((int) $member['id'])) {
            throw new DomainException('特设机构只能由会长依纲要设立。');
        }
        // 大会、常委会、审计席、中央工作局均为纲要特设的唯一机构，不允许重复设立。
        if (in_array($type, ['Assembly', 'StandingCommittee', 'AuditBoard', 'Bureau'], true)
            && Db::exists('org_units', 'type = ? AND is_active = 1', [$type])) {
            throw new DomainException('该特设机构已存在，不能重复设立。');
        }
        $parent = null;
        if ($parentId) {
            $parent = $this->requireOrg($parentId);
            if (in_array($parent['type'], ['Assembly', 'StandingCommittee', 'AuditBoard'], true)) {
                throw new DomainException('大会、常委会、审计席不设下级机关。');
            }
        }
        $level = $parent ? (int) $parent['level'] + 1 : 1;
        $seatLimit = null;
        $seatPolicy = 'Unlimited';
        $selectionMode = 'Appointed';
        $termMonths = null;
        $maxTerms = null;
        $seatCodes = '';
        if ($type === 'Bureau') { $seatLimit = 2; $seatPolicy = 'Fixed'; $selectionMode = 'Succession'; $seatCodes = 'FOUNDER,VICE_FOUNDER'; }
        if ($type === 'StandingCommittee') { $seatLimit = 5; $seatPolicy = 'Max'; $selectionMode = 'Elected'; $termMonths = 3; $maxTerms = 4; $seatCodes = 'STANDING_COMMITTEE_MEMBER'; }
        if ($type === 'AuditBoard') { $seatLimit = 2; $seatPolicy = 'Fixed'; $selectionMode = 'Elected'; $termMonths = 12; $maxTerms = 2; $seatCodes = 'AUDITOR'; }
        $id = Db::insert('org_units', [
            'name' => $name, 'short_name' => Support::str($data['shortName'] ?? ''), 'code' => $code, 'type' => $type,
            'description' => Support::str($data['description'] ?? ''), 'parent_id' => $parentId, 'level' => $level,
            'sort_order' => Support::int($data['sortOrder'] ?? 0), 'is_active' => 1, 'seat_limit' => $seatLimit,
            'seat_policy' => $seatPolicy, 'selection_mode' => $selectionMode, 'term_months' => $termMonths,
            'max_consecutive_terms' => $maxTerms, 'seat_role_codes' => $seatCodes, 'created_at' => Support::now(),
        ]);
        $this->app->audit('设立机关', 'org', "{$name}（{$code}）");
        return $this->ok(['id' => $id], 201);
    }

    public function update(string $id): Response
    {
        $this->app->requireAdmin();
        $unit = $this->requireOrg((int) $id);
        $data = $this->app->request->body;
        $locked = OrgRules::isProtected($unit);
        $name = Support::str($data['name'] ?? $unit['name']);
        $code = strtoupper(Support::str($data['code'] ?? $unit['code']));
        $type = Support::str($data['type'] ?? $unit['type']);
        $parentId = array_key_exists('parentId', $data) && $data['parentId'] ? (int) $data['parentId'] : null;

        if ($locked) {
            if ($name !== $unit['name'] || $code !== $unit['code'] || $type !== $unit['type'] || $parentId !== ($unit['parent_id'] ? (int) $unit['parent_id'] : null)) {
                throw new DomainException('议事、监督或固定核心机构的名称、代码、性质与上级不得变更。');
            }
        }
        if (!in_array($type, self::TYPES, true)) throw new DomainException('机关类型无效。');
        if ($parentId === (int) $unit['id']) throw new DomainException('机关不能以自身为上级。');
        if ($parentId) {
            $this->requireOrg($parentId);
            if (in_array($parentId, Auth::descendants((int) $unit['id']), true)) throw new DomainException('不能把本机关的下级设为上级，避免形成环。');
        }
        if (Db::exists('org_units', 'code = ? AND id != ?', [$code, $unit['id']])) throw new DomainException('机关代码已被其他机关使用。');
        $level = 1;
        if ($parentId) {
            $level = (int) Db::val('SELECT level FROM org_units WHERE id = ?', [$parentId]) + 1;
        }
        Db::update('org_units', [
            'name' => $name, 'short_name' => Support::str($data['shortName'] ?? $unit['short_name']),
            'code' => $code, 'type' => $type, 'description' => Support::str($data['description'] ?? $unit['description']),
            'parent_id' => $parentId, 'level' => $level, 'sort_order' => Support::int($data['sortOrder'] ?? $unit['sort_order']),
        ], 'id = ?', [$unit['id']]);
        $this->app->audit('修改机关', 'org', $name);
        return $this->ok(['ok' => true]);
    }

    public function deactivate(string $id): Response
    {
        $this->app->requireAdmin();
        $unit = $this->requireOrg((int) $id);
        if (OrgRules::isProtected($unit)) throw new DomainException('议事、监督或固定核心机构不得停用。');
        if (Db::exists('org_units', 'parent_id = ? AND is_active = 1', [$unit['id']])) throw new DomainException('请先处理下级机关，再停用本机关。');
        if (Db::count('members', 'org_unit_id = ? AND status = \'Active\'', [$unit['id']]) > 0) {
            throw new DomainException('该机关仍有在册机构成员，请先调动或解除归属。');
        }
        Db::update('org_units', ['is_active' => 0], 'id = ?', [$unit['id']]);
        $this->app->audit('停用机关', 'org', $unit['name']);
        return $this->ok(['ok' => true]);
    }
}
