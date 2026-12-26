<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\Response;
use Shuheng\Support;

/**
 * 总览：只读汇总。
 * 全平台基础规模（在册会员、进行中表决等）公开给在册会员；
 * 申请、资金、事项、工单与近期审计日志按当前身份和管辖范围收敛，
 * 避免普通会员借首页看到他人的待办、办理记录或全站审计轨迹。
 */
final class DashboardController extends Controller
{
    /** 生成指定数量的 SQL 占位符，供 IN 条件复用。 */
    private static function placeholders(int $count): string
    {
        return implode(',', array_fill(0, $count, '?'));
    }

    public function index(): Response
    {
        $member = $this->app->requireMember();
        $now = Support::now();
        $memberId = (int) $member['id'];
        $managed = Auth::managedOrgUnitIds($memberId);
        $isAdmin = Auth::isAdmin($memberId);
        $myRoles = Auth::roleCodes($memberId);
        $monthStart = gmdate('Y-m-01\T00:00:00.000\Z');

        // 事项范围：管理员看本机关及有个人审批环节的事项，普通会员只看本人申请的事项。
        $matterWhere = '';
        $matterParams = [];
        if ($isAdmin) {
            $orParts = [];
            if ($managed) {
                $orParts[] = 'm.org_unit_id IN (' . self::placeholders(count($managed)) . ')';
                array_push($matterParams, ...$managed);
                $stepParts = ['s.org_unit_id IN (' . self::placeholders(count($managed)) . ')'];
                array_push($matterParams, ...$managed);
                if ($myRoles) {
                    $stepParts[] = 's.role_code IN (' . self::placeholders(count($myRoles)) . ')';
                    array_push($matterParams, ...$myRoles);
                }
                $orParts[] = 'EXISTS (SELECT 1 FROM matter_steps s WHERE s.matter_id = m.id AND s.decision = \'Pending\' AND (' . implode(' OR ', $stepParts) . '))';
            } elseif ($myRoles) {
                $orParts[] = 'EXISTS (SELECT 1 FROM matter_steps s WHERE s.matter_id = m.id AND s.decision = \'Pending\' AND s.role_code IN (' . self::placeholders(count($myRoles)) . '))';
                array_push($matterParams, ...$myRoles);
            }
            $matterWhere = $orParts ? '(' . implode(' OR ', $orParts) . ')' : '1=0';
        } else {
            $matterWhere = 'm.applicant_id = ?';
            $matterParams = [$memberId];
        }

        // 资金范围：管理员看管辖机关提交的申请，普通会员只看本人申请。
        if ($isAdmin) {
            if ($managed) {
                $fundingWhere = 'org_unit_id IN (' . self::placeholders(count($managed)) . ')';
                $fundingParams = $managed;
            } else {
                $fundingWhere = '1=0';
                $fundingParams = [];
            }
        } else {
            $fundingWhere = 'applicant_member_id = ?';
            $fundingParams = [$memberId];
        }

        $pendingApplications = 0;
        $staleApplications = 0;
        $overdueBookNumbers = 0;
        $approvals = [];
        if ($isAdmin && $managed) {
            $in = self::placeholders(count($managed));
            $pendingApplications = (int) Db::val(
                "SELECT COUNT(DISTINCT a.id) FROM membership_applications a
                 JOIN approval_steps s ON s.application_id = a.id
                 WHERE a.status = 'Pending' AND s.decision = 'Pending' AND s.org_unit_id IN ({$in})",
                $managed
            );
            $staleApplications = (int) Db::val(
                "SELECT COUNT(DISTINCT a.id) FROM membership_applications a
                 JOIN approval_steps s ON s.application_id = a.id
                 WHERE a.status = 'Pending' AND a.created_at < ? AND s.decision = 'Pending' AND s.org_unit_id IN ({$in})",
                array_merge([date(Support::DATE_FORMAT, strtotime('-7 days'))], $managed)
            );
            $approvals = Db::all(
                "SELECT a.id, m.display_name FROM membership_applications a
                 JOIN members m ON m.id = a.applicant_member_id
                 JOIN approval_steps s ON s.application_id = a.id
                 WHERE a.status = 'Pending' AND s.decision = 'Pending' AND s.org_unit_id IN ({$in})
                 GROUP BY a.id, m.display_name, a.created_at ORDER BY a.created_at LIMIT 5",
                $managed
            );
        }
        if ($isAdmin) {
            $overdueBookNumbers = Db::count('book_numbers', "status = 'Allocated' AND deadline != '' AND deadline < ?", [$now]);
        }

        $mattersPending = Db::count('matters m', "{$matterWhere} AND m.status IN ('Submitted','InReview')", $matterParams);
        $mattersOverdue = Db::count(
            'matters m',
            "{$matterWhere} AND m.deadline IS NOT NULL AND m.deadline != '' AND m.deadline < ?
             AND m.status NOT IN ('Completed','Rejected','Cancelled','Archived')",
            array_merge($matterParams, [$now])
        );
        $mattersCompleted = Db::count(
            'matters m',
            "{$matterWhere} AND m.completed_at IS NOT NULL AND m.completed_at != '' AND m.completed_at >= ?",
            array_merge($matterParams, [$monthStart])
        );
        $fundingPending = (int) Db::val(
            "SELECT COUNT(*) FROM funding_requests WHERE {$fundingWhere} AND status NOT IN ('Paid','Rejected','Withdrawn')",
            $fundingParams
        );

        $stats = [
            'members' => Db::count('members', "status = 'Active'"),
            'clients' => Db::count('members', "status = 'Active' AND category = 'Client'"),
            'escorts' => Db::count('members', "status = 'Active' AND category = 'Escort'"),
            'institutional' => Db::count('members', "status = 'Active' AND category = 'Institutional'"),
            // 大会、常委会与审计席是议事监督机构，不计入日常办事机关数量。
            'orgUnits' => Db::count('org_units', "is_active = 1 AND type NOT IN ('Assembly','StandingCommittee','AuditBoard')"),
            'activeVotes' => Db::count('votes', "status = 'Active' AND deadline > ?", [$now]),
            'openTickets' => Db::count('tickets', "status NOT IN ('Closed','Resolved','Rejected','Expired','Withdrawn')"),
            'documents' => Db::count('documents', "status <> 'Revoked'"),
            'pendingApplications' => $pendingApplications,
            'openTasks' => Db::count('escort_tasks', "status = 'Open'"),
            'fundingPending' => $fundingPending,
            'activeExams' => Db::count('exam_sessions', "status IN ('Scheduled','Ongoing')"),
            'mattersPending' => $mattersPending,
            'mattersOverdue' => $mattersOverdue,
            'mattersCompletedMonth' => $mattersCompleted,
        ];

        $todos = [];
        if ($isAdmin) {
            foreach ($approvals as $row) {
                $todos[] = ['text' => '审批：' . $row['display_name'] . ' 的入会申请', 'link' => '/applications/' . $row['id'], 'type' => '审批'];
            }
        }
        if ($isAdmin && $managed) {
            $in = self::placeholders(count($managed));
            $tickets = Db::all(
                "SELECT id, title, code FROM tickets
                 WHERE receiver_org_unit_id IN ({$in}) AND status IN ('Submitted','Accepted')
                 ORDER BY deadline LIMIT 5",
                $managed
            );
            foreach ($tickets as $row) {
                $todos[] = ['text' => '待办工单：' . $row['title'] . '（' . $row['code'] . '）', 'link' => '/tickets/' . $row['id'], 'type' => '工单'];
            }
            if ($myRoles) {
                $stepWhere = "(s.org_unit_id IN ({$in}) OR s.role_code IN (" . self::placeholders(count($myRoles)) . '))';
                $stepParams = array_merge($managed, $myRoles);
            } else {
                $stepWhere = "s.org_unit_id IN ({$in})";
                $stepParams = $managed;
            }
            $steps = Db::all(
                "SELECT mt.id, mt.title, mt.code FROM matters mt
                 JOIN matter_steps s ON s.matter_id = mt.id
                 WHERE s.decision = 'Pending' AND mt.status IN ('Submitted','InReview') AND {$stepWhere}
                 GROUP BY mt.id, mt.title, mt.code, mt.created_at ORDER BY mt.created_at LIMIT 3",
                $stepParams
            );
            foreach ($steps as $row) {
                $todos[] = ['text' => '审批事项：' . $row['title'] . '（' . $row['code'] . '）', 'link' => '/matters/' . $row['id'], 'type' => '事项'];
            }
        }

        // 表决待办：必须取完整字段，才能按表决范围（全体、机关、机关树、职务）准确判断资格。
        $voteRows = Db::all(
            "SELECT v.* FROM votes v WHERE v.status = 'Active' AND v.deadline > ?
             AND NOT EXISTS (SELECT 1 FROM vote_ballots b WHERE b.vote_id = v.id AND b.member_id = ?)
             ORDER BY v.deadline LIMIT 20",
            [$now, $memberId]
        );
        $voteTodoCount = 0;
        foreach ($voteRows as $row) {
            if (!Auth::canVote($row, $memberId)) continue;
            $todos[] = ['text' => '待表决：' . $row['title'], 'link' => '/votes/' . $row['id'], 'type' => '表决'];
            if (++$voteTodoCount >= 5) break;
        }

        $notifications = Db::all('SELECT * FROM notifications WHERE member_id = ? ORDER BY created_at DESC LIMIT 5', [$memberId]);
        // 近期审计日志仅管理员可见；审计员与常委会成员通过审计日志页按监督权限查看。
        $logs = [];
        if ($isAdmin) {
            $logs = Db::all(
                'SELECT l.id, l.action, l.category, l.created_at, m.display_name AS member
                 FROM audit_logs l LEFT JOIN members m ON m.id = l.member_id ORDER BY l.id DESC LIMIT 10'
            );
        }

        // 工单健康度按身份收敛：管理员看管辖机关受理的工单，普通会员看本人提交的工单。
        if ($isAdmin) {
            if ($managed) {
                $ticketWhere = 'receiver_org_unit_id IN (' . self::placeholders(count($managed)) . ')';
                $ticketParams = $managed;
            } else {
                $ticketWhere = '1=0';
                $ticketParams = [];
            }
        } else {
            $ticketWhere = 'submitter_id = ?';
            $ticketParams = [$memberId];
        }
        $overdueTickets = Db::count(
            'tickets',
            "{$ticketWhere} AND deadline != '' AND deadline < ?
             AND status NOT IN ('Closed','Resolved','Rejected','Expired','Withdrawn')",
            array_merge($ticketParams, [$now])
        );
        $health = [
            'overdueTickets' => $overdueTickets,
            'staleApplications' => $staleApplications,
            'overdueBookNumbers' => $overdueBookNumbers,
            'overdueMatters' => $mattersOverdue,
        ];

        return $this->ok([
            'stats' => $stats, 'health' => $health, 'todos' => array_slice($todos, 0, 12),
            'notifications' => $notifications, 'logs' => $logs,
        ]);
    }
}