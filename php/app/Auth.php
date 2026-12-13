<?php
declare(strict_types=1);

namespace Shuheng;

/**
 * 会话与权限。所有控制器只通过这里判断“当前是谁、能管哪些机关”，
 * 避免在业务代码里重复解释身份。
 */
final class Auth
{
    public static function member(): ?array
    {
        $id = (int) ($_SESSION['member_id'] ?? 0);
        if ($id <= 0) return null;
        $member = Db::one('SELECT * FROM members WHERE id = ?', [$id]);
        if (!$member) return null;
        if (in_array($member['status'], ['Deleted', 'Expelled'], true)) {
            self::signOut();
            return null;
        }
        return $member;
    }

    public static function signIn(array $member): void
    {
        if (session_status() === PHP_SESSION_ACTIVE) @session_regenerate_id(true);
        $_SESSION['member_id'] = (int) $member['id'];
        $_SESSION['login_at'] = time();
    }

    public static function signOut(): void
    {
        $_SESSION = [];
        if (session_status() === PHP_SESSION_ACTIVE) @session_destroy();
    }

    public static function isAdmin(int $memberId): bool
    {
        // 常委会是监督/常务机构，不是日常行政机关；其成员可查看监督信息，
        // 但不得借此直接改写会员、机关与系统设置。审计员本就不属行政职务。
        return Db::existsSql(
            "SELECT 1 FROM appointments a JOIN roles r ON r.id = a.role_id
             JOIN members m ON m.id = a.member_id AND m.status = 'Active'
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND r.is_administrative = 1 AND r.code != 'STANDING_COMMITTEE_MEMBER' LIMIT 1",
            [$memberId, Support::now()]
        );
    }

    public static function isFounder(int $memberId): bool
    {
        return Db::existsSql(
            "SELECT 1 FROM appointments a JOIN roles r ON r.id = a.role_id
             JOIN members m ON m.id = a.member_id AND m.status = 'Active'
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND r.code = 'FOUNDER' LIMIT 1",
            [$memberId, Support::now()]
        );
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

    public static function isJudicialInspector(int $memberId): bool
    {
        $codes = self::roleCodes($memberId);
        return in_array('JUDICIAL_INSPECTOR', $codes, true) || in_array('AUDITOR', $codes, true);
    }

    public static function roleCodes(int $memberId): array
    {
        $rows = Db::all(
            "SELECT DISTINCT r.code FROM appointments a JOIN roles r ON r.id = a.role_id
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)",
            [$memberId, Support::now()]
        );
        return array_column($rows, 'code');
    }

    /** 管辖范围：本人任职机关 + 全部下级；会长视为全域。 */
    /** 监督视角：行政管理员、审计员与常委会成员可查看审计与监督信息，但不因此获得写入权。 */
    public static function isOversight(int $memberId): bool
    {
        if (self::isAdmin($memberId)) return true;
        return Db::existsSql(
            "SELECT 1 FROM appointments a JOIN roles r ON r.id = a.role_id
             JOIN members m ON m.id = a.member_id AND m.status = 'Active'
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND r.code IN ('AUDITOR','STANDING_COMMITTEE_MEMBER') LIMIT 1",
            [$memberId, Support::now()]
        );
    }

    public static function managedScope(int $memberId): array
    {
        if (self::isFounder($memberId)) {
            return array_map('intval', array_column(Db::all('SELECT id FROM org_units WHERE is_active = 1'), 'id'));
        }
        $units = Db::all(
            "SELECT DISTINCT a.org_unit_id FROM appointments a JOIN roles r ON r.id = a.role_id
             WHERE a.member_id = ? AND a.org_unit_id IS NOT NULL AND a.revoked_at IS NULL
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND r.is_administrative = 1",
            [$memberId, Support::now()]
        );
        $scope = [];
        $all = Db::all('SELECT id, parent_id FROM org_units');
        $children = [];
        foreach ($all as $unit) $children[(int) ($unit['parent_id'] ?? 0)][] = (int) $unit['id'];
        $queue = array_map(fn ($row) => (int) $row['org_unit_id'], $units);
        while ($queue) {
            $id = array_shift($queue);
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
        if (self::isFounder($memberId)) return true;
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
        } elseif ($scope === 'OrgUnitTree' && !empty($vote['org_unit_id'])) {
            $ids = self::descendants((int) $vote['org_unit_id']);
            $sql .= ' AND org_unit_id IN (' . implode(',', array_fill(0, count($ids), '?')) . ')';
            array_push($params, ...$ids);
        } elseif ($scope === 'RoleCode' && !empty($vote['role_code'])) {
            $sql .= " AND id IN (SELECT a.member_id FROM appointments a JOIN roles r ON r.id = a.role_id
                     WHERE a.revoked_at IS NULL AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
                       AND r.code = ?)";
            $params[] = $now;
            $params[] = $vote['role_code'];
        }
        return array_map('intval', array_column(Db::all($sql, $params), 'id'));
    }

    public static function descendants(int $orgUnitId): array
    {
        $all = Db::all('SELECT id, parent_id FROM org_units');
        $children = [];
        foreach ($all as $unit) $children[(int) ($unit['parent_id'] ?? 0)][] = (int) $unit['id'];
        $ids = [$orgUnitId];
        $queue = [$orgUnitId];
        while ($queue) {
            $id = array_shift($queue);
            foreach ($children[$id] ?? [] as $child) {
                if (!in_array($child, $ids, true)) {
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
