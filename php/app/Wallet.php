<?php
declare(strict_types=1);

namespace Shuheng;

/** 只处理充值卡入账与事项扣款，调用方须在同一事务内更新业务状态和写审计。 */
final class Wallet
{
    private const MAX_BALANCE = 1_000_000_000_000;

    public static function toCents(mixed $amount, bool $allowZero = false): int
    {
        // 旧事项的 fee_amount 是 REAL。先转回十进制字面值再拆分，避免 0.29 * 100 截断成 28。
        $text = is_float($amount) ? json_encode($amount) : (is_int($amount) || is_string($amount) ? (string) $amount : null);
        if (is_string($text) && preg_match('/\A([0-9]{1,7})(?:\.([0-9]{1,2}))?\z/', $text, $parts)) {
            $cents = (int) $parts[1] * 100 + (int) str_pad($parts[2] ?? '', 2, '0');
            if ($cents <= 100_000_000 && ($cents > 0 || $allowZero)) return $cents;
        }
        throw new DomainException('金额须为' . ($allowZero ? ' 0 至' : ' 0.01 至') . ' 1,000,000 元，最多两位小数。');
    }

    public static function post(int $memberId, int $delta, string $now, ?int $cardId = null,
                                ?int $matterId = null, ?string $receiptNo = null): int
    {
        if (!Db::pdo()->inTransaction()) throw new \LogicException('钱包记账必须使用事务。');
        if ($delta > 0) {
            Db::run('INSERT INTO wallet_accounts(member_id, balance_cents) VALUES (?,0) ON CONFLICT(member_id) DO NOTHING', [$memberId]);
        }
        // 以单条条件更新处理并发加减；余额约束和流水唯一键是第二道防线。
        $balance = Db::val('UPDATE wallet_accounts SET balance_cents = balance_cents + ?
            WHERE member_id = ? AND balance_cents BETWEEN ? AND ? RETURNING balance_cents',
            [$delta, $memberId, -$delta, self::MAX_BALANCE - $delta]);
        if ($balance === null) throw new DomainException($delta < 0 ? '余额不足，请先兑换充值卡。' : '充值后余额将超过上限。');
        Db::insert('wallet_entries', [
            'member_id' => $memberId, 'amount_cents' => $delta, 'balance_cents' => $balance,
            'card_id' => $cardId, 'matter_id' => $matterId, 'receipt_no' => $receiptNo, 'created_at' => $now,
        ]);
        return (int) $balance;
    }
}
