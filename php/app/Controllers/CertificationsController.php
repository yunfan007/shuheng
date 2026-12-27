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
 * 认证与证书。认证项目下设若干等级，等级可用“前置级别”形成阶梯；
 * 核发时检查前置证书，续期从到期日或当前日期顺延，暂停、恢复、撤销全程留理由。
 */
final class CertificationsController extends Controller
{
    public function index(): Response
    {
        $this->app->requireMember();
        $certs = Db::all('SELECT * FROM certifications WHERE is_active = 1 ORDER BY category, id');
        foreach ($certs as &$cert) {
            $cert['levels'] = Db::all('SELECT * FROM certification_levels WHERE certification_id = ? ORDER BY rank', [$cert['id']]);
            $cert['subjects'] = Db::all('SELECT * FROM certification_subjects WHERE certification_id = ? ORDER BY id', [$cert['id']]);
            $cert['holders'] = (int) Db::val("SELECT COUNT(*) FROM certification_holders WHERE certification_id = ? AND status = 'Valid'", [$cert['id']]);
        }
        return $this->ok($certs);
    }

    public function store(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $code = strtoupper(Support::str($data['code'] ?? ''));
        $name = Support::str($data['name'] ?? '');
        if ($code === '' || $name === '') throw new DomainException('认证代码与名称不能为空。');
        if (Db::exists('certifications', 'code = ?', [$code])) throw new DomainException('认证代码已存在。');
        $levels = $data['levels'] ?? [];
        if (!is_array($levels) || !$levels) throw new DomainException('至少设置一个等级。');
        $seen = [];
        $seenNames = [];
        foreach ($levels as &$level) {
            $level['name'] = Support::str($level['name'] ?? '');
            $level['rank'] = Support::int($level['rank'] ?? 0);
            $level['prerequisiteLevel'] = Support::str($level['prerequisiteLevel'] ?? '');
            if ($level['name'] === '' || $level['rank'] <= 0) throw new DomainException('每个等级都需要名称和正序号。');
            if (isset($seen[$level['rank']])) throw new DomainException('等级序号不能重复。');
            // 前置关系按级别名称建立，重名会导致前置校验与阶梯关系出现歧义，必须拒绝。
            if (isset($seenNames[$level['name']])) throw new DomainException('等级名称不能重复。');
            $seen[$level['rank']] = $level['name'];
            $seenNames[$level['name']] = true;
            $level['validMonths'] = max(1, Support::int($level['validMonths'] ?? 36, 36));
            $level['passScore'] = Support::int($level['passScore'] ?? 96, 96);
            if ($level['passScore'] <= 0 || $level['passScore'] > 100) throw new DomainException('及格分必须在 1 至 100 之间。');
        }
        foreach ($levels as $level) {
            if ($level['prerequisiteLevel'] !== '' && !in_array($level['prerequisiteLevel'], $seen, true)) {
                throw new DomainException('前置级别必须是本认证已定义的等级。');
            }
        }
        $prerequisites = [];
        foreach ($levels as $level) {
            if ($level['prerequisiteLevel'] !== '') $prerequisites[$level['name']] = $level['prerequisiteLevel'];
        }
        foreach (array_keys($prerequisites) as $name) {
            $seenChain = [];
            $cursor = $name;
            while (isset($prerequisites[$cursor])) {
                if (isset($seenChain[$cursor])) throw new DomainException('认证级别前置关系不能形成循环。');
                $seenChain[$cursor] = true;
                $cursor = $prerequisites[$cursor];
            }
        }
        Db::begin();
        try {
            $id = Db::insert('certifications', [
                'code' => $code, 'name' => $name, 'category' => Support::str($data['category'] ?? 'General'),
                'basis' => Support::str($data['basis'] ?? ''), 'description' => Support::str($data['description'] ?? ''),
                'is_active' => 1, 'created_at' => Support::now(),
            ]);
            foreach ($levels as $level) {
                Db::insert('certification_levels', [
                    'certification_id' => $id, 'name' => $level['name'], 'rank' => $level['rank'],
                    'prerequisite_level' => $level['prerequisiteLevel'], 'valid_months' => $level['validMonths'],
                    'pass_score' => $level['passScore'], 'created_at' => Support::now(),
                ]);
            }
            $subjects = $data['subjects'] ?? [];
            if (is_array($subjects)) {
                foreach (array_unique(array_filter(array_map(fn($s) => Support::str($s), $subjects))) as $subject) {
                    Db::insert('certification_subjects', ['certification_id' => $id, 'name' => $subject, 'description' => '', 'created_at' => Support::now()]);
                }
            }
            Db::commit();
        } catch (\Throwable $e) {
            Db::rollback();
            throw $e;
        }
        $this->app->audit('设立认证', 'certification', "{$code} {$name}");
        return $this->ok(['id' => $id], 201);
    }

    public function holders(): Response
    {
        $member = $this->app->requireMember();
        $isAdmin = Auth::isAdmin((int) $member['id']);
        $where = $isAdmin ? '' : ' WHERE h.member_id = ?';
        $params = $isAdmin ? [] : [(int) $member['id']];
        $rows = Db::all(
            'SELECT h.id, h.member_id, h.certificate_no, h.issued_at, h.expires_at, h.status,
                    h.status_reason, c.name AS certification, l.name AS level, m.display_name AS holder
             FROM certification_holders h JOIN members m ON m.id = h.member_id
             JOIN certifications c ON c.id = h.certification_id LEFT JOIN certification_levels l ON l.id = h.level_id
             ' . $where . ' ORDER BY h.id DESC', $params
        );
        $now = Support::now();
        foreach ($rows as &$row) {
            $row['expired'] = $row['expires_at'] !== '' && $row['expires_at'] < $now;
            $row['status_label'] = Labels::of($row['status']);
            if (!$isAdmin) {
                // 纪律/内部处理理由与数据库会员编号不是持证页所需的公开资料。
                unset($row['member_id'], $row['status_reason']);
            }
        }
        return $this->ok($rows);
    }

    public function grant(): Response
    {
        $this->app->requireAdmin();
        $data = $this->app->request->body;
        $member = $this->find('members', Support::int($data['memberId'] ?? 0), '持证人不存在。');
        if (!in_array($member['status'], ['Active'], true)) throw new DomainException('只能向在册会员核发证书。');
        $cert = $this->find('certifications', Support::int($data['certificationId'] ?? 0), '认证项目不存在。');
        if ((int) $cert['is_active'] !== 1) throw new DomainException('认证项目已停用。');
        $rank = Support::int($data['levelRank'] ?? 0);
        $level = Db::one('SELECT * FROM certification_levels WHERE certification_id = ? AND rank = ?', [$cert['id'], $rank]);
        if (!$level) throw new DomainException('认证级别不存在。');
        if ($level['prerequisite_level'] !== '' && !$this->holdsLevel((int) $member['id'], (int) $cert['id'], (string) $level['prerequisite_level'])) {
            throw new DomainException('须先取得前置级别“' . $level['prerequisite_level'] . '”。');
        }
        if (Db::exists('certification_holders', "member_id = ? AND certification_id = ? AND level_id = ? AND status IN ('Valid','Suspended')", [$member['id'], $cert['id'], $level['id']])) {
            throw new DomainException('该会员已持有同等级有效证书。');
        }
        $no = Sequence::next('CERT-' . $cert['code'], (int) date('Y'));
        $issued = Support::now();
        $id = Db::insert('certification_holders', [
            'certification_id' => $cert['id'], 'level_id' => $level['id'], 'member_id' => $member['id'],
            'certificate_no' => $no, 'issued_at' => $issued,
            'expires_at' => Support::afterMonths((int) $level['valid_months']), 'status' => 'Valid',
            'status_reason' => '', 'revoked_at' => '', 'created_at' => $issued,
        ]);
        $this->app->notify((int) $member['id'], '证书已核发：' . $cert['name'], '证书编号 ' . $no, 'Certification', 'certification_holder', $id);
        $this->app->audit('核发证书', 'certification', $no);
        return $this->ok(['id' => $id, 'certificateNo' => $no], 201);
    }

    public function renew(string $id): Response
    {
        $this->app->requireAdmin();
        $holder = $this->find('certification_holders', (int) $id, '证书记录不存在。');
        if (in_array($holder['status'], ['Revoked', 'Suspended'], true)) throw new DomainException('已撤销或暂停证书不能直接换发。');
        $level = $this->find('certification_levels', (int) $holder['level_id'], '认证级别不存在。');
        $base = $holder['expires_at'] !== '' && $holder['expires_at'] > Support::now() ? $holder['expires_at'] : Support::now();
        Db::update('certification_holders', [
            'expires_at' => (new \DateTimeImmutable($base, new \DateTimeZone('UTC')))->modify('+' . (int) $level['valid_months'] . ' months')->format(Support::DATE_FORMAT),
            'status' => 'Valid', 'status_reason' => '',
        ], 'id = ?', [$holder['id']]);
        $this->app->notify((int) $holder['member_id'], '证书已换发', '证书编号 ' . $holder['certificate_no'] . ' 已完成换发。', 'Certification', 'certification_holder', (int) $holder['id']);
        $this->app->audit('换发证书', 'certification', $holder['certificate_no']);
        return $this->ok(['ok' => true]);
    }

    public function suspend(string $id): Response
    {
        $this->app->requireAdmin();
        $holder = $this->find('certification_holders', (int) $id, '证书记录不存在。');
        if ($holder['status'] !== 'Valid') throw new DomainException('只有有效证书可以暂停。');
        if ($holder['expires_at'] !== '' && $holder['expires_at'] <= Support::now()) {
            throw new DomainException('证书已过期，应办理换发而非暂停。');
        }
        $reason = Support::str($this->app->request->input('reason'));
        if ($reason === '') throw new DomainException('请填写暂停理由。');
        Db::update('certification_holders', ['status' => 'Suspended', 'status_reason' => $reason], 'id = ?', [$holder['id']]);
        $this->app->notify((int) $holder['member_id'], '证书已暂停', '证书编号 ' . $holder['certificate_no'] . ' 已暂停：' . $reason, 'Certification', 'certification_holder', (int) $holder['id']);
        $this->app->audit('暂停证书', 'certification', $holder['certificate_no'] . ' ' . $reason);
        return $this->ok(['ok' => true]);
    }

    public function resume(string $id): Response
    {
        $this->app->requireAdmin();
        $holder = $this->find('certification_holders', (int) $id, '证书记录不存在。');
        if ($holder['status'] !== 'Suspended') throw new DomainException('只有暂停证书可以恢复。');
        if ($holder['expires_at'] < Support::now()) throw new DomainException('证书已过期，请先换发。');
        Db::update('certification_holders', ['status' => 'Valid', 'status_reason' => ''], 'id = ?', [$holder['id']]);
        $this->app->notify((int) $holder['member_id'], '证书已恢复', '证书编号 ' . $holder['certificate_no'] . ' 已恢复有效。', 'Certification', 'certification_holder', (int) $holder['id']);
        $this->app->audit('恢复证书', 'certification', $holder['certificate_no']);
        return $this->ok(['ok' => true]);
    }

    public function revoke(string $id): Response
    {
        $this->app->requireAdmin();
        $holder = $this->find('certification_holders', (int) $id, '证书记录不存在。');
        if ($holder['status'] === 'Revoked') throw new DomainException('证书已撤销。');
        $reason = Support::str($this->app->request->input('reason'));
        if ($reason === '') throw new DomainException('请填写撤销理由。');
        Db::update('certification_holders', ['status' => 'Revoked', 'status_reason' => $reason, 'revoked_at' => Support::now()], 'id = ?', [$holder['id']]);
        $this->app->notify((int) $holder['member_id'], '证书已撤销', '证书编号 ' . $holder['certificate_no'] . ' 已撤销：' . $reason, 'Certification', 'certification_holder', (int) $holder['id']);
        $this->app->audit('撤销证书', 'certification', $holder['certificate_no'] . ' ' . $reason);
        return $this->ok(['ok' => true]);
    }

    /** 对外验真入口。证书编号属于可公开核验信息，不返回会员账号等敏感字段。 */
    public function verify(string $no): Response
    {
        $holder = Db::one(
            'SELECT h.*, c.name AS certification, l.name AS level, m.display_name AS holder_name
             FROM certification_holders h JOIN certifications c ON c.id = h.certification_id
             LEFT JOIN certification_levels l ON l.id = h.level_id JOIN members m ON m.id = h.member_id
             WHERE h.certificate_no = ?',
            [trim($no)]
        );
        if (!$holder) return $this->ok(['valid' => false, 'reason' => '未找到该证书编号。']);
        $now = Support::now();
        $expired = $holder['expires_at'] !== '' && $holder['expires_at'] < $now;
        $valid = $holder['status'] === 'Valid' && !$expired;
        $reason = $holder['status'] === 'Revoked' ? '证书已撤销' : ($holder['status'] === 'Suspended' ? '证书已暂停' : ($expired ? '证书已过期' : '在有效期内'));
        return $this->ok([
            'valid' => $valid, 'reason' => $reason, 'certification' => $holder['certification'],
            'level' => $holder['level'],
        ]);
    }

    private function holdsLevel(int $memberId, int $certId, string $levelName): bool
    {
        $holder = Db::one(
            "SELECT h.* FROM certification_holders h JOIN certification_levels l ON l.id = h.level_id
             WHERE h.member_id = ? AND h.certification_id = ? AND l.name = ? AND h.status = 'Valid' AND h.expires_at > ?
             ORDER BY h.id DESC LIMIT 1",
            [$memberId, $certId, $levelName, Support::now()]
        );
        return (bool) $holder;
    }
}
