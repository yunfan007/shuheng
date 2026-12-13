<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\Response;

/**
 * 系统级只读探针。
 * 供反向代理、容器编排或外部监控做存活检查；不返回任何会员或业务数据。
 */
final class SystemController extends Controller
{
    public function health(): Response
    {
        // 真正打一次数据库，避免只检查 PHP 进程而漏掉数据库不可用。
        Db::pdo()->query('SELECT 1');

        return Response::json([
            'status' => 'ok',
            'product' => SHUHENG_PRODUCT,
            'version' => SHUHENG_VERSION,
            'runtime' => 'php',
            'time' => gmdate('c'),
        ]);
    }
}
