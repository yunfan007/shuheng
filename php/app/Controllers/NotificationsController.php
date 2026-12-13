<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Db;
use Shuheng\Response;
use Shuheng\Support;

/** 站内通知。所有查询都以当前会员为边界，避免通过 id 越权读取他人通知。 */
final class NotificationsController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size, $offset] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $unreadOnly = $this->app->request->bool('unreadOnly', false);
        $where = 'member_id = ?';
        $params = [$member['id']];
        if ($unreadOnly) { $where .= ' AND is_read = 0'; }
        $total = Db::count('notifications', $where, $params);
        $items = Db::all("SELECT * FROM notifications WHERE {$where} ORDER BY id DESC LIMIT {$size} OFFSET {$offset}", $params);
        $unread = (int) Db::val('SELECT COUNT(*) FROM notifications WHERE member_id = ? AND is_read = 0', [$member['id']]);
        $result = Support::paged($items, $total, $page, $size);
        $result['unread'] = $unread;
        return $this->ok($result);
    }

    public function read(string $id): Response
    {
        $member = $this->app->requireMember();
        $notification = $this->find('notifications', (int) $id, '通知不存在。');
        if ((int) $notification['member_id'] !== (int) $member['id']) throw new \Shuheng\ForbiddenException('无权操作他人通知。');
        Db::update('notifications', ['is_read' => 1], 'id = ?', [$notification['id']]);
        return $this->ok(['ok' => true]);
    }

    public function readAll(): Response
    {
        $member = $this->app->requireMember();
        Db::update('notifications', ['is_read' => 1], 'member_id = ? AND is_read = 0', [$member['id']]);
        return $this->ok(['ok' => true]);
    }
}
