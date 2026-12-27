<?php
declare(strict_types=1);

/**
 * 枢衡 PHP 版启动文件。无 Composer、无框架依赖，PHP 8.2+ 即可运行。
 */
define('SHUHENG_ROOT', dirname(__DIR__));
/**
 * 环境必须显式落在受支持的模式内。未设置时按生产模式处理，宁可在缺配置时
 * 明确失败，也不能悄悄使用开发凭据或把生成的密钥当成生产密钥。
 */
$runtimeEnv = strtolower(trim((string) (getenv('SHUHENG_ENV') ?: 'production')));
if (!in_array($runtimeEnv, ['production', 'development'], true)) {
    throw new RuntimeException('SHUHENG_ENV 只能是 production 或 development。');
}
define('SHUHENG_ENV', $runtimeEnv);

$storageEnv = getenv('SHUHENG_STORAGE');
define('SHUHENG_STORAGE', is_string($storageEnv) && trim($storageEnv) !== ''
    ? $storageEnv : SHUHENG_ROOT . '/storage');
define('SHUHENG_UPLOAD', SHUHENG_STORAGE . '/uploads');
define('SHUHENG_PRODUCT', '枢衡');
define('SHUHENG_VERSION', '1.2.0');

$seedDemo = (string) (getenv('SHUHENG_SEED_DEMO') ?: '') === '1';
if ($seedDemo && SHUHENG_ENV !== 'development') {
    throw new RuntimeException('SHUHENG_SEED_DEMO=1 仅允许在 SHUHENG_ENV=development 时使用。');
}
define('SHUHENG_SEED_DEMO', $seedDemo);

date_default_timezone_set('Asia/Shanghai');
mb_internal_encoding('UTF-8');
error_reporting(E_ALL);
ini_set('display_errors', '0');
ini_set('log_errors', '1');
ini_set('error_log', SHUHENG_STORAGE . '/logs/php-error.log');

/**
 * 主密钥：生产优先使用显式 SHUHENG_KEY；若旧部署曾把密钥保存在 storage/app.key，
 * 在环境变量缺失时继续读取该文件，避免已有私钥不可解密。只有显式开发环境才允许
 * 生成 app.key；生产缺少两者必须失败，不能隐式创建生产密钥。
 */
foreach ([SHUHENG_STORAGE, SHUHENG_UPLOAD, SHUHENG_STORAGE . '/logs'] as $dir) {
    if (!is_dir($dir) && !@mkdir($dir, 0775, true) && !is_dir($dir)) {
        throw new RuntimeException("无法创建运行目录：{$dir}");
    }
}

$decodeKey = static function (string $value): ?string {
    $decoded = base64_decode(trim($value), true);
    return is_string($decoded) && strlen($decoded) === 32 ? $decoded : null;
};
$keyFile = SHUHENG_STORAGE . '/app.key';
$configuredKey = trim((string) (getenv('SHUHENG_KEY') ?: ''));
$fileKey = null;
if (is_file($keyFile)) {
    $fileKey = $decodeKey((string) @file_get_contents($keyFile));
    // 显式环境密钥可取代遗留的损坏/空 key 文件；未提供环境密钥时则必须明确报错，
    // 不能在生产中把一个不可验证的文件当作密钥继续启动。
    if ($fileKey === null && $configuredKey === '') {
        throw new RuntimeException('storage/app.key 无效；请恢复原 32 字节 Base64 密钥。');
    }
}

$envKey = $configuredKey === '' ? null : $decodeKey($configuredKey);
if ($configuredKey !== '' && $envKey === null) {
    throw new RuntimeException('SHUHENG_KEY 必须是 32 字节随机值的 Base64 编码。');
}
if ($envKey !== null && $fileKey !== null && !hash_equals($envKey, $fileKey)) {
    throw new RuntimeException('SHUHENG_KEY 与现有 storage/app.key 不一致；为防止旧密文损坏，请先确认原密钥。');
}

$rawKey = $envKey ?? $fileKey;
if ($rawKey === null && SHUHENG_ENV === 'development') {
    // 用独立锁保护首次生成，避免并发请求读到刚创建但尚未写完的空文件。
    $lock = @fopen($keyFile . '.lock', 'c');
    if ($lock === false || !flock($lock, LOCK_EX)) {
        if (is_resource($lock)) fclose($lock);
        throw new RuntimeException('无法锁定开发密钥文件。');
    }
    try {
        if (is_file($keyFile)) {
            $rawKey = $decodeKey((string) @file_get_contents($keyFile));
        } else {
            $rawKey = random_bytes(32);
            $tmp = $keyFile . '.' . bin2hex(random_bytes(8)) . '.tmp';
            if (@file_put_contents($tmp, base64_encode($rawKey), LOCK_EX) === false
                || !@chmod($tmp, 0600) || !@rename($tmp, $keyFile)) {
                @unlink($tmp);
                throw new RuntimeException('无法安全写入开发密钥文件。');
            }
        }
    } finally {
        flock($lock, LOCK_UN);
        fclose($lock);
    }
    if ($rawKey === null) throw new RuntimeException('开发密钥文件无效。');
}
if ($rawKey === null) {
    throw new RuntimeException('生产环境必须设置 SHUHENG_KEY，或提供可读取的旧 storage/app.key；不会自动生成生产密钥。');
}
define('SHUHENG_KEY', base64_encode($rawKey));

require_once __DIR__ . '/Support.php';
require_once __DIR__ . '/Domain.php';
require_once __DIR__ . '/Database.php';
require_once __DIR__ . '/Auth.php';
require_once __DIR__ . '/Http.php';

spl_autoload_register(static function (string $class): void {
    $prefix = 'Shuheng\\';
    if (!str_starts_with($class, $prefix)) return;
    $relative = str_replace('\\', '/', substr($class, strlen($prefix)));
    $path = __DIR__ . '/' . $relative . '.php';
    if (is_file($path)) require_once $path;
});

// 首次访问时建库并写入种子；之后只做连接检查。
\Shuheng\Db::pdo();
