<?php
declare(strict_types=1);

namespace Shuheng\Controllers;

use Shuheng\Auth;
use Shuheng\Db;
use Shuheng\DomainException;
use Shuheng\Labels;
use Shuheng\Response;
use Shuheng\Sequence;
use Shuheng\Support;

/**
 * 文书与印章。上传后为草稿；可按密级与范围控制可见性；
 * 用印、归档、撤销均留痕。文件不入库，只存受控目录中的相对路径。
 */
final class DocumentsController extends Controller
{
    private const MAX_SIZE = 52428800;

    public function index(): Response
    {
        $member = $this->app->requireMember();
        [$page, $size] = Support::page($this->app->request->int('page', 1), $this->app->request->int('pageSize', 20));        $q = Support::str($this->app->request->query('q'));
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
        $document['stamps'] = Db::all('SELECT s.*, m.display_name AS applied_by FROM document_stamps s LEFT JOIN members m ON m.id = s.applied_by_member_id WHERE s.document_id = ? ORDER BY s.id', [$document['id']]);
        $document['can_edit'] = $this->canEdit($document, $member);
        $document['can_stamp'] = $this->canStamp($document, $member);
        Db::insert('document_access_logs', ['document_id' => $document['id'], 'member_id' => $member['id'], 'action' => '查看', 'created_at' => Support::now()]);
        return $this->ok($document);
    }

    public function store(): Response
    {
        $member = $this->app->requireMember();
        $file = $this->app->request->files['file'] ?? null;
        $data = $this->app->request->body;
        $title = Support::str($data['title'] ?? '');
        if (!$file || ($file['error'] ?? UPLOAD_ERR_NO_FILE) !== UPLOAD_ERR_OK) throw new DomainException('请选择要上传的文件。');
        if ((int) $file['size'] > self::MAX_SIZE) throw new DomainException('文件不得超过 50MB。');
        $original = Support::safeFileName((string) $file['name']);
        $ext = strtolower(pathinfo($original, PATHINFO_EXTENSION));
        if (!in_array($ext, ['pdf', 'doc', 'docx', 'png', 'jpg', 'jpeg', 'txt', 'md', 'xlsx', 'pptx'], true)) {
            throw new DomainException('不支持该文件类型。');
        }
        if ($title === '') $title = $original;
        $ownerId = !empty($data['ownerOrgUnitId']) ? (int) $data['ownerOrgUnitId'] : ($member['org_unit_id'] ? (int) $member['org_unit_id'] : null);
        if ($ownerId) $this->requireOrg($ownerId);
        $visibility = Support::str($data['visibility'] ?? 'All');
        if (!in_array($visibility, ['All', 'OrgUnit', 'Specific'], true)) $visibility = 'All';
        $classification = Support::str($data['classification'] ?? 'Internal');
        if (!in_array($classification, ['Public', 'Internal', 'Secret'], true)) $classification = 'Internal';
        if ($classification === 'Secret' && $visibility === 'All') {
            throw new DomainException('机密文书不得设为全员可见。');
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
            'visible_org_unit_ids' => $visibility === 'Specific' ? Support::str($data['visibleOrgUnitIds'] ?? '') : '',
            'visible_member_ids' => $visibility === 'Specific' ? Support::str($data['visibleMemberIds'] ?? '') : '',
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
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->canEdit($document, $member)) throw new \Shuheng\ForbiddenException('您无权修改该文书。');
        if ($document['status'] === 'Revoked') throw new DomainException('已撤销文书不能修改。');
        $data = $this->app->request->body;
        $status = Support::str($data['status'] ?? $document['status']);
        if ($status === 'Archived') {
            if ($document['status'] !== 'Effective') throw new DomainException('只有已生效文书可以归档。');
            Db::update('documents', ['status' => 'Archived'], 'id = ?', [$document['id']]);
            $this->app->audit('归档文书', 'document', $document['code']);
            return $this->ok(['ok' => true]);
        }
        if (!in_array($status, ['Draft', 'Effective'], true)) throw new DomainException('文书状态无效。');
        if ($status !== $document['status']) {
            throw new DomainException('文书生效必须通过用印，不能直接修改状态。');
        }
        $visibility = Support::str($data['visibility'] ?? $document['visibility']);
        if (!in_array($visibility, ['All', 'OrgUnit', 'Specific'], true)) throw new DomainException('可见范围无效。');
        Db::update('documents', [
            'title' => Support::str($data['title'] ?? $document['title']),
            'description' => Support::str($data['description'] ?? $document['description']),
            'visibility' => $visibility, 'version' => Support::str($data['version'] ?? $document['version']),
            'visible_org_unit_ids' => $visibility === 'Specific' ? Support::str($data['visibleOrgUnitIds'] ?? '') : '',
            'visible_member_ids' => $visibility === 'Specific' ? Support::str($data['visibleMemberIds'] ?? '') : '',
            'status' => $status, 'effective_at' => $status === 'Effective' && !$document['effective_at'] ? Support::now() : $document['effective_at'],
        ], 'id = ?', [$document['id']]);
        $this->app->audit('修改文书', 'document', $document['code']);
        return $this->ok(['ok' => true]);
    }

    public function revoke(string $id): Response
    {
        $member = $this->app->requireMember();
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->canEdit($document, $member)) throw new \Shuheng\ForbiddenException('您无权撤销该文书。');
        Db::update('documents', ['status' => 'Revoked'], 'id = ?', [$document['id']]);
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
        $document = $this->find('documents', (int) $id, '文书不存在。');
        if (!$this->canStamp($document, $member)) throw new \Shuheng\ForbiddenException('您无权为该文书用印。');
        $data = $this->app->request->body;
        $stampName = Support::str($data['stampName'] ?? '');
        if ($stampName === '') throw new DomainException('请填写印章名称。');
        $signature = trim(Support::str($data['signature'] ?? ''));
        if ($signature === '') throw new DomainException('用印必须同时提交承办人的电子签名。');
        Db::insert('document_stamps', [
            'document_id' => $document['id'], 'stamp_name' => $stampName,
            'image_path' => '', 'pos_x' => Support::int($data['posX'] ?? 0), 'pos_y' => Support::int($data['posY'] ?? 0),
            'page' => max(1, Support::int($data['page'] ?? 1, 1)), 'applied_by_member_id' => $member['id'],
            'signature' => $signature, 'created_at' => Support::now(),
        ]);
        if ($document['status'] === 'Draft') Db::update('documents', ['status' => 'Effective', 'effective_at' => Support::now()], 'id = ?', [$document['id']]);
        $this->app->audit('文书用印', 'document', $document['code']);
        return $this->ok(['ok' => true]);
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
        if ($document['status'] === 'Revoked') return false;
        return Auth::isAdmin((int) $member['id']) || ($document['owner_org_unit_id'] && Auth::canManage((int) $member['id'], (int) $document['owner_org_unit_id']));
    }

    private function listed(?string $list, int $id): bool
    {
        if (!$list || $id <= 0) return false;
        return in_array($id, array_map('intval', preg_split('/[,，\s]+/', $list) ?: []), true);
    }
}
