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
                "SELECT COUNT(*) FROM appointments WHERE org_unit_id = ? AND revoked_at IS NULL
                   AND (start_at IS NULL OR start_at <= ?)
                   AND (end_at IS NULL OR end_at = '' OR end_at > ?)",
                [$row['id'], $now, $now]
            );
            $row['member_count'] = (int) Db::val("SELECT COUNT(*) FROM members WHERE org_unit_id = ? AND status = 'Active'", [$row['id']]);
            $row['admin_count'] = (int) Db::val(
                "SELECT COUNT(DISTINCT a.member_id) FROM appointments a JOIN roles r ON r.id = a.role_id
                 WHERE a.org_unit_id = ? AND a.revoked_at IS NULL
                   AND (a.start_at IS NULL OR a.start_at <= ?)
                   AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) AND r.is_administrative = 1",
                [$row['id'], $now, $now]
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
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
             ORDER BY a.id",
            [$unit['id'], $now, $now]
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
            if (empty($parent['is_active'])) throw new DomainException('上级机关不存在或已停用。');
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
        $name = Support::str($data['name'] ?? $unit['name']);
        $code = strtoupper(Support::str($data['code'] ?? $unit['code']));
        $type = Support::str($data['type'] ?? $unit['type']);
        if ($name === '') throw new DomainException('机关名称不可为空。');
        if (!preg_match('/^[A-Z0-9_\-]{2,40}$/', $code)) {
            throw new DomainException('机关代码应为 2 至 40 位大写字母、数字、下划线或连字符。');
        }
        if (!in_array($type, self::TYPES, true)) throw new DomainException('机关类型无效。');
        // 未提交 parentId 时保持原上级，避免局部更新把下属机关误移为顶级机关。
        $parentId = array_key_exists('parentId', $data)
            ? (!empty($data['parentId']) ? (int) $data['parentId'] : null)
            : ($unit['parent_id'] ? (int) $unit['parent_id'] : null);

        $governanceTypes = ['Assembly', 'StandingCommittee', 'AuditBoard'];
        $isGovernance = static fn (string $t): bool => in_array($t, $governanceTypes, true);
        // 纲要特设机构不得由普通机关改设，也不得互相转换；只能通过专门程序设立与变更。
        if ($isGovernance($unit['type']) && $type !== $unit['type']) {
            throw new DomainException('大会、常委会与审计席的机关性质不可改为其他类型。');
        }
        if (!$isGovernance($unit['type']) && $isGovernance($type)) {
            throw new DomainException('不得把普通机关改为大会、常委会或审计席；此类机构应依纲要专设。');
        }
        if ($type === 'Bureau' && $unit['code'] !== 'BUREAU') {
            throw new DomainException('中央工作局为纲要固定机构，不得把普通机关改为工作局。');
        }
        if ($unit['code'] === 'BUREAU' && $type !== 'Bureau') {
            throw new DomainException('中央工作局为固定二席之最高行政机关，机关性质不可变更。');
        }
        if ($unit['code'] === 'BUREAU' && $parentId !== null) {
            throw new DomainException('中央工作局为顶级机关，不隶属于任何上级。');
        }
        if (in_array($unit['code'], ['ASSEMBLY_STANDING', 'AUDIT_BOARD'], true) && $parentId !== null) {
            throw new DomainException('常委会与审计席为独立选举机构，不隶属于行政上级。');
        }
        if ($unit['type'] === 'Assembly' && $parentId !== null) {
            throw new DomainException('全体会员大会非常设，不隶属于任何机关。');
        }

        $locked = OrgRules::isProtected($unit);
        if ($locked) {
            if ($name !== $unit['name'] || $code !== $unit['code'] || $type !== $unit['type'] || $parentId !== ($unit['parent_id'] ? (int) $unit['parent_id'] : null)) {
                throw new DomainException('议事、监督或固定核心机构的名称、代码、性质与上级不得变更。');
            }
        }
        if ($parentId === (int) $unit['id']) throw new DomainException('机关不能以自身为上级。');
        $parent = null;
        if ($parentId) {
            $parent = Db::one('SELECT * FROM org_units WHERE id = ?', [$parentId]);
            if (!$parent || empty($parent['is_active'])) throw new DomainException('上级机关不存在或已停用。');
            if ($isGovernance((string) $parent['type'])) {
                throw new DomainException('大会、常委会与审计席不领导常设行政层级，不能作为上级机关。');
            }
            if (in_array($parentId, Auth::descendants((int) $unit['id']), true)) {
                throw new DomainException('不能把本机关的下级设为上级，避免形成环。');
            }
        }
        if (Db::exists('org_units', 'code = ? AND id != ?', [$code, $unit['id']])) throw new DomainException('机关代码已被其他机关使用。');
        $level = $parent ? (int) $parent['level'] + 1 : 1;
        Db::update('org_units', [
            'name' => $name,
            'short_name' => array_key_exists('shortName', $data)
                ? (Support::str($data['shortName']) ?: $name)
                : $unit['short_name'],
            'code' => $code, 'type' => $type,
            'description' => Support::str($data['description'] ?? $unit['description']),
            'parent_id' => $parentId, 'level' => $level,
            'sort_order' => Support::int($data['sortOrder'] ?? $unit['sort_order']),
        ], 'id = ?', [$unit['id']]);
        // 迁址会改变整个子树的层级，必须递归刷新，否则下级节点的层级会永久错位。
        $this->refreshChildLevels((int) $unit['id'], $level);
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
        // 与 ASP.NET 一致：只要还有未撤销且未到期的在任职务，就不能停用机关。
        $now = Support::now();
        if (Db::exists(
            'appointments',
            'org_unit_id = ? AND revoked_at IS NULL
               AND (start_at IS NULL OR start_at <= ?)
               AND (end_at IS NULL OR end_at = \'\' OR end_at > ?)',
            [$unit['id'], $now, $now]
        )) {
            throw new DomainException('仍有在任职务，须先依程序免职或完成改选，不能停用。');
        }
        Db::update('org_units', ['is_active' => 0], 'id = ?', [$unit['id']]);
        $this->app->audit('停用机关', 'org', $unit['name']);
        return $this->ok(['ok' => true]);
    }

    /**
     * 递归刷新指定机关所有下级的层级号，保证机关树迁址后 level 字段一致。
     */
    private function refreshChildLevels(int $parentId, int $parentLevel): void
    {
        $children = Db::all('SELECT id FROM org_units WHERE parent_id = ?', [$parentId]);
        foreach ($children as $child) {
            $childId = (int) $child['id'];
            $childLevel = $parentLevel + 1;
            Db::update('org_units', ['level' => $childLevel], 'id = ?', [$childId]);
            $this->refreshChildLevels($childId, $childLevel);
        }
    }
}
