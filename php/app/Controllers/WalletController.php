<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\{Auth, Db, DomainException, ForbiddenException, RateLimitException, Response, Support, Wallet};

/** 卡密只随成功的发卡响应返回一次；本人钱包与管理台账使用不同的权限和字段白名单。 */
final class WalletController extends Controller
{
    private const UNAVAILABLE = '卡密无效、已使用、已作废或已过期。';

    private function activeId(bool $issuer = false): int
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $id = (int) $member['id'];
        if ($issuer && !Auth::canIssueCards($id)) throw new ForbiddenException('无充值卡管理权限。');
        return $id;
    }

    public function summary(): Response
    {
        $id = $this->activeId();
        return $this->ok([
            'balanceCents' => (int) Db::val('SELECT balance_cents FROM wallet_accounts WHERE member_id = ?', [$id]),
            'canIssue' => Auth::canIssueCards($id),
        ]);
    }

    public function entries(): Response
    {
        $id = $this->activeId();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        // 冲正分录在决定时生成，不改写原始流水。两类记录合并后再分页，负编号对应退费申请。
        $filter = "applicant_id=? AND kind='Refund' AND status='Approved' AND balance_cents IS NOT NULL";
        $rows = Db::all("SELECT id, amount_cents, balance_cents, card_id, matter_id, receipt_no, created_at
            FROM wallet_entries WHERE member_id = ? UNION ALL
            SELECT -id, amount_cents, balance_cents, NULL, matter_id, voucher, decided_at FROM fee_cases WHERE {$filter}
            ORDER BY created_at DESC, id DESC LIMIT ? OFFSET ?", [$id, $id, $size, $offset]);
        $total = Db::count('wallet_entries', 'member_id = ?', [$id]) + Db::count('fee_cases', $filter, [$id]);
        return $this->paged($rows, $total, $page, $size);
    }

    /**
     * 发卡台账：支持按批次号前缀与状态筛选，并同时返回全量状态汇总便于发卡人对账。
     * 返回字段严格白名单，绝不查询 card_hash 或任何可还原卡密的片段。
     */
    public function cards(): Response
    {
        $this->activeId(true);
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $batch = strtolower(trim((string) $this->app->request->query('batch', '')));
        if ($batch !== '' && !preg_match('/\A[0-9a-f]{4,32}\z/', $batch)) {
            throw new DomainException('批次号须为 4 至 32 位十六进制字符。');
        }
        $status = trim((string) $this->app->request->query('status', ''));
        if (!in_array($status, ['', 'Available', 'Redeemed', 'Voided', 'Expired'], true)) {
            throw new DomainException('卡密状态筛选无效。');
        }
        $now = Support::now();
        $where = ['1=1'];
        $params = [];
        if ($batch !== '') { $where[] = 'batch_id LIKE ?'; $params[] = $batch . '%'; }
        if ($status === 'Redeemed') $where[] = 'redeemed_at IS NOT NULL';
        elseif ($status === 'Voided') $where[] = 'redeemed_at IS NULL AND voided_at IS NOT NULL';
        elseif ($status === 'Expired') { $where[] = 'redeemed_at IS NULL AND voided_at IS NULL AND expires_at <= ?'; $params[] = $now; }
        elseif ($status === 'Available') { $where[] = 'redeemed_at IS NULL AND voided_at IS NULL AND expires_at > ?'; $params[] = $now; }
        $whereSql = implode(' AND ', $where);
        $rows = Db::all("SELECT id, batch_id, amount_cents, issued_by_id, created_at, expires_at,
                redeemed_by_id, redeemed_at, voided_by_id, voided_at,
                CASE WHEN redeemed_at IS NOT NULL THEN 'Redeemed' WHEN voided_at IS NOT NULL THEN 'Voided'
                     WHEN expires_at <= ? THEN 'Expired' ELSE 'Available' END AS status
            FROM wallet_cards WHERE {$whereSql} ORDER BY id DESC LIMIT ? OFFSET ?",
            [$now, ...$params, $size, $offset]);
        $total = Db::count('wallet_cards', $whereSql, $params);
        $summary = Db::one("SELECT
                COALESCE(SUM(CASE WHEN redeemed_at IS NULL AND voided_at IS NULL AND expires_at > ? THEN 1 ELSE 0 END), 0) AS available,
                COALESCE(SUM(CASE WHEN redeemed_at IS NOT NULL THEN 1 ELSE 0 END), 0) AS redeemed,
                COALESCE(SUM(CASE WHEN redeemed_at IS NULL AND voided_at IS NOT NULL THEN 1 ELSE 0 END), 0) AS voided,
                COALESCE(SUM(CASE WHEN redeemed_at IS NULL AND voided_at IS NULL AND expires_at <= ? THEN 1 ELSE 0 END), 0) AS expired
            FROM wallet_cards", [$now, $now]) ?: [];
        $counts = [
            'available' => (int) ($summary['available'] ?? 0),
            'redeemed' => (int) ($summary['redeemed'] ?? 0),
            'voided' => (int) ($summary['voided'] ?? 0),
            'expired' => (int) ($summary['expired'] ?? 0),
        ];
        $paged = Support::paged($rows, $total, $page, $size);
        $paged['counts'] = $counts;
        return $this->ok($paged);
    }

    public function issue(): Response
    {
        $issuer = $this->activeId(true);
        $body = $this->app->request->body;
        $amountCents = Wallet::toCents($body['amount'] ?? null);
        $count = $body['count'] ?? null;
        $days = $body['validDays'] ?? null;
        if (!is_int($count) || $count < 1 || $count > 100) throw new DomainException('每批可发 1 至 100 张卡。');
        if (!is_int($days) || $days < 1 || $days > 3650) throw new DomainException('有效期应为 1 至 3650 天。');
        $batchId = $body['requestId'] ?? Support::randomToken(16);
        if (!is_string($batchId) || !preg_match('/\A[0-9A-Fa-f]{32}\z/', $batchId)) throw new DomainException('批次号格式不正确。');
        $batchId = strtolower($batchId);
        $now = Support::now();
        $expiresAt = Support::afterDays($days);
        $cards = Db::transaction(function () use ($issuer, $amountCents, $count, $days, $batchId, $now, $expiresAt) {
            $cards = [];
            for ($i = 1; $i <= $count; ++$i) {
                $code = strtoupper(Support::randomToken(16));
                // 从序号 1 起整批写入。只处理批次重放，其他约束错误必须回滚，不能静默少发。
                $id = Db::val('INSERT INTO wallet_cards(batch_id, ordinal, card_hash, amount_cents, issued_by_id, created_at, expires_at)
                    VALUES (?,?,?,?,?,?,?) ON CONFLICT(batch_id, ordinal) DO NOTHING RETURNING id',
                    [$batchId, $i, hash('sha256', $code), $amountCents, $issuer, $now, $expiresAt]);
                if ($id === null) throw new DomainException('该批次已发行，卡密不可重取。请核对台账。');
                $cards[] = ['id' => (int) $id, 'code' => implode('-', str_split($code, 4))];
            }
            // 等待写锁期间可能撤职；在持锁状态下复核，整批卡与日志一同提交。
            $this->activeId(true);
            $this->app->audit('wallet.issue', 'wallet', "批次 {$batchId}，{$count} 张，每张 {$amountCents} 分，有效期 {$days} 天");
            return $cards;
        });
        return $this->ok(compact('batchId', 'amountCents', 'expiresAt', 'cards'));
    }

    public function voidCard(string $id): Response
    {
        $issuer = $this->activeId(true);
        if (!ctype_digit($id)) throw new DomainException('卡号格式不正确。');
        Db::transaction(function () use ($id, $issuer) {
            $now = Support::now();
            $changed = Db::update('wallet_cards', ['voided_by_id' => $issuer, 'voided_at' => $now],
                'id = ? AND redeemed_at IS NULL AND voided_at IS NULL AND expires_at > ?', [$id, $now]);
            if ($changed !== 1) throw new DomainException('仅可作废尚未兑换、未过期的卡。');
            $this->activeId(true);
            $this->app->audit('wallet.void', 'wallet', "作废卡号 {$id}");
        });
        return $this->ok();
    }

    public function redeem(): Response
    {
        $id = $this->activeId();
        $this->throttleRedeem($id);
        // 禁止从 URL 读取卡密，避免把可兑换凭证留在代理或服务器访问日志中。
        $code = $this->app->request->body['code'] ?? null;
        if (!is_string($code) || strlen($code) > 80) throw new DomainException(self::UNAVAILABLE);
        $code = strtoupper(str_replace('-', '', trim($code)));
        if (!preg_match('/\A[A-F0-9]{32}\z/', $code)) throw new DomainException(self::UNAVAILABLE);
        $hash = hash('sha256', $code);
        $result = Db::transaction(function () use ($id, $hash) {
            $now = Support::now();
            // 与作废争用同一行。只有抢占成功的请求才能记账，余额溢出、流水或审计失败都恢复原卡状态。
            $card = Db::one("UPDATE wallet_cards SET redeemed_by_id = ?, redeemed_at = ?
                WHERE card_hash = ? AND redeemed_at IS NULL AND voided_at IS NULL AND expires_at > ?
                  AND EXISTS (SELECT 1 FROM members WHERE id = ? AND status = 'Active')
                RETURNING id, amount_cents", [$id, $now, $hash, $now, $id]);
            if (!$card) throw new DomainException(self::UNAVAILABLE);
            $amountCents = (int) $card['amount_cents'];
            $balanceCents = Wallet::post($id, $amountCents, $now, cardId: (int) $card['id']);
            $this->app->audit('wallet.redeem', 'wallet', "卡号 {$card['id']}，入账 {$amountCents} 分");
            return compact('amountCents', 'balanceCents');
        });
        return $this->ok($result);
    }

    /**
     * 与 ASP.NET 的 wallet-redeem 策略对齐：同一登录会员每分钟最多 20 次兑换尝试。
     * 无论卡密格式是否正确都先计数，避免通过大量猜测探测有效卡密；
     * 计数独立提交，不能随兑换失败回滚；固定窗口由数据库在同一语句内原子重置。
     */
    private function throttleRedeem(int $memberId): void
    {
        $now = time();
        $row = Db::one('INSERT INTO wallet_redeem_limits(member_id, attempts, reset_at) VALUES (?, 1, ?)
            ON CONFLICT(member_id) DO UPDATE SET
              attempts = CASE WHEN reset_at <= ? THEN 1 ELSE MIN(attempts + 1, 21) END,
              reset_at = CASE WHEN reset_at <= ? THEN excluded.reset_at ELSE reset_at END
            RETURNING attempts, reset_at', [$memberId, $now + 60, $now, $now]);
        if ($row['attempts'] > 20) throw new RateLimitException('卡密兑换尝试过于频繁，请稍后再试。', max(1, $row['reset_at'] - $now));
    }
}
