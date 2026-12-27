<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\{Auth, Db, DomainException, ForbiddenException, Response, Support, Wallet};

/** 纲要 371、375、778—786 条。与事项共用权限、事务、通知和审计，不提供独立调账入口。 */
trait MatterFees
{
    private const TERMS = '对象：在册会员。经济困难可于缴费前申请减免；未履行、未按约履行或因俱乐部取消，按未履行部分于五个工作日内原路退费。可在事项详情申请收费复核（三日内答复），不服可依申诉与再审程序申诉。';

    private function publish(int $id, int $actor, bool $wasPaidType, array $data): void
    {
        $type = $this->find('matter_types', $id, '事项类型不存在。');
        $amount = Wallet::toCents($type['fee_amount'], true);
        if (!$amount && !$wasPaidType) return;
        if (!Auth::isBureau($actor)) throw new ForbiddenException('收费标准须由中央工作局制定、调整并公示。');
        $last = Db::one('SELECT * FROM fee_notices WHERE type_id=? ORDER BY id DESC LIMIT 1', [$id]);
        $kind = $amount ? ($data['feeKind'] ?? $last['kind'] ?? null) : 'Free';
        if ($amount && !in_array($kind, ['Membership','Service','Publication','Copy'], true)) {
            throw new DomainException('请选择合法的会员收费种类，不得向会员收取认证考试费。');
        }
        if ($kind === 'Service' && $amount > 500 && $type['approval_mode'] === 'Auto') {
            throw new DomainException('超过五元的服务费须由经办人核验服务金额，不得受理即办。');
        }
        if ($last && $kind === $last['kind'] && $amount === $last['amount_cents'] &&
            $type['name'] === $last['project'] && $type['fee_note'] === $last['basis']) return;
        $now = Support::now();
        $first = !$last && !$wasPaidType;
        $service = $kind === 'Service' || ($last['kind'] ?? null) === 'Service';
        if (!$first && $amount && $service && Db::count('fee_notices',
            'type_id=? AND published_at>=? AND effective_at>published_at', [$id, substr($now, 0, 4) . '-01-01']) >= 2) {
            throw new DomainException('服务费标准每年最多调整两次。');
        }
        Db::insert('fee_notices', ['type_id' => $id, 'publisher_id' => $actor, 'kind' => $kind, 'project' => $type['name'],
            'basis' => $type['fee_note'], 'terms' => self::TERMS, 'amount_cents' => $amount, 'published_at' => $now,
            'effective_at' => $first || !$amount ? $now : Support::afterDays($service ? 15 : 7)]);
    }

    private function publishedBasis(array $type, string $formData): string
    {
        $n = Db::one('SELECT * FROM fee_notices WHERE type_id=? ORDER BY id DESC LIMIT 1', [$type['id']]);
        if (!$n || $n['id'] !== ($this->app->request->body['noticeId'] ?? null) || $n['project'] !== $type['name'] ||
            $n['basis'] !== $type['fee_note'] || $n['amount_cents'] !== Wallet::toCents($type['fee_amount']) || $n['effective_at'] > Support::now()) {
            throw new DomainException('收费标准未公示、尚未生效或已变更，请刷新后核对。');
        }
        if ($n['kind'] === 'Service') {
            $service = Support::decodeJson($formData, [])['serviceAmount'] ?? null;
            if ((!is_int($service) && !is_float($service)) || $service < 0 || round($service, 2) != $service) {
                throw new DomainException('须填写服务事项金额，最多两位小数。');
            }
            $cap = match (true) { $service < 100 => 5, $service < 500 => 10, $service < 2000 => 20, default => 50 };
            if ($n['amount_cents'] > $cap * 100) throw new DomainException("本档服务费不得超过 {$cap} 元。");
        }
        return $n['basis'] . '（公示 #' . $n['id'] . '）' . $n['terms'];
    }

    /** 在抢占收款写锁后计算，按原票年度冲回，不能用跨年退款扩充下一年度上限。 */
    private function checkYear(int $applicant, int $amount, string $now): void
    {
        $used = (int) Db::val("SELECT SUM(c.amount_cents - COALESCE((SELECT SUM(f.amount_cents) FROM fee_cases f
            WHERE f.matter_id=m.id AND f.status='Approved' AND f.kind='Refund'), 0))
            FROM matters m JOIN matter_charges c ON m.id=c.matter_id WHERE m.applicant_id=? AND substr(c.paid_at,1,4)=?",
            [$applicant, substr($now, 0, 4)]);
        if ($amount > 5000 || $used + $amount > 10000) throw new DomainException('会员单项费用不得超过 50 元，每年累计不得超过 100 元，请联系工作局核减。');
    }

    private function feeLock(int $id): array
    {
        // SQLite 的延迟事务用第一次写入排队，必须在读取待审记录、退费总额前执行。
        Db::run('UPDATE matters SET current_step=current_step WHERE id=?', [$id]);
        return $this->find('matters', $id, '事项不存在。');
    }

    private function outstanding(int $id, array $charge): int
    {
        return $charge['amount_cents'] - (int) Db::val("SELECT SUM(amount_cents) FROM fee_cases
            WHERE matter_id=? AND kind='Refund' AND status='Approved'", [$id]);
    }

    private function ensureNoPending(int $id): void
    {
        if (Db::exists('fee_cases', "matter_id=? AND status='Pending'", [$id])) throw new DomainException('请先处理收费申请。');
    }

    public function openFeeCase(string $id): Response
    {
        $actor = $this->app->requireMember();
        $this->assertActive($actor);
        $body = $this->app->request->body;
        return Db::transaction(function () use ($actor, $body, $id) {
            $m = $this->feeLock((int) $id);
            if ($actor['id'] !== $m['applicant_id']) throw new ForbiddenException('仅申请人可提交收费申请。');
            $this->ensureNoPending($m['id']);
            $charge = Db::one('SELECT * FROM matter_charges WHERE matter_id=?', [$m['id']]);
            if (!$charge || !in_array($m['status'], ['Approved','Completed','Archived'], true)) throw new DomainException('本事项暂无可复核的收费记录。');
            $kind = $body['kind'] ?? '';
            $amount = $body['amountCents'] ?? 0;
            $reason = is_string($body['reason'] ?? null) ? trim($body['reason']) : '';
            if ($reason === '' || mb_strlen($reason)>500) throw new DomainException('请填写申请理由（1—500 字）。');
            if (!in_array($kind, ['Review','Relief','Refund'], true) || !is_int($amount) || ($kind === 'Review' ? $amount !== 0 : $amount <= 0) ||
                ($kind === 'Relief' && ($m['status'] !== 'Approved' || $m['fee_status'] !== 'Unpaid')) ||
                ($kind === 'Refund' && ($m['fee_status'] !== 'Paid' || !$charge['receipt_no']))) throw new DomainException('申请类别、金额或缴费状态不符。');
            if ($amount > $this->outstanding($m['id'], $charge)) throw new DomainException('申请金额超过剩余金额。');
            $now = Support::now();
            $case = Db::insert('fee_cases', ['matter_id' => $m['id'], 'applicant_id' => $actor['id'], 'kind' => $kind,
                'amount_cents' => $amount, 'reason' => $reason, 'created_at' => $now,
                'due_at' => $kind === 'Refund' ? Support::addWorkdays($now, 5) : Support::afterDays(3)]);
            $this->app->audit('matter.fee.open', 'matter', "{$m['code']} {$kind} {$amount} 分");
            $this->app->notifyOrgAdmins($m['org_unit_id'], '收费申请待处理', $m['code'].' 请核对收费申请及时限。', 'System', 'matter', $m['id']);
            return $this->ok($this->find('fee_cases', $case, '收费申请不存在。'));
        });
    }

    public function decideFeeCase(string $id, string $caseId): Response
    {
        $actor = $this->app->requireAdmin()['id'];
        $body = $this->app->request->body;
        $approve = $body['approve'] ?? null;
        $decision = is_string($body['decision'] ?? null) ? trim($body['decision']) : '';
        if (!is_bool($approve) || $decision === '' || mb_strlen($decision)>500) throw new DomainException('须明确同意或驳回并载明理由（1—500 字）。');
        return Db::transaction(function () use ($actor, $body, $id, $caseId, $approve, $decision) {
            $m = $this->feeLock((int) $id);
            if ($actor === $m['applicant_id'] || !$this->canManageOrFounder($actor, $m['org_unit_id'])) {
                throw new ForbiddenException('限收费机关有权人员办理，申请人须回避。');
            }
            $f = Db::one("SELECT * FROM fee_cases WHERE id=? AND matter_id=? AND applicant_id=? AND status='Pending'",
                [$caseId, $m['id'], $m['applicant_id']]);
            if (!$f) throw new DomainException('收费申请不存在或已处理。');
            if ($f['kind'] === 'Relief' && !Auth::isBureau($actor)) throw new ForbiddenException('减免由中央工作局决定。');
            $c = Db::one('SELECT * FROM matter_charges WHERE matter_id=?', [$m['id']]);
            $record = ['decision' => $decision, 'status' => $approve ? 'Approved' : 'Rejected',
                'decided_at' => Support::now(), 'decided_by_id' => $actor];
            $amount = $f['amount_cents'];
            if ($approve && $f['kind'] === 'Relief') {
                if (!$c || $m['status'] !== 'Approved' || $m['fee_status'] !== 'Unpaid' || $c['receipt_no'] !== null ||
                    $c['amount_cents'] !== Wallet::toCents($m['fee_amount']) || $amount > $c['amount_cents']) throw new DomainException('收费状态已改变。');
                $net = $c['amount_cents'] - $amount;
                Db::update('matters', ['fee_amount' => $net / 100, 'fee_status' => $net ? 'Unpaid' : 'Waived'], 'id=?', [$m['id']]);
                if ($net) Db::update('matter_charges', ['amount_cents' => $net], 'matter_id=?', [$m['id']]);
            }
            if ($approve && $f['kind'] === 'Refund') {
                if (!$c || $m['fee_status'] !== 'Paid' || !$c['paid_at'] || !$c['receipt_no'] || $c['receipt_no'] !== $m['receipt_no'] ||
                    $c['amount_cents'] !== Wallet::toCents($m['fee_amount']) || $amount <= 0 || $amount > $this->outstanding($m['id'], $c)) {
                    throw new DomainException('退费与原收款不符。');
                }
                if ($c['method'] === 'wallet') {
                    // 仅冲回同人同票、同一事项的原扣款；不能指定收款账号，也不另造可兑换的卡。
                    if (!Db::exists('wallet_entries', 'matter_id=? AND member_id=? AND receipt_no=? AND amount_cents=?',
                        [$m['id'], $m['applicant_id'], $c['receipt_no'], -$c['amount_cents']])) throw new DomainException('未找到匹配的原扣款流水。');
                    $balance = Db::val('UPDATE wallet_accounts SET balance_cents=balance_cents+?
                        WHERE member_id=? AND balance_cents<=? RETURNING balance_cents', [$amount, $m['applicant_id'], 1_000_000_000_000 - $amount]);
                    if ($balance === null) throw new DomainException('原钱包不存在或余额将超限。');
                    $record['balance_cents'] = $balance;
                    $record['voucher'] = 'RF-' . $f['id'];
                } else {
                    $voucher = is_string($body['voucher'] ?? null) ? trim($body['voucher']) : '';
                    if ($c['method'] !== 'manual' || $voucher === '' || mb_strlen($voucher)>56 || preg_match('/\p{Cc}/u', $voucher)) {
                        throw new DomainException('线下退费须核实并填写实际退款凭证号（最多 56 字）。');
                    }
                    $record['voucher'] = 'MAN-' . $voucher;
                    if (Db::exists('fee_cases', 'voucher=?', [$record['voucher']])) throw new DomainException('退费凭证已登记。');
                }
                if ($amount === $this->outstanding($m['id'], $c) && $m['status'] === 'Approved') {
                    Db::update('matters', ['status' => 'Cancelled'], 'id=?', [$m['id']]);
                }
            }
            if (Db::update('fee_cases', $record, "id=? AND status='Pending'", [$f['id']]) !== 1) throw new DomainException('收费申请已处理。');
            $summary = "{$m['code']} #{$f['id']} {$f['kind']} {$record['status']} {$amount} 分 " . ($record['voucher'] ?? '');
            $this->event($m['id'], 'feeDecision', $summary, $actor);
            $this->app->audit('matter.fee.decide', 'matter', $summary);
            $this->app->notify($m['applicant_id'], '收费申请已处理', $summary, 'System', 'matter', $m['id']);
            return $this->ok($record + $f);
        });
    }
}
