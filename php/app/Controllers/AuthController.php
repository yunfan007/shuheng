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
 * 认证与会话：登录、注册、当前账户、改密、TOTP。
 * 普通会员与护航人员不加入机关；机构成员只可向可接纳机关申请。
 */
final class AuthController extends Controller
{
    private const MAX_FAILURES = 5;

    public function login(): Response
    {
        $handle = Support::str($this->app->request->input('handle'));
        $password = (string) $this->app->request->input('password', '');
        $totp = Support::str($this->app->request->input('totp'));
        $key = $handle . '|' . Support::clientIp();
        $attempt = Db::one('SELECT * FROM login_attempts WHERE attempt_key = ?', [$key]);
        if ($attempt && $attempt['reset_at'] > Support::now() && (int) $attempt['count'] >= self::MAX_FAILURES) {
            throw new DomainException('登录失败次数过多，请十五分钟后再试。');
        }

        $member = Db::one('SELECT * FROM members WHERE handle = ? OR email = ? LIMIT 1', [$handle, $handle]);
        if (!$member || !Support::verifyPassword($password, (string) $member['password_hash'])) {
            $this->recordFailure($key);
            $this->app->audit('登录失败', 'auth', "账号 {$handle}", $member['id'] ?? null);
            throw new DomainException('会内称谓或口令不正确。');
        }
        if (!in_array((string) $member['status'], ['Active', 'Pending', 'Banned'], true)) {
            throw new DomainException('账号当前状态不可登录，如有异议请依纲要提起申诉。');
        }
        if (!empty($member['totp_enabled'])) {
            if ($totp === '') return $this->ok(['requiresTotp' => true]);
            if (!Support::totpVerify((string) $member['totp_secret'], $totp)) {
                $this->recordFailure($key);
                throw new DomainException('动态口令人不符。');
            }
        }

        Db::delete('login_attempts', 'attempt_key = ?', [$key]);
        Db::update('members', ['last_login_at' => Support::now()], 'id = ?', [$member['id']]);
        Auth::signIn($member);
        $this->app->member = Auth::member();
        $this->app->audit('登录', 'auth', "账号 {$member['handle']}", (int) $member['id']);
        return $this->ok(['ok' => true, 'forcePasswordChange' => (bool) $member['force_password_change']]);
    }

    public function logout(): Response
    {
        Auth::signOut();
        $this->app->member = null;
        return $this->ok(['ok' => true]);
    }

    public function me(): Response
    {
        if (!$this->app->member) return $this->ok(['authenticated' => false]);
        $member = $this->app->member;
        $now = Support::now();
        $roles = Db::all(
            'SELECT a.id, r.code AS role, r.name AS role_name, o.name AS org_unit, a.org_unit_id, a.start_at, a.end_at
             FROM appointments a JOIN roles r ON r.id = a.role_id LEFT JOIN org_units o ON o.id = a.org_unit_id
             WHERE a.member_id = ? AND a.revoked_at IS NULL
               AND (a.start_at IS NULL OR a.start_at <= ?)
               AND (a.end_at IS NULL OR a.end_at = \'\' OR a.end_at > ?)
             ORDER BY r.rank DESC',
            [$member['id'], $now, $now]
        );
        $isAdmin = Auth::isAdmin((int) $member['id']);
        $isFounder = Auth::isFounder((int) $member['id']);
        $managed = Auth::managedOrgUnitIds((int) $member['id']);
        $unread = Db::count('notifications', 'member_id = ? AND is_read = 0', [$member['id']]);
        $pending = $this->pendingApprovals((int) $member['id'], $isFounder, $managed);

        return $this->ok([
            'authenticated' => true, 'id' => (int) $member['id'], 'handle' => $member['handle'],
            'displayName' => $member['display_name'], 'email' => $member['email'], 'nickname' => $member['nickname'],
            'status' => $member['status'], 'statusLabel' => Labels::of($member['status']),
            'category' => $member['category'], 'categoryLabel' => Labels::of($member['category']),
            'orgUnit' => $this->orgName($member['org_unit_id']), 'orgUnitId' => $member['org_unit_id'] ? (int) $member['org_unit_id'] : null,
            'forcePasswordChange' => (bool) $member['force_password_change'], 'totpEnabled' => (bool) $member['totp_enabled'],
            'joinedAt' => $member['joined_at'], 'lastLoginAt' => $member['last_login_at'], 'roles' => $roles,
            'isAdmin' => $isAdmin, 'isFounder' => $isFounder, 'isOversight' => Auth::isOversight((int) $member['id']),
            'unread' => $unread, 'pendingApprovals' => $pending,
            'capabilities' => [
                'members' => $isAdmin, 'orgUnits' => $isAdmin, 'legal' => $isAdmin, 'votes' => $isAdmin,
                'tickets' => $isAdmin, 'documents' => $isAdmin, 'exams' => $isAdmin, 'bookNumbers' => $isAdmin,
                'finance' => $isAdmin, 'discipline' => $isAdmin, 'keys' => true, 'managedOrgUnitIds' => $managed,
            ],
            'managedOrgUnitIds' => $managed, 'productName' => '枢衡',
        ]);
    }

    public function register(): Response
    {
        // 注册开关由系统设置控制；关闭后仍保留管理员在后台代建账号的能力。
        $registration = Db::val('SELECT value FROM settings WHERE key = ?', ['registration.enabled']);
        if ($registration === 'false') throw new DomainException('当前未开放自助注册，请联系管理员。');
        $handle = Support::str($this->app->request->input('handle'));
        $email = Support::str($this->app->request->input('email'));
        $password = (string) $this->app->request->input('password', '');
        $category = Support::str($this->app->request->input('category', 'Client'));
        $targetId = $this->app->request->input('targetOrgUnitId');
        $hasExpelled = Support::bool($this->app->request->input('hasBeenExpelled', false));
        $expelledDetail = Support::str($this->app->request->input('expelledDetail'));
        if (mb_strlen($handle) < 2 || mb_strlen($handle) > 64) throw new DomainException('会内称谓应为 2 至 64 字。');
        if (!str_contains($email, '@') || strlen($email) < 5) throw new DomainException('法定邮箱格式不正确。');
        if (strlen($password) < 8) throw new DomainException('口令至少八位。');
        if (!in_array($category, ['Client', 'Escort', 'Institutional'], true)) throw new DomainException('会员类别无效。');
        if ($hasExpelled && $expelledDetail === '') throw new DomainException('曾受开除者，应在申请中申明时间、事由与限制期。');
        if (Db::exists('members', 'handle = ?', [$handle])) throw new DomainException('该会内称谓已被使用。');
        if (Db::exists('members', 'email = ?', [$email])) throw new DomainException('该邮箱已登记。');

        $target = null;
        if ($category === 'Institutional') {
            if (!$targetId) throw new DomainException('机构成员应选择拟任职机关或工作团。');
            $target = Db::one('SELECT * FROM org_units WHERE id = ? AND is_active = 1', [(int) $targetId]);
            if (!$target || !\Shuheng\OrgRules::acceptsMembership($target)) {
                throw new DomainException('拟任职机关不存在、已停用，或属于大会、常委会、审计席、中央工作局等不可由入会直接进入的机构。');
            }
        }
        $committee = Db::one("SELECT * FROM org_units WHERE code = 'COMMITTEE' AND is_active = 1");
        if (!$committee) throw new DomainException('中央工作委员会尚未设立，暂不能受理入会申请。');

        $now = Support::now();
        [$memberId, $applicationId] = Db::transaction(function () use ($handle, $email, $password, $category, $target, $committee, $now, $hasExpelled, $expelledDetail) {
            $memberId = Db::insert('members', [
                'handle' => $handle, 'nickname' => Support::str($this->app->request->input('nickname'), $handle),
                'display_name' => Support::str($this->app->request->input('displayName'), $handle), 'email' => $email,
                'password_hash' => Support::hashPassword($password), 'category' => $category, 'status' => 'Pending',
                'contact' => Support::str($this->app->request->input('contact'), $email), 'joined_at' => $now,
                'force_password_change' => 0, 'totp_enabled' => 0, 'created_at' => $now,
            ]);
            $applicationId = Db::insert('membership_applications', [
                'applicant_member_id' => $memberId, 'category' => $category, 'target_org_unit_id' => $target ? (int) $target['id'] : null,
                'motto' => Support::str($this->app->request->input('motto')), 'intents' => '',
                'referrer' => Support::str($this->app->request->input('referrer')), 'source' => Support::str($this->app->request->input('source'), '平台'),
                'has_been_expelled' => $hasExpelled ? 1 : 0, 'expelled_detail' => $expelledDetail,
                'identity_verified' => 0, 'status' => 'Pending', 'created_at' => $now,
            ]);
            Db::insert('approval_steps', [
                'application_id' => $applicationId, 'org_unit_id' => (int) $committee['id'], 'order' => 1,
                'decision' => 'Pending', 'created_at' => $now,
            ]);
            return [$memberId, $applicationId];
        });
        $message = $handle . '（' . $handle . '）申请入会；类别：' . Labels::of($category)
            . ($target ? '，拟任职' . $target['name'] . '。' : '，不加入机关。');
        $this->app->notifyOrgAdmins((int) $committee['id'], '新的入会申请', $message, 'Approval', 'membership_application', $applicationId);
        $this->app->audit('提交入会申请', 'application', $message, $memberId);
        return $this->ok(['applicationId' => $applicationId, 'status' => 'Pending']);
    }

    public function changePassword(): Response
    {
        $member = $this->app->requireMember();
        $current = (string) $this->app->request->input('currentPassword', '');
        $new = (string) $this->app->request->input('newPassword', '');
        if (!Support::verifyPassword($current, $member['password_hash'])) throw new DomainException('原口令不正确。');
        $forcedFounder = !empty($member['force_password_change']) && Auth::isFounder((int) $member['id']);
        if (strlen($new) < ($forcedFounder ? 12 : 8)) {
            throw new DomainException($forcedFounder ? '会长首登改密至少使用 12 位口令。' : '新口令至少八位。');
        }
        if (Support::verifyPassword($new, $member['password_hash'])) throw new DomainException('新口令不能与原口令相同。');
        if (Db::update('members', ['password_hash' => Support::hashPassword($new), 'force_password_change' => 0], 'id = ?', [$member['id']]) !== 1) {
            throw new DomainException('口令未能更新，请稍后重试。');
        }
        // 清除首登标记后立即读取新状态并轮换 SID，避免当前请求仍持有旧会话快照。
        $fresh = Db::one('SELECT * FROM members WHERE id = ?', [$member['id']]);
        if (!$fresh) throw new DomainException('会员记录不存在，口令未能更新。');
        Auth::signIn($fresh);
        $this->app->member = $fresh;
        $this->app->audit('修改口令', 'auth');
        return $this->ok(['ok' => true]);
    }

    public function setupTotp(): Response
    {
        $member = $this->app->requireMember();
        if (!empty($member['totp_enabled'])) throw new DomainException('已启用动态口令，如需重置请先关闭。');
        $secret = Support::totpSecret();
        Db::update('members', ['totp_secret' => $secret], 'id = ?', [$member['id']]);
        return $this->ok(['secret' => $secret, 'otpauth' => Support::totpUri('枢衡', $member['handle'], $secret)]);
    }

    public function enableTotp(): Response
    {
        $member = $this->app->requireMember();
        if (empty($member['totp_secret'])) throw new DomainException('请先生成动态口令密钥。');
        if (!Support::totpVerify((string) $member['totp_secret'], Support::str($this->app->request->input('code')))) {
            throw new DomainException('动态口令人不符。');
        }
        Db::update('members', ['totp_enabled' => 1], 'id = ?', [$member['id']]);
        $this->app->audit('启用动态口令', 'auth');
        return $this->ok(['ok' => true]);
    }

    public function disableTotp(): Response
    {
        $member = $this->app->requireMember();
        if (!Support::verifyPassword((string) $this->app->request->input('password', ''), $member['password_hash'])) {
            throw new DomainException('口令不正确。');
        }
        if (!empty($member['totp_enabled']) && !Support::totpVerify((string) $member['totp_secret'], Support::str($this->app->request->input('code')))) {
            throw new DomainException('动态口令人不符。');
        }
        Db::update('members', ['totp_enabled' => 0, 'totp_secret' => ''], 'id = ?', [$member['id']]);
        $this->app->audit('关闭动态口令', 'auth');
        return $this->ok(['ok' => true]);
    }

    private function recordFailure(string $key): void
    {
        $now = Support::now();
        $attempt = Db::one('SELECT * FROM login_attempts WHERE attempt_key = ?', [$key]);
        if (!$attempt || $attempt['reset_at'] <= $now) {
            $resetAt = Support::afterMinutes(15);
            if ($attempt) Db::update('login_attempts', ['count' => 1, 'reset_at' => $resetAt], 'attempt_key = ?', [$key]);
            else Db::insert('login_attempts', ['attempt_key' => $key, 'count' => 1, 'reset_at' => $resetAt]);
        } else {
            Db::update('login_attempts', ['count' => (int) $attempt['count'] + 1], 'attempt_key = ?', [$key]);
        }
    }

    private function pendingApprovals(int $memberId, bool $isFounder, array $managed): int
    {
        if ($isFounder) {
            return Db::count('approval_steps s JOIN membership_applications a ON a.id = s.application_id', "s.decision = 'Pending' AND a.status = 'Pending'");
        }
        if (!$managed) return 0;
        $in = implode(',', array_fill(0, count($managed), '?'));
        return Db::count(
            'approval_steps s JOIN membership_applications a ON a.id = s.application_id',
            "s.decision = 'Pending' AND a.status = 'Pending' AND s.org_unit_id IN ({$in})",
            $managed
        );
    }
}
