<?php
declare(strict_types=1);

namespace Shuheng;

/**
 * 会话与权限。所有控制器只通过这里判断“当前是谁、能管哪些机关”，
 * 避免在业务代码里重复解释身份。
 */
final class Auth
{
    /** 仅这些会员状态允许保留会话；停权、开除、删除及未知状态必须立即失效。 */
    private const SESSION_STATUSES = ['Active', 'Pending', 'Banned'];

    public static function member(): ?array
    {
        $id = (int) ($_SESSION['member_id'] ?? 0);
        if ($id <= 0) return null;
        $member = Db::one('SELECT * FROM members WHERE id = ?', [$id]);
        if (!$member) return null;
        if (!in_array((string) $member['status'], self::SESSION_STATUSES, true)) {
            self::signOut();
            return null;
        }
        return $member;
    }

    public static function signIn(array $member): void
    {
        if (!in_array((string) ($member['status'] ?? ''), self::SESSION_STATUSES, true)) {
            throw new UnauthorizedException('账号当前状态不可建立会话。');
        }
        if (session_status() === PHP_SESSION_ACTIVE) @session_regenerate_id(true);
        $_SESSION['member_id'] = (int) $member['id'];
        $_SESSION['login_at'] = time();
    }

    public static function signOut(): void
    {
        $_SESSION = [];
        if (session_status() === PHP_SESSION_ACTIVE) @session_destroy();
    }

    /** 必须在册、任期内且任职机关仍有效。旧库的空起始时间表示入库即任职。 */
    private static function appointments(int $memberId): array
    {
        $now = Support::now();
        return Db::all("SELECT a.org_unit_id, r.code, r.is_administrative
            FROM appointments a JOIN roles r ON r.id = a.role_id
            JOIN members m ON m.id = a.member_id AND m.status = 'Active'
            LEFT JOIN org_units u ON u.id = a.org_unit_id
            WHERE a.member_id = ? AND a.revoked_at IS NULL AND (a.org_unit_id IS NULL OR u.is_active = 1)
              AND (a.start_at IS NULL OR a.start_at <= ?)
              AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)", [$memberId, $now, $now]);
    }

    public static function isAdmin(int $memberId): bool
    {
        // 常委会是监督/常务机构，不是日常行政机关；其成员可查看监督信息，
        // 但不得借此直接改写会员、机关与系统设置。审计员本就不属行政职务。
        foreach (self::appointments($memberId) as $a)
            if ($a['is_administrative'] && $a['code'] !== 'STANDING_COMMITTEE_MEMBER') return true;
        return false;
    }

    public static function isFounder(int $memberId): bool
    {
        return in_array('FOUNDER', self::roleCodes($memberId), true);
    }

    /** 中央工作委员会司法职权：会长、工作委员会委员、秘书处秘书。 */
    public static function isJudicial(int $memberId): bool
    {
        if (self::isFounder($memberId)) return true;
        $codes = self::roleCodes($memberId);
        return in_array('COMMITTEE_MEMBER', $codes, true) || in_array('SECRETARY', $codes, true);
    }

    public static function isProsecutor(int $memberId): bool
    {
        if (self::isFounder($memberId)) return true;
        return in_array('COMMITTEE_MEMBER', self::roleCodes($memberId), true);
    }

    /** 中央工作局：会长、副会长。 */
    public static function isBureau(int $memberId): bool
    {
        $codes = self::roleCodes($memberId);
        return in_array('FOUNDER', $codes, true) || in_array('VICE_FOUNDER', $codes, true);
    }

    /** 发卡独立于普通机关行政权；沿用在册、任期、撤职和机关启用检查。 */
    public static function canIssueCards(int $memberId): bool
    {
        return (bool) array_intersect(['FOUNDER', 'VICE_FOUNDER', 'FINANCE', 'SYSTEM_ADMIN'], self::roleCodes($memberId));
    }

    public static function isJudicialInspector(int $memberId): bool
    {
        $codes = self::roleCodes($memberId);
        return in_array('JUDICIAL_INSPECTOR', $codes, true) || in_array('AUDITOR', $codes, true);
    }

    public static function roleCodes(int $memberId): array
    {
        return array_values(array_unique(array_column(self::appointments($memberId), 'code')));
    }

    /** 监督视角：行政管理员、审计员与常委会成员可查看审计与监督信息，但不因此获得写入权。 */
    public static function isOversight(int $memberId): bool
    {
        if (self::isAdmin($memberId)) return true;
        return (bool) array_intersect(['AUDITOR', 'STANDING_COMMITTEE_MEMBER'], self::roleCodes($memberId));
    }

    public static function managedScope(int $memberId): array
    {
        $appointments = self::appointments($memberId);
        if (in_array('FOUNDER', array_column($appointments, 'code'), true)) {
            return array_map('intval', array_column(Db::all('SELECT id FROM org_units WHERE is_active = 1'), 'id'));
        }
        $units = array_filter($appointments, fn ($a) => $a['org_unit_id'] && $a['is_administrative']
            && $a['code'] !== 'STANDING_COMMITTEE_MEMBER');
        if (!$units) return [];
        $scope = [];
        $all = Db::all('SELECT id, parent_id FROM org_units WHERE is_active = 1');
        $children = [];
        foreach ($all as $unit) $children[(int) ($unit['parent_id'] ?? 0)][] = (int) $unit['id'];
        $queue = array_map(fn ($row) => (int) $row['org_unit_id'], $units);
        while ($queue) {
            $id = array_pop($queue);
            if (isset($scope[$id])) continue;
            $scope[$id] = true;
            foreach ($children[$id] ?? [] as $child) $queue[] = $child;
        }
        return array_keys($scope);
    }

    public static function canManage(int $memberId, int $orgUnitId): bool
    {
        // 停权、封禁或待审批状态一律不产生管辖权限，避免只读判断被写接口复用。
        if (Db::val('SELECT status FROM members WHERE id = ?', [$memberId]) !== 'Active') return false;
        return in_array($orgUnitId, self::managedScope($memberId), true);
    }

    /** 当前会员可管辖机关的数组，供 /auth/me 返回。 */
    public static function managedOrgUnitIds(int $memberId): array
    {
        return array_values(array_map('intval', self::managedScope($memberId)));
    }

    /** 按表决范围计算应投票人。普通会员和护航人员同样计入全员基数。 */
    public static function eligibleIds(array $vote): array
    {
        $now = Support::now();
        $sql = "SELECT id FROM members WHERE status = 'Active'";
        $params = [];
        $scope = (string) ($vote['scope'] ?? 'AllMembers');
        if ($scope === 'OrgUnit' && !empty($vote['org_unit_id'])) {
            $sql .= ' AND org_unit_id = ?';
            $params[] = (int) $vote['org_unit_id'];
        } elseif ($scope === 'OrgUnit') {
            // 对异常的持久化表决数据默认拒绝：缺少范围编号时
            // 绝不能把投票范围扩大为全体会员。
            return [];
        } elseif ($scope === 'OrgUnitTree' && !empty($vote['org_unit_id'])) {
            $ids = self::descendants((int) $vote['org_unit_id']);
            $sql .= ' AND org_unit_id IN (' . implode(',', array_fill(0, count($ids), '?')) . ')';
            array_push($params, ...$ids);
        } elseif ($scope === 'OrgUnitTree') {
            return [];
        } elseif ($scope === 'RoleCode' && !empty($vote['role_code'])) {
            $sql .= " AND id IN (SELECT a.member_id FROM appointments a JOIN roles r ON r.id = a.role_id
                     WHERE a.revoked_at IS NULL AND a.start_at <= ?
                       AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
                       AND r.code = ?)";
            $params[] = $now;
            $params[] = $now;
            $params[] = $vote['role_code'];
        } elseif ($scope === 'RoleCode') {
            return [];
        } elseif ($scope !== 'AllMembers') {
            return [];
        }
        return array_map('intval', array_column(Db::all($sql, $params), 'id'));
    }

    public static function descendants(int $orgUnitId): array
    {
        $all = Db::all('SELECT id, parent_id FROM org_units');
        $children = [];
        foreach ($all as $unit) $children[(int) ($unit['parent_id'] ?? 0)][] = (int) $unit['id'];
        $ids = [$orgUnitId];
        $seen = [$orgUnitId => true];
        $queue = [$orgUnitId];
        while ($queue) {
            $id = array_shift($queue);
            foreach ($children[$id] ?? [] as $child) {
                // 历史数据若形成环形上下级关系，遍历必须能够终止。
                if (!isset($seen[$child])) {
                    $seen[$child] = true;
                    $ids[] = $child;
                    $queue[] = $child;
                }
            }
        }
        return $ids;
    }

    public static function canVote(array $vote, int $memberId): bool
    {
        return in_array($memberId, self::eligibleIds($vote), true);
    }
}
