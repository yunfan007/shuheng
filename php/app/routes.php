<?php
declare(strict_types=1);

use Shuheng\Controllers\ApplicationsController;
use Shuheng\Controllers\AuditController;
use Shuheng\Controllers\AuthController;
use Shuheng\Controllers\BookNumbersController;
use Shuheng\Controllers\CertificationsController;
use Shuheng\Controllers\DashboardController;
use Shuheng\Controllers\DisciplineController;
use Shuheng\Controllers\DocumentsController;
use Shuheng\Controllers\ElectionsController;
use Shuheng\Controllers\ExamsController;
use Shuheng\Controllers\FundingController;
use Shuheng\Controllers\JudicialController;
use Shuheng\Controllers\KeysController;
use Shuheng\Controllers\LegalController;
use Shuheng\Controllers\MattersController;
use Shuheng\Controllers\MeetingsController;
use Shuheng\Controllers\MembersController;
use Shuheng\Controllers\NotificationsController;
use Shuheng\Controllers\OrgUnitsController;
use Shuheng\Controllers\ProposalsController;
use Shuheng\Controllers\QualificationsController;
use Shuheng\Controllers\SettingsController;
use Shuheng\Controllers\SystemController;
use Shuheng\Controllers\TasksController;
use Shuheng\Controllers\TicketsController;
use Shuheng\Controllers\VotesController;

/**
 * 路由表。静态段必须排在 {id} 之前，避免 roles、types、mine 被当成编号。
 */
return [
    ...(require __DIR__ . '/wallet_routes.php'),
    ['GET', '/charter', [Shuheng\Controllers\CharterController::class, 'catalog']],
    ['GET', '/charter/records', [Shuheng\Controllers\CharterController::class, 'index']],
    ['POST', '/charter/records', [Shuheng\Controllers\CharterController::class, 'store']],
    ['GET', '/charter/records/{id}', [Shuheng\Controllers\CharterController::class, 'show']],
    ['POST', '/charter/records/{id}/actions', [Shuheng\Controllers\CharterController::class, 'act']],
    ['GET', '/health', [SystemController::class, 'health']],

    ['POST', '/auth/login', [AuthController::class, 'login']],
    ['POST', '/auth/logout', [AuthController::class, 'logout']],
    ['GET', '/auth/me', [AuthController::class, 'me']],
    ['POST', '/auth/register', [AuthController::class, 'register']],
    ['POST', '/auth/change-password', [AuthController::class, 'changePassword']],
    ['POST', '/auth/totp/setup', [AuthController::class, 'setupTotp']],
    ['POST', '/auth/totp/enable', [AuthController::class, 'enableTotp']],
    ['POST', '/auth/totp/disable', [AuthController::class, 'disableTotp']],

    ['GET', '/dashboard', [DashboardController::class, 'index']],

    ['GET', '/members/roles', [MembersController::class, 'roles']],
    ['POST', '/members/appointments', [MembersController::class, 'appointment']],
    ['DELETE', '/members/appointments/{id}', [MembersController::class, 'revokeAppointment']],
    ['GET', '/members/{id}/appointments', [MembersController::class, 'appointments']],
    ['POST', '/members/{id}/reset-password', [MembersController::class, 'resetPassword']],
    ['GET', '/members', [MembersController::class, 'index']],
    ['POST', '/members', [MembersController::class, 'store']],
    ['GET', '/members/{id}', [MembersController::class, 'show']],
    ['PUT', '/members/{id}', [MembersController::class, 'update']],

    ['GET', '/org-units/public', [OrgUnitsController::class, 'publicList']],
    ['GET', '/org-units/{id}', [OrgUnitsController::class, 'show']],
    ['GET', '/org-units', [OrgUnitsController::class, 'index']],
    ['POST', '/org-units', [OrgUnitsController::class, 'store']],
    ['PUT', '/org-units/{id}', [OrgUnitsController::class, 'update']],
    ['DELETE', '/org-units/{id}', [OrgUnitsController::class, 'deactivate']],

    ['GET', '/legal/articles/search', [LegalController::class, 'searchArticles']],
    ['GET', '/legal/documents/{id}/articles', [LegalController::class, 'articles']],
    ['POST', '/legal/documents/{id}/articles', [LegalController::class, 'addArticle']],
    ['DELETE', '/legal/documents/{id}/articles/{articleId}', [LegalController::class, 'deleteArticle']],
    ['POST', '/legal/documents/{id}/publish', [LegalController::class, 'publish']],
    ['POST', '/legal/documents/{id}/repeal', [LegalController::class, 'repeal']],
    ['POST', '/legal/documents/{id}/resume', [LegalController::class, 'resume']],
    ['POST', '/legal/documents/{id}/suspend', [LegalController::class, 'suspend']],
    ['GET', '/legal/documents/{id}', [LegalController::class, 'show']],
    ['PUT', '/legal/documents/{id}', [LegalController::class, 'update']],
    ['GET', '/legal/documents', [LegalController::class, 'index']],
    ['POST', '/legal/documents', [LegalController::class, 'store']],

    ['POST', '/applications/{id}/decide', [ApplicationsController::class, 'decide']],
    ['POST', '/applications/{id}/cancel', [ApplicationsController::class, 'cancel']],
    ['GET', '/applications/{id}', [ApplicationsController::class, 'show']],
    ['GET', '/applications', [ApplicationsController::class, 'index']],

    ['POST', '/votes/{id}/ballot', [VotesController::class, 'ballot']],
    ['POST', '/votes/{id}/close', [VotesController::class, 'close']],
    ['POST', '/votes/{id}/cancel', [VotesController::class, 'cancel']],
    ['GET', '/votes/{id}', [VotesController::class, 'show']],
    ['GET', '/votes', [VotesController::class, 'index']],
    ['POST', '/votes', [VotesController::class, 'store']],

    ['POST', '/proposals/{id}/open-vote', [ProposalsController::class, 'openVote']],
    ['POST', '/proposals/{id}/decide', [ProposalsController::class, 'decide']],
    ['POST', '/proposals/{id}/adopt', [ProposalsController::class, 'adopt']],
    ['POST', '/proposals/{id}/reject', [ProposalsController::class, 'reject']],
    ['POST', '/proposals/{id}/withdraw', [ProposalsController::class, 'withdraw']],
    ['GET', '/proposals/{id}', [ProposalsController::class, 'show']],
    ['GET', '/proposals', [ProposalsController::class, 'index']],
    ['POST', '/proposals', [ProposalsController::class, 'store']],

    ['POST', '/elections/{id}/start', [ElectionsController::class, 'start']],
    ['POST', '/elections/{id}/candidates', [ElectionsController::class, 'candidate']],
    ['DELETE', '/elections/{id}/candidates/{candidateId}', [ElectionsController::class, 'removeCandidate']],
    ['POST', '/elections/{id}/cancel', [ElectionsController::class, 'cancel']],
    ['POST', '/elections/{id}/inherit-command', [ElectionsController::class, 'inheritCommand']],
    ['POST', '/elections/{id}/inherit-revoke', [ElectionsController::class, 'inheritRevoke']],
    ['GET', '/elections/{id}', [ElectionsController::class, 'show']],
    ['GET', '/elections', [ElectionsController::class, 'index']],
    ['POST', '/elections', [ElectionsController::class, 'store']],

    ['POST', '/tickets/{id}/updates', [TicketsController::class, 'update']],
    ['POST', '/tickets/{id}', [TicketsController::class, 'update']],
    ['POST', '/tickets/{id}/close', [TicketsController::class, 'close']],
    ['POST', '/tickets/{id}/withdraw', [TicketsController::class, 'withdraw']],
    ['GET', '/tickets/{id}', [TicketsController::class, 'show']],
    ['GET', '/tickets', [TicketsController::class, 'index']],
    ['POST', '/tickets', [TicketsController::class, 'store']],

    ['POST', '/documents/{id}/stamps', [DocumentsController::class, 'stamp']],
    ['GET', '/documents/{id}/download', [DocumentsController::class, 'download']],
    ['GET', '/documents/{id}', [DocumentsController::class, 'show']],
    ['PUT', '/documents/{id}', [DocumentsController::class, 'update']],
    ['DELETE', '/documents/{id}', [DocumentsController::class, 'revoke']],
    ['GET', '/documents', [DocumentsController::class, 'index']],
    ['POST', '/documents', [DocumentsController::class, 'store']],

    ['GET', '/matters/types', [MattersController::class, 'types']],
    ['POST', '/matters/types', [MattersController::class, 'storeType']],
    ['GET', '/matters/types/{id}', [MattersController::class, 'typeDetail']],
    ['PUT', '/matters/types/{id}', [MattersController::class, 'updateType']],
    ['DELETE', '/matters/types/{id}', [MattersController::class, 'deleteType']],
    ['POST', '/matters/types/{id}/clone', [MattersController::class, 'cloneType']],
    ['GET', '/matters/export', [MattersController::class, 'export']],
    ['POST', '/matters/{id}/attachments', [MattersController::class, 'attachment']],
    ['GET', '/matters/{id}/attachments/{attachmentId}/download', [MattersController::class, 'downloadAttachment']],
    ['POST', '/matters/{id}/approve', [MattersController::class, 'approve']],
    ['POST', '/matters/{id}/cancel', [MattersController::class, 'cancel']],
    ['POST', '/matters/{id}/comments', [MattersController::class, 'comment']],
    ['POST', '/matters/{id}/complete', [MattersController::class, 'complete']],
    ['POST', '/matters/{id}/pay', [MattersController::class, 'pay']],
    ['POST', '/matters/{id}/fee-cases', [MattersController::class, 'openFeeCase']],
    ['POST', '/matters/{id}/fee-cases/{caseId}/decide', [MattersController::class, 'decideFeeCase']],
    ['POST', '/matters/{id}/archive', [MattersController::class, 'archive']],
    ['GET', '/matters/{id}', [MattersController::class, 'show']],
    ['GET', '/matters', [MattersController::class, 'index']],
    ['POST', '/matters', [MattersController::class, 'store']],

    ['POST', '/meetings/{id}/join', [MeetingsController::class, 'join']],
    ['POST', '/meetings/{id}/leave', [MeetingsController::class, 'leave']],
    ['POST', '/meetings/{id}/start', [MeetingsController::class, 'start']],
    ['POST', '/meetings/{id}/end', [MeetingsController::class, 'end']],
    ['POST', '/meetings/{id}/cancel', [MeetingsController::class, 'cancel']],
    ['POST', '/meetings/{id}/messages', [MeetingsController::class, 'message']],
    ['POST', '/meetings/{id}/participants/{memberId}/mute', [MeetingsController::class, 'mute']],
    ['PUT', '/meetings/{id}/minutes', [MeetingsController::class, 'minutes']],
    ['GET', '/meetings/{id}', [MeetingsController::class, 'show']],
    ['GET', '/meetings', [MeetingsController::class, 'index']],
    ['POST', '/meetings', [MeetingsController::class, 'store']],

    ['POST', '/notifications/read-all', [NotificationsController::class, 'readAll']],
    ['POST', '/notifications/{id}/read', [NotificationsController::class, 'read']],
    ['GET', '/notifications', [NotificationsController::class, 'index']],

    ['GET', '/keys/mine', [KeysController::class, 'mine']],
    ['POST', '/keys/challenge', [KeysController::class, 'challenge']],
    ['POST', '/keys/challenge/verify', [KeysController::class, 'verify']],
    ['POST', '/keys/private', [KeysController::class, 'privateKey']],
    ['POST', '/keys/public', [KeysController::class, 'publicKey']],
    ['POST', '/keys/sign', [KeysController::class, 'sign']],
    ['GET', '/keys/org/{id}', [KeysController::class, 'orgKeys']],
    ['POST', '/keys/org/{id}', [KeysController::class, 'orgKey']],
    ['DELETE', '/keys/{id}', [KeysController::class, 'destroy']],

    ['GET', '/certifications/verify/{no}', [CertificationsController::class, 'verify']],
    ['GET', '/certifications/holders', [CertificationsController::class, 'holders']],
    ['POST', '/certifications/holders', [CertificationsController::class, 'grant']],
    ['POST', '/certifications/holders/{id}/renew', [CertificationsController::class, 'renew']],
    ['POST', '/certifications/holders/{id}/resume', [CertificationsController::class, 'resume']],
    ['POST', '/certifications/holders/{id}/revoke', [CertificationsController::class, 'revoke']],
    ['POST', '/certifications/holders/{id}/suspend', [CertificationsController::class, 'suspend']],
    ['GET', '/certifications', [CertificationsController::class, 'index']],
    ['POST', '/certifications', [CertificationsController::class, 'store']],

    ['GET', '/exams/registrations/mine', [ExamsController::class, 'myRegistrations']],
    ['GET', '/exams/registrations/{id}', [ExamsController::class, 'registration']],
    ['GET', '/exams/attempts/mine', [ExamsController::class, 'myAttempts']],
    ['GET', '/exams/attempts', [ExamsController::class, 'attempts']],
    ['GET', '/exams/attempts/{id}', [ExamsController::class, 'attempt']],
    ['PUT', '/exams/attempts/{id}/answers', [ExamsController::class, 'saveAnswers']],
    ['POST', '/exams/attempts/{id}/submit', [ExamsController::class, 'submit']],
    ['POST', '/exams/attempts/{id}/grade', [ExamsController::class, 'grade']],
    ['GET', '/exams/papers/{id}', [ExamsController::class, 'paper']],
    ['POST', '/exams/papers/{id}/questions', [ExamsController::class, 'question']],
    ['POST', '/exams/papers/{id}/approve', [ExamsController::class, 'approvePaper']],
    ['GET', '/exams/papers', [ExamsController::class, 'papers']],
    ['POST', '/exams/papers', [ExamsController::class, 'storePaper']],
    ['POST', '/exams/sessions/{id}/register', [ExamsController::class, 'register']],
    ['POST', '/exams/sessions/{id}/close', [ExamsController::class, 'closeSession']],
    ['GET', '/exams/sessions/{id}/registrations', [ExamsController::class, 'sessionRegistrations']],
    ['GET', '/exams/sessions', [ExamsController::class, 'sessions']],
    ['POST', '/exams/sessions', [ExamsController::class, 'storeSession']],
    ['POST', '/exams/registrations/{id}/admit', [ExamsController::class, 'admit']],
    ['POST', '/exams/registrations/{id}/attempt', [ExamsController::class, 'startAttempt']],

    ['GET', '/book-numbers/codes', [BookNumbersController::class, 'codes']],
    ['GET', '/book-numbers/{id}', [BookNumbersController::class, 'show']],
    ['POST', '/book-numbers/{id}/print', [BookNumbersController::class, 'printNumber']],
    ['POST', '/book-numbers/{id}/void', [BookNumbersController::class, 'void']],
    ['GET', '/book-numbers', [BookNumbersController::class, 'index']],
    ['POST', '/book-numbers', [BookNumbersController::class, 'store']],

    ['GET', '/qualifications/mine', [QualificationsController::class, 'mine']],
    ['POST', '/qualifications/{id}/withdraw', [QualificationsController::class, 'withdraw']],
    ['POST', '/qualifications/{id}/review', [QualificationsController::class, 'review']],
    ['POST', '/qualifications/{id}/deposit', [QualificationsController::class, 'deposit']],
    ['GET', '/qualifications', [QualificationsController::class, 'index']],
    ['POST', '/qualifications', [QualificationsController::class, 'store']],

    ['POST', '/tasks/{id}/take', [TasksController::class, 'take']],
    ['POST', '/tasks/{id}/apply', [TasksController::class, 'apply']],
    ['POST', '/tasks/{id}/assign', [TasksController::class, 'assign']],
    ['POST', '/tasks/{id}/start', [TasksController::class, 'start']],
    ['POST', '/tasks/{id}/complete', [TasksController::class, 'complete']],
    ['POST', '/tasks/{id}/submit', [TasksController::class, 'submit']],
    ['POST', '/tasks/{id}/accept', [TasksController::class, 'accept']],
    ['POST', '/tasks/{id}/cancel', [TasksController::class, 'cancel']],
    ['POST', '/tasks/{id}/dispute', [TasksController::class, 'dispute']],
    ['POST', '/tasks/{id}/release', [TasksController::class, 'release']],
    ['GET', '/tasks/{id}', [TasksController::class, 'show']],
    ['GET', '/tasks', [TasksController::class, 'index']],
    ['POST', '/tasks', [TasksController::class, 'store']],

    ['GET', '/funding/{id}', [FundingController::class, 'show']],
    ['POST', '/funding/{id}/org-approve', [FundingController::class, 'orgApprove']],
    ['POST', '/funding/{id}/committee-approve', [FundingController::class, 'committeeApprove']],
    ['POST', '/funding/{id}/bureau-approve', [FundingController::class, 'bureauApprove']],
    ['POST', '/funding/{id}/pay', [FundingController::class, 'pay']],
    ['POST', '/funding/{id}/withdraw', [FundingController::class, 'withdraw']],
    ['GET', '/funding', [FundingController::class, 'index']],
    ['POST', '/funding', [FundingController::class, 'store']],

    ['GET', '/judicial/offenses', [JudicialController::class, 'offenses']],
    ['POST', '/judicial/offenses', [JudicialController::class, 'upsertOffense']],
    ['GET', '/judicial/mediations', [JudicialController::class, 'mediations']],
    ['POST', '/judicial/mediations', [JudicialController::class, 'createMediation']],
    ['POST', '/judicial/mediations/{id}/assign', [JudicialController::class, 'assignMediator']],
    ['POST', '/judicial/mediations/{id}/settle', [JudicialController::class, 'settleMediation']],
    ['GET', '/judicial/protests', [JudicialController::class, 'protests']],
    ['POST', '/judicial/protests', [JudicialController::class, 'createProtest']],
    ['POST', '/judicial/protests/{id}/review', [JudicialController::class, 'reviewProtest']],
    ['GET', '/judicial/recusals', [JudicialController::class, 'recusals']],
    ['POST', '/judicial/recusals', [JudicialController::class, 'createRecusal']],
    ['POST', '/judicial/recusals/{id}/decide', [JudicialController::class, 'decideRecusal']],
    ['GET', '/judicial/unwelcome', [JudicialController::class, 'unwelcome']],
    ['POST', '/judicial/unwelcome', [JudicialController::class, 'addUnwelcome']],
    ['DELETE', '/judicial/unwelcome/{id}', [JudicialController::class, 'removeUnwelcome']],
    ['POST', '/judicial/appeals/{id}/review', [JudicialController::class, 'reviewAppeal']],
    ['POST', '/judicial/hearings/{id}/record', [JudicialController::class, 'recordHearing']],
    ['POST', '/judicial/executions/{id}/complete', [JudicialController::class, 'completeExecution']],
    ['POST', '/judicial/executions/{id}/objections', [JudicialController::class, 'objection']],
    ['POST', '/judicial/objections/{id}/decide', [JudicialController::class, 'decideObjection']],
    ['POST', '/judicial/{id}/accept', [JudicialController::class, 'accept']],
    ['POST', '/judicial/{id}/panel', [JudicialController::class, 'panel']],
    ['POST', '/judicial/{id}/indict', [JudicialController::class, 'indict']],
    ['POST', '/judicial/{id}/service', [JudicialController::class, 'service']],
    ['POST', '/judicial/{id}/evidence/{evidenceId}/examine', [JudicialController::class, 'examineEvidence']],
    ['POST', '/judicial/{id}/evidence', [JudicialController::class, 'evidence']],
    ['POST', '/judicial/{id}/hearing', [JudicialController::class, 'hearing']],
    ['POST', '/judicial/{id}/trial', [JudicialController::class, 'trial']],
    ['POST', '/judicial/{id}/publish', [JudicialController::class, 'publish']],
    ['POST', '/judicial/{id}/waive-appeal', [JudicialController::class, 'waiveAppeal']],
    ['POST', '/judicial/{id}/appeal', [JudicialController::class, 'appeal']],
    ['POST', '/judicial/{id}/retrial', [JudicialController::class, 'retrial']],
    ['POST', '/judicial/{id}/execute', [JudicialController::class, 'execute']],
    ['POST', '/judicial/{id}/pardon', [JudicialController::class, 'pardon']],
    ['POST', '/judicial/{id}/close', [JudicialController::class, 'close']],
    ['GET', '/judicial/{id}', [JudicialController::class, 'show']],
    ['GET', '/judicial', [JudicialController::class, 'index']],
    ['POST', '/judicial', [JudicialController::class, 'store']],

    ['GET', '/discipline/appeals', [DisciplineController::class, 'appeals']],
    ['POST', '/discipline/appeals/{id}/review', [DisciplineController::class, 'reviewAppeal']],
    ['POST', '/discipline/{id}/investigate', [DisciplineController::class, 'investigate']],
    ['POST', '/discipline/{id}/hearing', [DisciplineController::class, 'hearing']],
    ['POST', '/discipline/{id}/decide', [DisciplineController::class, 'decide']],
    ['POST', '/discipline/{id}/close', [DisciplineController::class, 'close']],
    ['POST', '/discipline/{id}/appeal', [DisciplineController::class, 'appeal']],
    ['GET', '/discipline/{id}', [DisciplineController::class, 'show']],
    ['GET', '/discipline', [DisciplineController::class, 'index']],
    ['POST', '/discipline', [DisciplineController::class, 'store']],

    ['GET', '/audit/categories', [AuditController::class, 'categories']],
    ['POST', '/audit/prune', [AuditController::class, 'prune']],
    ['GET', '/audit', [AuditController::class, 'index']],

    ['GET', '/settings', [SettingsController::class, 'index']],
    ['PUT', '/settings/{key}', [SettingsController::class, 'update']],
];
