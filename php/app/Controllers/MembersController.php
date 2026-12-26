<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 会员与职务。普通会员、护航人员不加入机关；机构成员必须归属机关。
 * 选举/继承席位不得通过普通任命或免职绕过法定程序。
 */
final class MembersController extends Controller
{
    private const CATEGORY = ['Client', 'Escort', 'Institutional'];
    // 通讯录只查展示字段。即使是管理员，也绝不能经由会员接口读取口令散列或 TOTP 密钥。
    private const PUBLIC_FIELDS = 'm.id, m.handle, m.nickname, m.display_name, m.org_unit_id, m.category, m.status, m.joined_at';
    private const PRIVATE_FIELDS = ', m.email, m.contact, m.last_login_at, m.totp_enabled';

    public function index(): Response
    {
        $viewer = $this->app->requireMember();
        $admin = Auth::isAdmin((int) $viewer['id']);
        $fields = self::PUBLIC_FIELDS . ($admin ? self::PRIVATE_FIELDS : '');
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $where = ['1=1'];
        $params = [];
        $q = Support::str($this->app->request->query('q'));
        if ($q !== '') {
            $where[] = $admin ? '(m.handle LIKE ? OR m.display_name LIKE ? OR m.email LIKE ?)' : '(m.handle LIKE ? OR m.display_name LIKE ?)';
            array_push($params, ...array_fill(0, $admin ? 3 : 2, "%{$q}%"));
        }
        $status = Support::str($this->app->request->query('status'));
        if ($status !== '') { $where[] = 'm.status = ?'; $params[] = $status; }
        $category = Support::str($this->app->request->query('category'));
        if ($category !== '') {
            $categoryName = is_numeric($category) ? (self::CATEGORY[(int) $category] ?? '') : $category;
            if ($categoryName !== '') { $where[] = 'm.category = ?'; $params[] = $categoryName; }
        }
        $sqlWhere = implode(' AND ', $where);
        $total = Db::count('members m', $sqlWhere, $params);
        $rows = Db::all(
            "SELECT {$fields}, o.name AS org_unit_name FROM members m LEFT JOIN org_units o ON o.id = m.org_unit_id
             WHERE {$sqlWhere} ORDER BY m.id DESC LIMIT {$size} OFFSET {$offset}",
            $params
        );
        // 一次性取回本页会员的在任职务，避免逐行查询造成 N+1 数据库往返。
        $rolesByMember = [];
        if ($rows) {
            $ids = array_map('intval', array_column($rows, 'id'));
            $marks = implode(',', array_fill(0, count($ids), '?'));
            $now = Support::now();
            $roleRows = Db::all(
                "SELECT a.member_id, r.name FROM appointments a JOIN roles r ON r.id = a.role_id
                 WHERE a.member_id IN ({$marks}) AND a.revoked_at IS NULL
                   AND (a.start_at IS NULL OR a.start_at <= ?)
                   AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)",
                array_merge($ids, [$now, $now])
            );
            foreach ($roleRows as $roleRow) {
                $rolesByMember[(int) $roleRow['member_id']][] = $roleRow['name'];
            }
        }
        foreach ($rows as &$row) {
            $row['org_unit'] = $row['org_unit_name'];
            $row['category_label'] = Labels::of($row['category']);
            $row['status_label'] = Labels::of($row['status']);
            $row['roles'] = $rolesByMember[(int) $row['id']] ?? [];
        }
        return $this->paged($rows, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $viewer = (int) $this->app->requireMember()['id'];
        $private = $viewer === (int) $id || Auth::isAdmin($viewer);
        $fields = self::PUBLIC_FIELDS . ($private ? self::PRIVATE_FIELDS : '');
        $member = Db::one("SELECT {$fields} FROM members m WHERE m.id = ?", [(int) $id]);
        if (!$member) throw new \Shuheng\NotFoundException('会员不存在。');
        $member['org_unit'] = $this->orgName($member['org_unit_id']);
        $member['category_label'] = Labels::of($member['category']);
        $member['status_label'] = Labels::of($member['status']);
        $appointments = Db::all(
            'SELECT a.*, r.code AS role_code, r.name AS role_name, o.name AS org_unit, o.selection_mode, o.seat_role_codes
             FROM appointments a JOIN roles r ON r.id = a.role_id LEFT JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? ORDER BY a.revoked_at IS NULL DESC, a.start_at DESC',
            [$member['id']]
        );
        $now = Support::now();
        foreach ($appointments as &$row) {
            $codes = array_map('trim', explode(',', (string) ($row['seat_role_codes'] ?? '')));
            $row['election_seat'] = in_array($row['selection_mode'], ['Elected', 'Succession'], true)
                || in_array($row['role_code'], $codes, true);
            $row['active'] = empty($row['revoked_at'])
                && (empty($row['start_at']) || $row['start_at'] <= $now)
                && (empty($row['end_at']) || $row['end_at'] > $now);
        }
        $member['appointments'] = $appointments;
        return $this->ok($member);
    }

    /**
     * 读取指定会员的任职记录（含已撤销的历史记录）。
     * 仅返回职务与机关名称等公开任职信息；选举/继承/法定席位另标记 electionSeat。
     */
    public function appointments(string $id): Response
    {
        $this->app->requireMember();
        $member = $this->find('members', (int) $id, '会员不存在。');
        $rows = Db::all(
            "SELECT a.id, r.name AS role, r.code AS role_code, o.name AS org_unit, a.org_unit_id,
                    a.start_at, a.end_at, a.term_no, a.revoked_at, o.selection_mode, o.seat_role_codes
             FROM appointments a
             JOIN roles r ON r.id = a.role_id
             LEFT JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? ORDER BY a.id DESC",
            [$member['id']]
        );
        $fixedSeats = ['STANDING_COMMITTEE_MEMBER', 'AUDITOR', 'FOUNDER', 'VICE_FOUNDER'];
        foreach ($rows as &$row) {
            $codes = array_map('trim', explode(',', (string) ($row['seat_role_codes'] ?? '')));
            $row['election_seat'] = in_array($row['selection_mode'] ?? '', ['Elected', 'Succession'], true)
                || in_array($row['role_code'] ?? '', $fixedSeats, true)
                || in_array($row['role_code'] ?? '', $codes, true);
            unset($row['selection_mode'], $row['seat_role_codes']);
        }
        return $this->ok($rows);
    }

    public function roles(): Response
    {
        $this->app->requireAdmin();
        return $this->ok(Db::all('SELECT * FROM roles ORDER BY rank DESC, id'));
    }

    public function store(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $handle = Support::str($data['handle'] ?? '');
        $email = Support::str($data['email'] ?? '');
        $password = (string) ($data['password'] ?? '');
        $category = $this->normalizeCategory($data['category'] ?? 'Client');
        if ($handle === '' || mb_strlen($handle) > 64) throw new DomainException('会内称谓不能为空且不超过 64 字。');
        if (!str_contains($email, '@')) throw new DomainException('邮箱格式不正确。');
        if (strlen($password) < 8) throw new DomainException('初始口令至少八位。');
        if (Db::exists('members', 'handle = ?', [$handle])) throw new DomainException('该会内称谓已被使用。');
        if (Db::exists('members', 'email = ?', [$email])) throw new DomainException('该邮箱已登记。');
        $orgId = $this->validateOrgForCategory($category, $data['orgUnitId'] ?? null);
        $now = Support::now();
        $id = Db::insert('members', [
            'handle' => $handle, 'nickname' => Support::str($data['nickname'] ?? '', $handle),
            'display_name' => Support::str($data['displayName'] ?? '', $handle), 'email' => $email,
            'password_hash' => Support::hashPassword($password), 'org_unit_id' => $orgId,
            'category' => $category, 'status' => 'Active', 'contact' => Support::str($data['contact'] ?? '', $email),
            'force_password_change' => 1, 'joined_at' => $now, 'created_at' => $now,
        ]);
        $this->app->audit('新增会员', 'member', "{$handle}（{$category}）");
        return $this->ok(['id' => $id], 201);
    }

    public function update(string $id): Response
    {
        $admin = $this->app->requireAdmin();
        $member = $this->find('members', (int) $id, '会员不存在。');
        $data = $this->app->request->body;
        $now = Support::now();
        $holdsBureauSeat = Db::existsSql(
            "SELECT 1 FROM appointments a JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? AND o.code = 'BUREAU' AND a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) LIMIT 1",
            [$member['id'], $now, $now]
        );
        if ($holdsBureauSeat && (int) $admin['id'] !== (int) $member['id'] && !Auth::isFounder((int) $admin['id'])) {
            throw new DomainException('中央工作局成员的档案只能由本人或会长修改。');
        }
        $category = $this->normalizeCategory($data['category'] ?? $member['category']);
        $orgId = $this->validateOrgForCategory($category, $data['orgUnitId'] ?? $member['org_unit_id']);
        $status = Support::str($data['status'] ?? $member['status']);
        if ($status !== $member['status'] && (!in_array($member['status'], ['Active', 'Suspended'], true) || !in_array($status, ['Active', 'Suspended'], true))) {
            throw new DomainException('入会、封禁、除名及其恢复须经对应程序，不能在此直接变更。');
        }
        // 选举、继承或中央工作局席位持有人，其类别、机关归属与在册状态只能通过选举/继承/纪律程序变更。
        $protectedSeat = Db::existsSql(
            "SELECT 1 FROM appointments a JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?)
               AND (o.code = 'BUREAU' OR o.selection_mode IN ('Elected','Succession')) LIMIT 1",
            [$member['id'], $now, $now]
        );
        if ($protectedSeat && ($category !== $member['category'] || $orgId !== ($member['org_unit_id'] ? (int) $member['org_unit_id'] : null) || $status !== $member['status'])) {
            throw new DomainException('该会员持有选举、继承或中央工作局席位，其类别、机关与状态须经相应程序变更。');
        }
        $email = Support::str($data['email'] ?? $member['email']);
        if (!str_contains($email, '@')) throw new DomainException('邮箱格式不正确。');
        if (Db::exists('members', 'email = ? AND id != ?', [$email, $member['id']])) throw new DomainException('该邮箱已被其他会员登记。');
        Db::update('members', [
            'display_name' => Support::str($data['displayName'] ?? '', $member['display_name']),
            'nickname' => Support::str($data['nickname'] ?? '', $member['nickname']),
            'email' => $email, 'contact' => Support::str($data['contact'] ?? '', $member['contact']),
            'category' => $category, 'org_unit_id' => $orgId, 'status' => $status,
        ], 'id = ?', [$member['id']]);
        $this->app->audit('修改会员', 'member', $member['handle']);
        return $this->ok(['ok' => true]);
    }

    public function resetPassword(string $id): Response
    {
        $admin = $this->app->requireAdmin();
        $member = $this->find('members', (int) $id, '会员不存在。');
        $now = Support::now();
        $holdsBureauSeat = Db::existsSql(
            "SELECT 1 FROM appointments a JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? AND o.code = 'BUREAU' AND a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = '' OR a.end_at > ?) LIMIT 1",
            [$member['id'], $now, $now]
        );
        if (($holdsBureauSeat || Auth::canIssueCards((int) $member['id'])) && (int) $admin['id'] !== (int) $member['id'] && !Auth::isFounder((int) $admin['id'])) {
            throw new DomainException('中央工作局成员与发卡人员的口令只能由本人或会长重置。');
        }
        $temporary = 'DF-' . strtoupper(bin2hex(random_bytes(4)));
        Db::update('members', [
            'password_hash' => Support::hashPassword($temporary), 'force_password_change' => 1,
        ], 'id = ?', [$member['id']]);
        $this->app->audit('重置会员口令', 'member', $member['handle']);
        return $this->ok(['temporaryPassword' => $temporary]);
    }

    public function appointment(): Response
    {
        $admin = $this->app->requireAdmin();
        $data = $this->app->request->body;
        $member = $this->find('members', (int) ($data['memberId'] ?? 0), '会员不存在。');
        $role = $this->find('roles', (int) ($data['roleId'] ?? 0), '职务不存在。');
        $orgId = !empty($data['orgUnitId']) ? (int) $data['orgUnitId'] : null;
        $org = $orgId ? $this->requireOrg($orgId) : null;

        if ($member['status'] !== 'Active') throw new DomainException('只有在册会员可获任命。');
        if ($member['category'] !== 'Institutional') throw new DomainException('普通会员与护航人员不加入机关，不能任命机关职务。');
        if (!$org) throw new DomainException('机关职务必须指定机关。');
        if (empty($org['is_active'])) throw new DomainException('该机关已停用，不能新设职务。');
        if (!Auth::canManage((int) $admin['id'], $orgId)) {
            throw new DomainException('只能在本人管辖机关内任命职务。');
        }
        // 财务职务虽非行政职务，却与系统管理员一样具备全会发卡权，只能由会长授予。
        if (in_array($role['code'] ?? '', ['FINANCE', 'SYSTEM_ADMIN'], true) && !Auth::isFounder((int) $admin['id'])) {
            throw new DomainException('财务与系统管理员职务只能由会长授予。');
        }
        if (!$this->roleFitsOrg($role['code'], $org)) throw new DomainException('该职务不能设于此机关。');
        if (in_array($org['selection_mode'], ['Elected', 'Succession'], true)) {
            throw new DomainException('该机关席位由选举或继承产生，不能通过普通任命进入；请走选举或继承程序。');
        }
        $activeCount = Db::count('appointments', "org_unit_id = ? AND revoked_at IS NULL AND (end_at IS NULL OR end_at = '' OR end_at > ?)", [$orgId, Support::now()]);
        if (in_array($org['seat_policy'], ['Fixed', 'Max'], true) && $org['seat_limit'] !== null && $activeCount >= (int) $org['seat_limit']) {
            throw new DomainException("该机关席位上限为 {$org['seat_limit']}，现无空缺。");
        }
        if (Db::exists('appointments', "member_id = ? AND role_id = ? AND org_unit_id = ? AND revoked_at IS NULL AND (end_at IS NULL OR end_at = '' OR end_at > ?)", [$member['id'], $role['id'], $orgId, Support::now()])) {
            throw new DomainException('该会员已在此机关担任同一职务。');
        }
        $id = Db::insert('appointments', [
            'member_id' => $member['id'], 'role_id' => $role['id'], 'org_unit_id' => $orgId,
            'appointed_by_member_id' => $admin['id'], 'start_at' => Support::now(), 'end_at' => null,
            'term_no' => 1, 'revoked_at' => null, 'note' => Support::str($data['note'] ?? ''), 'created_at' => Support::now(),
        ]);
        $this->app->audit('任命职务', 'member', "{$member['handle']} → {$role['name']} @ {$org['name']}");
        $this->app->notify((int) $member['id'], '职务任命', "您已被任命为{$role['name']}（{$org['name']}）。", 'Account');
        return $this->ok(['id' => $id], 201);
    }

    public function revokeAppointment(string $id): Response
    {
        $admin = $this->app->requireAdmin();
        $appointment = $this->find('appointments', (int) $id, '任职记录不存在。');
        $role = Db::one('SELECT * FROM roles WHERE id = ?', [$appointment['role_id']]);
        $org = $appointment['org_unit_id'] ? $this->orgName((int) $appointment['org_unit_id']) : '全会';
        $isSeat = false;
        if ($appointment['org_unit_id']) {
            $unit = $this->requireOrg((int) $appointment['org_unit_id']);
            $codes = array_map('trim', explode(',', (string) ($unit['seat_role_codes'] ?? '')));
            $isSeat = in_array($unit['selection_mode'], ['Elected', 'Succession'], true) || in_array($role['code'] ?? '', $codes, true);
        }
        if ($isSeat) throw new DomainException('选举或继承席位不得普通免职，须走罢免、改选或继承程序。');
        if (!empty($appointment['revoked_at'])) throw new DomainException('该任职已撤销。');
        if (in_array($role['code'] ?? '', ['FINANCE', 'SYSTEM_ADMIN'], true) && !Auth::isFounder((int) $admin['id'])) {
            throw new DomainException('财务与系统管理员职务只能由会长撤销。');
        }
        if (!empty($appointment['org_unit_id']) && !Auth::canManage((int) $admin['id'], (int) $appointment['org_unit_id'])) {
            throw new DomainException('只能免去本人管辖机关内的职务。');
        }
        if (empty($appointment['org_unit_id']) && !Auth::isFounder((int) $admin['id'])) {
            throw new DomainException('全会性职务只能由会长免去。');
        }
        Db::update('appointments', ['revoked_at' => Support::now(), 'end_at' => Support::now()], 'id = ?', [$appointment['id']]);
        $this->app->audit('免去职务', 'member', ($role['name'] ?? '职务') . " @ {$org}");
        return $this->ok(['ok' => true]);
    }

    private function normalizeCategory(mixed $value): string
    {
        $category = is_numeric($value) ? (self::CATEGORY[(int) $value] ?? '') : Support::str($value);
        if (!in_array($category, self::CATEGORY, true)) throw new DomainException('会员类别无效。');
        return $category;
    }

    private function validateOrgForCategory(string $category, mixed $orgId): ?int
    {
        if ($category !== 'Institutional') return null;
        $id = Support::int($orgId, 0);
        if ($id <= 0) throw new DomainException('机构成员必须选择所属机关。');
        $org = $this->requireOrg($id);
        if (!$org['is_active']) throw new DomainException('该机关已停用。');
        if (!\Shuheng\OrgRules::acceptsMembership($org)) {
            throw new DomainException('该机关为议事、监督或固定核心机构，不能通过普通会员归属进入。');
        }
        return $id;
    }

    private function roleFitsOrg(string $roleCode, array $org): bool
    {
        return match ($roleCode) {
            'FOUNDER', 'VICE_FOUNDER' => $org['code'] === 'BUREAU',
            'STANDING_COMMITTEE_MEMBER' => $org['code'] === 'ASSEMBLY_STANDING',
            'AUDITOR' => $org['code'] === 'AUDIT_BOARD',
            'COMMITTEE_MEMBER' => $org['code'] === 'COMMITTEE',
            'SECRETARY' => $org['code'] === 'SECRETARIAT',
            'BUREAU_STAFF' => $org['code'] === 'BUREAU_OFFICE',
            'SYSTEM_ADMIN' => $org['code'] === 'BUREAU_OFFICE',
            'FINANCE' => in_array($org['code'], ['BUREAU_OFFICE', 'SECRETARIAT'], true),
            'CORPS_LEADER' => $org['type'] === 'Corps',
            'AGENCY_DIRECTOR' => $org['type'] === 'Agency',
            'MEMBER' => false,
            default => true,
        };
    }
}
