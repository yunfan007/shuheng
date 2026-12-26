<?php
declare(strict_types=1);

/**
 * 枢衡 PHP 版启动文件。无 Composer、无框架依赖，PHP 8.2+ 即可运行。
 */
define('SHUHENG_ROOT', dirname(__DIR__));
define('SHUHENG_STORAGE', getenv('SHUHENG_STORAGE') ?: SHUHENG_ROOT . '/storage');
define('SHUHENG_UPLOAD', SHUHENG_STORAGE . '/uploads');
define('SHUHENG_PRODUCT', '枢衡');
define('SHUHENG_VERSION', '1.1.0');

date_default_timezone_set('Asia/Shanghai');
mb_internal_encoding('UTF-8');
error_reporting(E_ALL);
ini_set('display_errors', '0');
ini_set('log_errors', '1');
ini_set('error_log', SHUHENG_STORAGE . '/logs/php-error.log');

foreach ([SHUHENG_STORAGE, SHUHENG_UPLOAD, SHUHENG_STORAGE . '/logs'] as $dir) {
    if (!is_dir($dir)) @mkdir($dir, 0775, true);
}

/**
 * 主密钥：优先使用环境变量 SHUHENG_KEY（32 字节 base64）。
 * 未配置时在 storage 下生成一次并固定复用，避免每次请求更换密钥导致已寄存私钥无法解密。
 * 生产部署应显式配置环境变量，并把 storage 放在 Web 根目录之外。
 */
$dataKey = (string) getenv('SHUHENG_KEY');
if ($dataKey === '') {
    $keyFile = SHUHENG_STORAGE . '/app.key';
    if (!is_file($keyFile)) {
        $generated = base64_encode(random_bytes(32));
        @file_put_contents($keyFile, $generated, LOCK_EX);
        @chmod($keyFile, 0600);
    }
    $dataKey = trim((string) @file_get_contents($keyFile));
}
define('SHUHENG_KEY', $dataKey);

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
