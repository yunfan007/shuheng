<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\OrgRules;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 文书与印章。上传后为草稿；可按密级与范围控制可见性；
 * 用印、归档、撤销均留痕。文件不入库，只存受控目录中的相对路径。
 *
 * 规则与 ASP.NET 版保持一致：仅现任会员可上传/修改/撤销；
 * 文书须归属本人所在机关或本人所辖机关；草稿不能直接生效，
 * 生效必须走用印；已生效与已归档文书的实质字段及可见范围冻结。
 */
final class DocumentsController extends Controller
{
    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));
        $q = Support::str($this->app->request->query('q'));
        $category = Support::str($this->app->request->query('category'));
        $where = ['1=1'];
        $params = [];
        if ($q !== '') { $where[] = '(d.title LIKE ? OR d.code LIKE ?)'; array_push($params, "%{$q}%", "%{$q}%"); }
        if ($category !== '') { $where[] = 'd.category = ?'; $params[] = $category; }
        $rows = Db::all(
            "SELECT d.*, o.name AS owner_org_unit, m.display_name AS uploader,
                    (SELECT COUNT(*) FROM document_stamps s WHERE s.document_id = d.id) AS stamps
             FROM documents d LEFT JOIN org_units o ON o.id = d.owner_org_unit_id LEFT JOIN members m ON m.id = d.uploader_id
             WHERE " . implode(' AND ', $where) . ' ORDER BY d.id DESC',
            $params
        );
        $visible = [];
        foreach ($rows as &$row) {
            if (!$this->isVisible($row, $member)) continue;
            $row['status_label'] = Labels::of($row['status']);
            $visible[] = $row;
        }
        $total = count($visible);
        $items = array_slice($visible, ($page - 1) * $size, $size);
        return $this->paged($items, $total, $page, $size);
    }

    public function show(string $id): Response
    {
        $member = $this->app->requireMember();
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->isVisible($document, $member)) throw new \Shuheng\ForbiddenException('您无权查看该文书。');
        $document['owner_org_unit'] = $this->orgName((int) $document['owner_org_unit_id']);
        $document['uploader'] = $this->memberName((int) $document['uploader_id']);
        $document['status_label'] = Labels::of($document['status']);
        $canViewSecurity = Auth::isAdmin((int) $member['id'])
            || (int) $document['uploader_id'] === (int) $member['id']
            || ($document['owner_org_unit_id'] && Auth::canManage((int) $member['id'], (int) $document['owner_org_unit_id']));
        $rawStamps = Db::all('SELECT id, stamp_name, pos_x, pos_y, page, applied_by_member_id, created_at
             FROM document_stamps WHERE document_id = ? ORDER BY id', [$document['id']]);
        $document['stamps'] = array_map(static function (array $stamp) use ($canViewSecurity): array {
            return [
                'id' => (int) $stamp['id'], 'stampName' => $stamp['stamp_name'],
                'posX' => (int) $stamp['pos_x'], 'posY' => (int) $stamp['pos_y'], 'page' => (int) $stamp['page'],
                'appliedByMemberId' => $canViewSecurity ? (int) $stamp['applied_by_member_id'] : null,
                // 当前只支持线下用印登记，不返回自填签名或虚假的验签结果。
                'signatureVerified' => false, 'createdAt' => $stamp['created_at'],
            ];
        }, $rawStamps);
        // 文件相对路径不应成为 API 数据；可见名单/哈希只给文书管理者，普通被授权读者不能枚举 ACL。
        unset($document['file_path']);
        if (!$canViewSecurity) {
            unset($document['visible_org_unit_ids'], $document['visible_member_ids'], $document['content_hash']);
        }
        $document['can_edit'] = $this->canEdit($document, $member);
        $document['can_stamp'] = $this->canStamp($document, $member);
        Db::insert('document_access_logs', ['document_id' => $document['id'], 'member_id' => $member['id'], 'action' => '查看', 'created_at' => Support::now()]);
        return $this->ok($document);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $file = $this->app->request->files['file'] ?? null;
        $data = $this->app->request->body;
        $title = trim(Support::str($data['title'] ?? ''));
        if (!$file || ($file['error'] ?? UPLOAD_ERR_NO_FILE) !== UPLOAD_ERR_OK) throw new DomainException('请选择要上传的文件。');
        if ((int) $file['size'] > Support::MAX_UPLOAD_BYTES) throw new DomainException('文件不得超过 50MB。');
        $original = Support::safeFileName((string) $file['name']);
        if (!Support::isAllowedUploadExtension($original)) {
            throw new DomainException('不支持该文件类型。');
        }
        if ($title === '') throw new DomainException('文书标题不可为空。');

        // 文书必须落到常设业务机关；普通会员与护航人员没有所属机关时，
        // 只能以管理员身份代管机关上传，不能凭空创建无归属文书。
        $ownerId = !empty($data['ownerOrgUnitId'])
            ? (int) $data['ownerOrgUnitId']
            : (int) ($member['org_unit_id'] ?? 0);
        if ($ownerId <= 0) throw new DomainException('请指定文书所属机关。');
        $owner = Db::one('SELECT * FROM org_units WHERE id = ?', [$ownerId]);
        if (!$owner || empty($owner['is_active'])) {
            throw new DomainException('文书所属机关不存在或已停用。');
        }
        if (OrgRules::isGovernanceBody((string) $owner['type'])) {
            throw new DomainException('大会、常委会与审计席不是日常文书机关；请选择常设业务机关。');
        }
        if ((int) ($member['org_unit_id'] ?? 0) !== $ownerId && !Auth::canManage((int) $member['id'], $ownerId)) {
            throw new \Shuheng\ForbiddenException('仅可向本机关或所辖机关提交文书。');
        }

        $classification = $this->enumField($data, 'classification', ['Public', 'Internal', 'Secret'], 'Internal', '密级');
        $visibility = $this->enumField($data, 'visibility', ['All', 'OrgUnit', 'Specific'], 'OrgUnit', '可见范围');
        if ($classification === 'Secret' && $visibility === 'All') {
            throw new DomainException('机密文书不得设为全员可见；请选择本机关或指定人员。');
        }
        $visibleOrgIds = '';
        $visibleMemberIds = '';
        if ($visibility === 'Specific') {
            $visibleOrgIds = $this->validateTargets(Support::str($data['visibleOrgUnitIds'] ?? ''), 'org');
            $visibleMemberIds = $this->validateTargets(Support::str($data['visibleMemberIds'] ?? ''), 'member');
            if ($visibleOrgIds === '' && $visibleMemberIds === '') {
                throw new DomainException('指定人员可见时，须填写可见会员或机关编号。');
            }
        }

        $dir = SHUHENG_UPLOAD . '/' . date('Y');
        if (!is_dir($dir)) mkdir($dir, 0775, true);
        $stored = date('Y') . '/' . bin2hex(random_bytes(8)) . '_' . $original;
        $target = SHUHENG_UPLOAD . '/' . $stored;
        if (!move_uploaded_file((string) $file['tmp_name'], $target)) {
            if (!@copy((string) $file['tmp_name'], $target)) throw new DomainException('文件保存失败。');
        }
        $code = Sequence::next('D', (int) date('Y'));
        $id = Db::insert('documents', [
            'code' => $code, 'title' => $title, 'category' => Support::str($data['category'] ?? ''),
            'classification' => $classification,
            'owner_org_unit_id' => $ownerId, 'uploader_id' => $member['id'], 'file_path' => $stored,
            'file_name' => $original, 'file_size' => (int) $file['size'], 'content_hash' => hash_file('sha256', $target),
            'version' => Support::str($data['version'] ?? '1.0'), 'status' => 'Draft', 'visibility' => $visibility,
            'visible_org_unit_ids' => $visibleOrgIds,
            'visible_member_ids' => $visibleMemberIds,
            'description' => Support::str($data['description'] ?? ''), 'effective_at' => null,
            'retention_until' => null, 'created_at' => Support::now(),
        ]);
        Db::insert('document_access_logs', ['document_id' => $id, 'member_id' => $member['id'], 'action' => '上传', 'created_at' => Support::now()]);
        $this->app->audit('上传文书', 'document', "{$code} {$title}");
        return $this->ok(['id' => $id, 'code' => $code], 201);
    }

    public function update(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->canEdit($document, $member)) throw new \Shuheng\ForbiddenException('您无权修改该文书。');
        if ($document['status'] === 'Revoked') {
            throw new DomainException('已撤销的文书不得修改或恢复；如需重新发布，应另拟新文书。');
        }

        $data = $this->app->request->body;
        $has = static fn (string $key): bool => array_key_exists($key, $data) && $data[$key] !== null;
        $currentStatus = (string) $document['status'];
        $requestedStatus = $has('status') ? trim(Support::str($data['status'])) : null;
        if ($requestedStatus === 'Revoked') {
            throw new DomainException('撤销文书请使用撤销操作，以保留撤销留痕。');
        }
        $willArchive = $requestedStatus === 'Archived' && $currentStatus === 'Effective';
        if ($requestedStatus !== null && $requestedStatus !== '' && $requestedStatus !== $currentStatus && !$willArchive) {
            throw new DomainException('文书状态不能在此直接修改：生效须用印，撤销须走撤销程序，归档须走归档程序。');
        }

        // 用印生效或归档后，标题、类别、版本与安全边界（密级、可见范围、名单）冻结；
        // 仅允许补充说明，避免先降密再借普通可见性扩散。
        $newTitle = $has('title') ? trim(Support::str($data['title'])) : (string) $document['title'];
        if ($newTitle === '') throw new DomainException('文书标题不可为空。');
        $newCategory = $has('category') ? Support::str($data['category']) : (string) $document['category'];
        $newVersion = $has('version') ? Support::str($data['version']) : (string) $document['version'];
        $newClassification = $this->enumField($data, 'classification', ['Public', 'Internal', 'Secret'],
            (string) $document['classification'], '密级');
        $newVisibility = $this->enumField($data, 'visibility', ['All', 'OrgUnit', 'Specific'],
            (string) $document['visibility'], '可见范围');

        // 仅在本次确实提交名单时校验新名单；历史名单中若有人注销或机关停用，
        // 不应因此阻断对说明等普通字段的修改，也不应悄悄删改原有名单。
        $newVisibleOrgIds = $has('visibleOrgUnitIds')
            ? $this->validateTargets(Support::str($data['visibleOrgUnitIds']), 'org')
            : (string) $document['visible_org_unit_ids'];
        $newVisibleMemberIds = $has('visibleMemberIds')
            ? $this->validateTargets(Support::str($data['visibleMemberIds']), 'member')
            : (string) $document['visible_member_ids'];
        if ($newVisibility !== 'Specific') {
            $newVisibleOrgIds = '';
            $newVisibleMemberIds = '';
        }

        if (in_array($currentStatus, ['Effective', 'Archived'], true)) {
            $substantiveChange = $newTitle !== (string) $document['title']
                || $newCategory !== (string) $document['category']
                || $newVersion !== (string) $document['version'];
            $securityChange = $newClassification !== (string) $document['classification']
                || $newVisibility !== (string) $document['visibility']
                || $newVisibleOrgIds !== (string) $document['visible_org_unit_ids']
                || $newVisibleMemberIds !== (string) $document['visible_member_ids'];
            if ($substantiveChange || $securityChange) {
                throw new DomainException('已生效文书之标题、类别、版本、密级与可见范围不得直接改写；如有变更，应另拟新版本并重新用印。');
            }
        }

        if ($newClassification === 'Secret' && $newVisibility === 'All') {
            throw new DomainException('机密文书不得设为全员可见；请选择本机关或指定人员。');
        }
        if ($newVisibility === 'Specific' && $newVisibleOrgIds === '' && $newVisibleMemberIds === '') {
            throw new DomainException('指定人员可见时，须填写可见会员或机关编号。');
        }

        Db::update('documents', [
            'title' => $newTitle,
            'category' => $newCategory,
            'classification' => $newClassification,
            'description' => $has('description') ? Support::str($data['description']) : (string) $document['description'],
            'visibility' => $newVisibility,
            'version' => $newVersion,
            'visible_org_unit_ids' => $newVisibleOrgIds,
            'visible_member_ids' => $newVisibleMemberIds,
            'status' => $willArchive ? 'Archived' : $currentStatus,
            'updated_at' => Support::now(),
        ], 'id = ?', [$document['id']]);
        $this->app->audit($willArchive ? '归档文书' : '修改文书', 'document', $document['code']);
        return $this->ok(['ok' => true]);
    }

    public function revoke(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->canEdit($document, $member)) throw new \Shuheng\ForbiddenException('您无权撤销该文书。');
        if ($document['status'] === 'Revoked') throw new DomainException('该文书已撤销，不能重复撤销。');
        if ($document['status'] === 'Archived') {
            throw new DomainException('已归档文书作为历史版本保存，不能再撤销。');
        }
        Db::update('documents', ['status' => 'Revoked', 'updated_at' => Support::now()], 'id = ?', [$document['id']]);
        $this->app->audit('撤销文书', 'document', $document['code']);
        return $this->ok(['ok' => true]);
    }

    public function download(string $id): Response
    {
        $member = $this->app->requireMember();
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->isVisible($document, $member)) throw new \Shuheng\ForbiddenException('您无权下载该文书。');
        $path = SHUHENG_UPLOAD . '/' . $document['file_path'];
        if (!is_file($path)) throw new \Shuheng\NotFoundException('文件已不存在。');
        Db::insert('document_access_logs', ['document_id' => $document['id'], 'member_id' => $member['id'], 'action' => '下载', 'created_at' => Support::now()]);
        return Response::file($path, $document['file_name'] ?: $document['title'], Support::detectMime($path));
    }

    public function stamp(string $id): Response
    {
        $member = $this->app->requireMember();
        $this->assertActive($member);
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->canStamp($document, $member)) throw new \Shuheng\ForbiddenException('您无权为该文书用印。');
        if (in_array($document['status'], ['Revoked', 'Archived'], true)) {
            throw new DomainException('已撤销或已归档的文书不得用印。');
        }
        $data = $this->app->request->body;
        $stampName = trim(Support::str($data['stampName'] ?? ''));
        if ($stampName === '') throw new DomainException('请填写印章名称。');
        if (trim(Support::str($data['signature'] ?? '')) !== '') {
            throw new DomainException('当前仅支持线下用印登记，不接受自填签名；电子签章验签尚未接入。');
        }
        $page = max(1, Support::int($data['page'] ?? 1, 1));
        Db::insert('document_stamps', [
            'document_id' => $document['id'], 'stamp_name' => $stampName,
            'image_path' => '', 'pos_x' => Support::int($data['posX'] ?? 0), 'pos_y' => Support::int($data['posY'] ?? 0),
            'page' => $page, 'applied_by_member_id' => $member['id'],
            // 旧字段保留兼容，但线下登记不得写入自填签名。
            'signature' => '', 'created_at' => Support::now(),
        ]);
        Db::update('documents', [
            'status' => 'Effective',
            'effective_at' => $document['effective_at'] ?: Support::now(),
            'updated_at' => Support::now(),
        ], 'id = ?', [$document['id']]);
        $this->app->audit('文书线下用印登记', 'document', "{$document['code']} 加盖「{$stampName}」于第 {$page} 页（未进行电子签章验签）");
        return $this->ok(['ok' => true, 'mode' => 'OfflineStampRegistration', 'electronicSignatureVerified' => false]);
    }

    private function isVisible(array $document, array $member): bool
    {
        if (Auth::isAdmin((int) $member['id']) || (int) $document['uploader_id'] === (int) $member['id']) return true;
        if ($document['owner_org_unit_id'] && Auth::canManage((int) $member['id'], (int) $document['owner_org_unit_id'])) return true;
        if ($document['status'] === 'Draft') return false;
        // 机密文书不再按“公开”范围扩散：仅允许归属机关成员、指定人员与已通过上述校验的管理者。
        if ($document['classification'] === 'Secret') {
            if ($document['visibility'] === 'Specific') {
                return $this->listed($document['visible_member_ids'], (int) $member['id'])
                    || ($member['org_unit_id'] && $this->listed($document['visible_org_unit_ids'], (int) $member['org_unit_id']));
            }
            return $document['owner_org_unit_id'] && (int) $member['org_unit_id'] === (int) $document['owner_org_unit_id'];
        }
        return match ($document['visibility']) {
            'All' => true,
            'OrgUnit' => $document['owner_org_unit_id'] && (int) $member['org_unit_id'] === (int) $document['owner_org_unit_id'],
            'Specific' => $this->listed($document['visible_member_ids'], (int) $member['id'])
                || ($member['org_unit_id'] && $this->listed($document['visible_org_unit_ids'], (int) $member['org_unit_id'])),
            default => false,
        };
    }

    private function canEdit(array $document, array $member): bool
    {
        return Auth::isAdmin((int) $member['id']) || (int) $document['uploader_id'] === (int) $member['id']
            || ($document['owner_org_unit_id'] && Auth::canManage((int) $member['id'], (int) $document['owner_org_unit_id']));
    }

    private function canStamp(array $document, array $member): bool
    {
        if (in_array($document['status'], ['Revoked', 'Archived'], true)) return false;
        // 电子签章验签尚未接入；仅会长/副会长等受控授权可登记线下用印。
        return Auth::isBureau((int) $member['id']);
    }

    private function listed(?string $list, int $id): bool
    {
        if (!$list || $id <= 0) return false;
        return in_array($id, array_map('intval', preg_split('/[,，\s]+/', $list) ?: []), true);
    }

    /**
     * 读取并严格校验枚举字段。空值或缺省取默认值；拼写错误不得静默降级，
     * 否则一次误写就可能把机密文书降为公开。
     */
    private function enumField(array $data, string $key, array $allowed, string $fallback, string $label): string
    {
        $raw = $data[$key] ?? null;
        if ($raw === null || trim((string) $raw) === '') return $fallback;
        $value = trim((string) $raw);
        if (!in_array($value, $allowed, true)) throw new DomainException("{$label}取值无效。");
        return $value;
    }

    /**
     * 规范化并校验可见机关/会员编号列表，返回去重后的逗号分隔串。
     * 任意非法编号、停用机关或已注销会员都会整体拒绝，不做静默忽略。
     */
    private function validateTargets(string $csv, string $kind): string
    {
        $csv = trim($csv);
        if ($csv === '') return '';
        $tokens = preg_split('/[,，\s]+/', $csv) ?: [];
        $ids = [];
        foreach ($tokens as $token) {
            if ($token === '') continue;
            if (!ctype_digit($token) || (int) $token <= 0) {
                throw new DomainException($kind === 'org' ? '机关编号应为正整数。' : '会员编号应为正整数。');
            }
            $ids[(int) $token] = true;
        }
        if (!$ids) return '';
        $ids = array_keys($ids);
        sort($ids);
        $placeholders = implode(',', array_fill(0, count($ids), '?'));
        if ($kind === 'org') {
            $found = (int) Db::val("SELECT COUNT(*) FROM org_units WHERE is_active = 1 AND id IN ({$placeholders})", $ids);
            if ($found !== count($ids)) throw new DomainException('可见机关中有不存在或已停用的机关。');
        } else {
            $found = (int) Db::val("SELECT COUNT(*) FROM members WHERE status != 'Deleted' AND id IN ({$placeholders})", $ids);
            if ($found !== count($ids)) throw new DomainException('可见会员中有不存在或已注销的会员。');
        }
        return implode(',', $ids);
    }
}
