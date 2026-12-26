<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 系统设置。只允许修改预置键，按业务语义校验范围；`installed_at` 等安装标记只读。
 * 每次修改都写审计，便于追溯“谁在什么时候改了运行参数”。
 */
final class SettingsController extends Controller
{
    private const RULES = [
        'vote.default_hours' => [1, 720],
        'vote.removal_hours' => [1, 720],
        'ticket.timeout_days' => [1, 90],
        'log.retention_months' => [1, 120],
        'book.sla_workdays' => [1, 3650],
        'exam.retake_gap_days' => [1, 365],
        'registration.enabled' => ['true', 'false'],
    ];

    private const READONLY = ['installed_at'];

    public function index(): Response
    {
        $this->app->requireAdmin();
        // 流水号计数器（seq:）属于系统内部状态，不在设置页展示，也不允许通过设置接口改动。
        return $this->ok(Db::all("SELECT * FROM settings WHERE key NOT LIKE 'seq:%' ORDER BY key"));
    }

    public function update(string $key): Response
    {
        $this->app->requireAdmin();
        $key = urldecode($key);
        if (str_starts_with($key, 'seq:')) throw new DomainException('流水号由系统维护，不得手工改动。');
        if (in_array($key, self::READONLY, true)) throw new DomainException('该设置为安装标记，不可修改。');
        if ($key === '' || strlen($key) > 64 || !preg_match('/^[a-z0-9][a-z0-9_.-]*$/', $key)) {
            throw new DomainException('设置键只能由小写字母、数字、点、下划线与连字符组成。');
        }
        $setting = Db::one('SELECT * FROM settings WHERE key = ?', [$key]);
        if (!$setting) throw new DomainException('该设置项不存在。');
        $value = Support::str($this->app->request->input('value', ''));
        if (mb_strlen($value) > 500) throw new DomainException('设置值过长。');
        if (isset(self::RULES[$key])) {
            $rule = self::RULES[$key];
            if (isset($rule[0]) && is_int($rule[0])) {
                if (!preg_match('/^-?\d+$/', $value)) throw new DomainException('该设置项必须是整数。');
                $number = (int) $value;
                if ($number < $rule[0] || $number > $rule[1]) throw new DomainException("该设置项应在 {$rule[0]} 到 {$rule[1]} 之间。");
                $value = (string) $number;
            } elseif (!in_array($value, $rule, true)) {
                throw new DomainException('该设置项只能取 ' . implode(' / ', $rule) . '。');
            }
        }
        Db::update('settings', ['value' => $value, 'updated_at' => Support::now()], 'key = ?', [$key]);
        $this->app->audit('修改系统设置', 'settings', $key . '：' . $setting['value'] . ' → ' . $value);
        return $this->ok(['ok' => true]);
    }
}
