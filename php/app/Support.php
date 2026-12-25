<?php
declare(strict_types=1);

namespace Shuheng;

/**
 * 业务规则异常：对外表现为 400，消息直接面向用户。
 */
class DomainException extends \RuntimeException {}
class NotFoundException extends \RuntimeException {}
class ForbiddenException extends \RuntimeException {}
class UnauthorizedException extends \RuntimeException {}

/** 请求触发限流时抛出；retryAfter 为建议重试的秒数，写入 Retry-After 响应头。 */
class RateLimitException extends \RuntimeException
{
    public function __construct(string $message, public readonly int $retryAfter = 60)
    {
        parent::__construct($message);
    }
}

/**
 * 通用工具。PHP 版不依赖框架，所有控制器共享这里的日期、JSON、命名转换、
 * TOTP、金额大写、文件与口令工具。
 */
final class Support
{
    public const DATE_FORMAT = 'Y-m-d\TH:i:s.v\Z';
    /** 单文件上传上限：与 ASP.NET 版 FileStorage.MaxBytes 保持一致。 */
    public const MAX_UPLOAD_BYTES = 52428800;
    /** 附件扩展名白名单：与 ASP.NET 版 FileStorage.AllowedExtensions 保持一致。 */
    public const UPLOAD_EXTENSIONS = [
        'pdf', 'doc', 'docx', 'xls', 'xlsx', 'ppt', 'pptx', 'txt', 'md',
        'png', 'jpg', 'jpeg', 'gif', 'webp', 'svg', 'zip', '7z', 'tex',
        'csv', 'json', 'html', 'htm',
    ];

    public static function isAllowedUploadExtension(string $fileName): bool
    {
        return in_array(strtolower(pathinfo($fileName, PATHINFO_EXTENSION)), self::UPLOAD_EXTENSIONS, true);
    }

    public static function now(): string
    {
        return (new \DateTimeImmutable('now', new \DateTimeZone('UTC')))->format(self::DATE_FORMAT);
    }

    public static function afterDays(int $days): string
    {
        return (new \DateTimeImmutable("+{$days} days", new \DateTimeZone('UTC')))->format(self::DATE_FORMAT);
    }

    /** 用于登录失败计数等短周期窗口，避免把分钟误写成天数。 */
    public static function afterMinutes(int $minutes): string
    {
        return (new \DateTimeImmutable("+{$minutes} minutes", new \DateTimeZone('UTC')))->format(self::DATE_FORMAT);
    }

    public static function afterMonths(int $months): string
    {
        // 允许负数，避免调用方写 "-18 months" 被字符串拼接成 "+-18 months" 后反而前进。
        $sign = $months >= 0 ? '+' : '-';
        $abs = abs($months);
        return (new \DateTimeImmutable("{$sign}{$abs} months", new \DateTimeZone('UTC')))->format(self::DATE_FORMAT);
    }

    /** 往前推算月份，用于种子数据与“入会满 N 个月”类校验的构造。 */
    public static function beforeMonths(int $months): string
    {
        return (new \DateTimeImmutable("-{$months} months", new \DateTimeZone('UTC')))->format(self::DATE_FORMAT);
    }

    public static function dateOnly(?string $value = null): string
    {
        $ts = $value ? strtotime($value) : time();
        return gmdate('Y-m-d', $ts ?: time());
    }

    public static function localDate(?string $value): string
    {
        if (!$value) return '';
        $ts = strtotime($value);
        return $ts ? date('Y-m-d H:i', $ts) : '';
    }

    public static function camelize(mixed $value): mixed
    {
        if (is_array($value)) {
            $out = [];
            foreach ($value as $k => $v) {
                $key = is_string($k) ? self::camelKey($k) : $k;
                $out[$key] = self::camelize($v);
            }
            return $out;
        }
        return $value;
    }

    public static function camelKey(string $key): string
    {
        if (!str_contains($key, '_')) return $key;
        return lcfirst(str_replace(' ', '', ucwords(str_replace('_', ' ', $key))));
    }

    public static function snakeKey(string $key): string
    {
        return strtolower(preg_replace('/(?<!^)[A-Z]/', '_$0', $key));
    }

    /** 把数据库行里的 JSON 文本转成对象，便于前端直接渲染。 */
    public static function decodeJson(?string $value, mixed $fallback = []): mixed
    {
        if ($value === null || trim($value) === '') return $fallback;
        $decoded = json_decode($value, true);
        return json_last_error() === JSON_ERROR_NONE ? $decoded : $fallback;
    }

    public static function encodeJson(mixed $value): string
    {
        return json_encode($value, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES) ?: '[]';
    }

    public static function bool(mixed $value): bool
    {
        if (is_bool($value)) return $value;
        if (is_int($value)) return $value !== 0;
        return in_array(strtolower((string) $value), ['1', 'true', 'yes', 'on'], true);
    }

    public static function str(mixed $value, string $default = ''): string
    {
        return is_string($value) ? trim($value) : ($value === null ? $default : trim((string) $value));
    }

    public static function int(mixed $value, int $default = 0): int
    {
        return is_numeric($value) ? (int) $value : $default;
    }

    public static function float(mixed $value, float $default = 0.0): float
    {
        return is_numeric($value) ? (float) $value : $default;
    }

    public static function randomToken(int $bytes = 24): string
    {
        return bin2hex(random_bytes($bytes));
    }

    public static function code(string $prefix, int $year, int $serial): string
    {
        return sprintf('%s-%d-%04d', strtoupper($prefix), $year, $serial);
    }

    public static function page(int $page, int $pageSize): array
    {
        $page = max(1, $page);
        $pageSize = max(1, min(200, $pageSize));
        return [$page, $pageSize, ($page - 1) * $pageSize];
    }

    public static function paged(array $items, int $total, int $page, int $pageSize): array
    {
        [$page, $pageSize] = self::page($page, $pageSize);
        return [
            'items' => $items,
            'total' => $total,
            'page' => $page,
            'pageSize' => $pageSize,
            'pages' => $pageSize > 0 ? (int) ceil($total / $pageSize) : 0,
        ];
    }

    public static function csvCell(mixed $value): string
    {
        $text = (string) ($value ?? '');
        if ($text !== '' && str_contains('=+-@', $text[0])) $text = "'" . $text;
        return '"' . str_replace('"', '""', $text) . '"';
    }

    /** 按工作日顺延；周六周日不计，法定节假日由系统设置扩展。 */
    public static function addWorkdays(string $from, int $days): string
    {
        $date = new \DateTimeImmutable($from, new \DateTimeZone('UTC'));
        $added = 0;
        while ($added < $days) {
            $date = $date->modify('+1 day');
            if ((int) $date->format('N') <= 5) $added++;
        }
        return $date->format(self::DATE_FORMAT);
    }

    public static function hashPassword(string $password): string
    {
        $algo = defined('PASSWORD_ARGON2ID') ? PASSWORD_ARGON2ID : PASSWORD_DEFAULT;
        return password_hash($password, $algo);
    }

    public static function verifyPassword(string $password, string $hash): bool
    {
        return $hash !== '' && password_verify($password, $hash);
    }

    // ---- RFC 6238 TOTP ----
    public static function totpSecret(int $bytes = 20): string
    {
        return self::base32Encode(random_bytes($bytes));
    }

    public static function totpCode(string $secret, ?int $timestamp = null): string
    {
        $timestamp ??= time();
        $slice = intdiv($timestamp, 30);
        $key = self::base32Decode($secret);
        $binary = pack('N*', 0) . pack('N*', $slice);
        $hash = hash_hmac('sha1', $binary, $key, true);
        $offset = ord(substr($hash, -1)) & 0x0f;
        $value = ((ord($hash[$offset]) & 0x7f) << 24)
            | ((ord($hash[$offset + 1]) & 0xff) << 16)
            | ((ord($hash[$offset + 2]) & 0xff) << 8)
            | (ord($hash[$offset + 3]) & 0xff);
        return str_pad((string) ($value % 1000000), 6, '0', STR_PAD_LEFT);
    }

    public static function totpVerify(string $secret, string $code): bool
    {
        $code = preg_replace('/\D/', '', $code) ?? '';
        if (strlen($code) !== 6 || $secret === '') return false;
        $now = time();
        for ($i = -1; $i <= 1; $i++) {
            if (hash_equals(self::totpCode($secret, $now + $i * 30), $code)) return true;
        }
        return false;
    }

    public static function totpUri(string $issuer, string $account, string $secret): string
    {
        return sprintf(
            'otpauth://totp/%s:%s?secret=%s&issuer=%s&digits=6&period=30',
            rawurlencode($issuer),
            rawurlencode($account),
            $secret,
            rawurlencode($issuer)
        );
    }

    public static function base32Encode(string $data): string
    {
        $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
        $binary = '';
        foreach (str_split($data) as $char) $binary .= str_pad(decbin(ord($char)), 8, '0', STR_PAD_LEFT);
        $result = '';
        foreach (str_split($binary, 5) as $chunk) $result .= $alphabet[bindec(str_pad($chunk, 5, '0', STR_PAD_RIGHT))];
        return $result;
    }

    public static function base32Decode(string $data): string
    {
        $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
        $data = strtoupper(rtrim($data, '='));
        $binary = '';
        foreach (str_split($data) as $char) {
            $pos = strpos($alphabet, $char);
            if ($pos === false) continue;
            $binary .= str_pad(decbin($pos), 5, '0', STR_PAD_LEFT);
        }
        $result = '';
        foreach (str_split($binary, 8) as $chunk) {
            if (strlen($chunk) === 8) $result .= chr(bindec($chunk));
        }
        return $result;
    }

    /** 人民币大写，资金申请表要求与数字并列。 */
    public static function moneyWords(float|int|string $amount): string
    {
        $value = round((float) $amount, 2);
        if ($value < 0) return '负' . self::moneyWords(-$value);
        if ($value == 0.0) return '零元整';
        $digits = ['零', '壹', '贰', '叁', '肆', '伍', '陆', '柒', '捌', '玖'];
        $units = ['', '拾', '佰', '仟'];
        $yuan = (int) floor($value);
        $cents = (int) round(($value - $yuan) * 100);

        $convertFour = function (int $section) use ($digits, $units): string {
            $out = '';
            $zero = false;
            for ($i = 3; $i >= 0; $i--) {
                $digit = intdiv($section, (int) (10 ** $i)) % 10;
                if ($digit === 0) {
                    if ($out !== '') $zero = true;
                    continue;
                }
                if ($zero) {
                    $out .= '零';
                    $zero = false;
                }
                $out .= $digits[$digit] . $units[$i];
            }
            return $out;
        };

        $sectionText = function (int $number) use ($convertFour): string {
            $yi = intdiv($number, 100000000);
            $wan = intdiv($number, 10000) % 10000;
            $ge = $number % 10000;
            $out = '';
            if ($yi > 0) $out .= $convertFour($yi) . '亿';
            if ($wan > 0) {
                if ($out !== '' && $wan < 1000) $out .= '零';
                $out .= $convertFour($wan) . '万';
            } elseif ($out !== '' && $ge > 0) {
                $out .= '零';
            }
            if ($ge > 0) {
                if ($out !== '' && $ge < 1000 && $wan > 0) $out .= '零';
                $out .= $convertFour($ge);
            }
            return $out;
        };

        $text = '';
        if ($yuan > 0) $text .= $sectionText($yuan) . '元';
        if ($cents === 0) {
            $text .= '整';
        } else {
            $jiao = intdiv($cents, 10);
            $fen = $cents % 10;
            if ($jiao > 0) $text .= $digits[$jiao] . '角';
            elseif ($yuan > 0) $text .= '零';
            if ($fen > 0) $text .= $digits[$fen] . '分';
        }
        return $text;
    }

    public static function clientIp(): string
    {
        return $_SERVER['REMOTE_ADDR'] ?? '127.0.0.1';
    }

    public static function userAgent(): string
    {
        return substr($_SERVER['HTTP_USER_AGENT'] ?? '', 0, 500);
    }

    public static function safeFileName(string $name): string
    {
        $name = basename(str_replace('\\', '/', $name));
        return preg_replace('/[^\p{L}\p{N}._\- ]/u', '_', $name) ?: 'file';
    }

    public static function detectMime(string $path): string
    {
        if (function_exists('mime_content_type')) {
            $mime = mime_content_type($path);
            if ($mime) return $mime;
        }
        return 'application/octet-stream';
    }
}
