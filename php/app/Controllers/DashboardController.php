<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\Response;
use Shuheng\Support;

/** 总览：只读汇总；不同身份看到同一份会务健康，待办按管辖范围收敛。 */
final class DashboardController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        $now = Support::now();
        $memberId = (int) $member['id'];
        $managed = Auth::managedOrgUnitIds($memberId);
        $isFounder = Auth::isFounder($memberId);

        $stats = [
            'members' => Db::count('members', "status = 'Active'"),
            'clients' => Db::count('members', "status = 'Active' AND category = 'Client'"),
            'escorts' => Db::count('members', "status = 'Active' AND category = 'Escort'"),
            'institutional' => Db::count('members', "status = 'Active' AND category = 'Institutional'"),
            'orgUnits' => Db::count('org_units', 'is_active = 1'),
            'activeVotes' => Db::count('votes', "status = 'Active'"),
            'openTickets' => Db::count('tickets', "status NOT IN ('Closed','Withdrawn')"),
            'documents' => Db::count('documents', "status = 'Effective'"),
            'pendingApplications' => Db::count('membership_applications', "status = 'Pending'"),
            'openTasks' => Db::count('escort_tasks', "status = 'Open'"),
            'fundingPending' => Db::count('funding_requests', "status NOT IN ('Paid','Rejected','Withdrawn')"),
            'activeExams' => Db::count('exam_sessions', "status IN ('Scheduled','Ongoing')"),
            'mattersPending' => Db::count('matters', "status IN ('Submitted','InProgress')"),
            'mattersOverdue' => Db::count('matters', "status IN ('Submitted','InProgress') AND deadline != '' AND deadline < ?", [$now]),
            'mattersCompletedMonth' => Db::count('matters', "status = 'Completed' AND completed_at >= ?", [gmdate('Y-m-01\T00:00:00.000\Z')]),
        ];
        $health = [
            'overdueTickets' => Db::count('tickets', "status NOT IN ('Closed','Withdrawn') AND deadline != '' AND deadline < ?", [$now]),
            'staleApplications' => Db::count('membership_applications', "status = 'Pending' AND created_at < ?", [date(Support::DATE_FORMAT, strtotime('-7 days'))]),
            'overdueBookNumbers' => Db::count('book_numbers', "status IN ('Allocated','Printed') AND deadline != '' AND deadline < ?", [$now]),
            'overdueMatters' => Db::count('matters', "status IN ('Submitted','InProgress') AND deadline != '' AND deadline < ?", [$now]),
        ];

        $todos = [];
        $voteRows = Db::all(
            "SELECT v.id, v.title FROM votes v WHERE v.status = 'Active' AND v.deadline > ?
             AND NOT EXISTS (SELECT 1 FROM vote_ballots b WHERE b.vote_id = v.id AND b.member_id = ?)
             ORDER BY v.deadline LIMIT 5",
            [$now, $memberId]
        );
        foreach ($voteRows as $row) {
            if (Auth::canVote($row, $memberId)) $todos[] = ['text' => '待表决：' . $row['title'], 'link' => '/votes/' . $row['id'], 'type' => '表决'];
        }
        if ($isFounder) {
            $pending = Db::all("SELECT a.id, m.display_name FROM membership_applications a JOIN members m ON m.id = a.applicant_member_id WHERE a.status = 'Pending' ORDER BY a.created_at LIMIT 4");
            foreach ($pending as $row) $todos[] = ['text' => '入会申请：' . $row['display_name'], 'link' => '/applications/' . $row['id'], 'type' => '审批'];
        }
        if ($managed) {
            $in = implode(',', array_fill(0, count($managed), '?'));
            $matters = Db::all(
                "SELECT DISTINCT mt.id, mt.title FROM matters mt JOIN matter_steps ms ON ms.matter_id = mt.id
                 WHERE ms.decision = 'Pending' AND ms.org_unit_id IN ({$in}) AND mt.status IN ('Submitted','InProgress') LIMIT 5",
                $managed
            );
            foreach ($matters as $row) $todos[] = ['text' => '待审事项：' . $row['title'], 'link' => '/matters/' . $row['id'], 'type' => '事项'];
            $tickets = Db::all(
                "SELECT id, title FROM tickets WHERE status NOT IN ('Closed','Withdrawn') AND receiver_org_unit_id IN ({$in}) ORDER BY created_at LIMIT 4",
                $managed
            );
            foreach ($tickets as $row) $todos[] = ['text' => '待办工单：' . $row['title'], 'link' => '/tickets/' . $row['id'], 'type' => '工单'];
        }
        $notifications = Db::all('SELECT * FROM notifications WHERE member_id = ? ORDER BY created_at DESC LIMIT 6', [$memberId]);
        $logs = Db::all(
            'SELECT l.id, l.action, l.category, l.created_at, m.display_name AS member
             FROM audit_logs l LEFT JOIN members m ON m.id = l.member_id ORDER BY l.id DESC LIMIT 8'
        );
        return $this->ok([
            'stats' => $stats, 'health' => $health, 'todos' => array_slice($todos, 0, 10),
            'notifications' => $notifications, 'logs' => $logs,
        ]);
    }
}
