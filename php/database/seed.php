<?php
declare(strict_types=1);

use Shuheng\Support;
use Shuheng\BookNumberRules;

/**
 * 首次初始化数据。原则：
 * 1. 制度原文不入库，只把“可以办的事”做成可配置事项；
 * 2. 全体会员大会非常设，以线上全员投票行使选举、驳回、创制、协赞四权；
 * 3. 普通会员与护航人员不加入机关；只有机构成员才落入机关；
 * 4. 中央工作局固定两席，常委会最多五席，审计席固定两席。
 */
function seed_database(PDO $pdo): void
{
    // 先校验初始口令再写入任何数据，避免在缺少环境变量时留下半初始化数据库。
    $password = getenv('SHUHENG_FOUNDER_PASSWORD');
    if (!is_string($password) || trim($password) === '') {
        throw new RuntimeException('首次初始化须设置环境变量 SHUHENG_FOUNDER_PASSWORD（至少 12 位独立强口令）；仓库不提供内置默认口令。');
    }
    if (strlen($password) < 12) {
        throw new RuntimeException('环境变量 SHUHENG_FOUNDER_PASSWORD 至少 12 位；仓库不提供内置默认口令。');
    }
    $demo = defined('SHUHENG_SEED_DEMO') && SHUHENG_SEED_DEMO;

    $now = Support::now();
    $insert = static function (string $table, array $data) use ($pdo): int {
        // `order` 等 SQLite 保留字必须加引号；这里与 Db::insert 保持同一规则。
        $reserved = ['order', 'group', 'index', 'table', 'key', 'value', 'type', 'status', 'level', 'rank', 'action'];
        $columns = array_keys($data);
        $quoted = array_map(static fn (string $column): string => in_array($column, $reserved, true) ? '"' . $column . '"' : $column, $columns);
        $sql = 'INSERT INTO ' . $table . ' (' . implode(',', $quoted) . ') VALUES ('
            . implode(',', array_fill(0, count($columns), '?')) . ')';
        $pdo->prepare($sql)->execute(array_values($data));
        return (int) $pdo->lastInsertId();
    };

    $units = [];
    $addUnit = static function (array $data) use (&$units, $insert): int {
        $id = $insert('org_units', $data + [
            'short_name' => '', 'description' => '', 'level' => 1, 'sort_order' => 0,
            'is_active' => 1, 'seat_limit' => null, 'seat_policy' => 'Unlimited',
            'selection_mode' => 'Appointed', 'term_months' => null, 'max_consecutive_terms' => null,
            'seat_role_codes' => '', 'created_at' => Support::now(),
        ]);
        $units[$data['code']] = $id;
        return $id;
    };

    $assembly = $addUnit([
        'name' => '全体会员大会', 'short_name' => '大会', 'code' => 'ASSEMBLY', 'type' => 'Assembly',
        'description' => '由全体会员组成之最高议事机关，非常设；以线上全员投票行使选举、驳回、创制与协赞四权。',
        'level' => 1, 'sort_order' => 0,
    ]);
    $standing = $addUnit([
        'name' => '全体会员大会常务机构', 'short_name' => '常委会', 'code' => 'ASSEMBLY_STANDING',
        'type' => 'StandingCommittee', 'level' => 1, 'sort_order' => 1,
        'description' => '由全体会员大会选举产生之常务机构，非常设行政层级；成员不超过五人，每届任期三个月，最多连任四届。',
        'seat_limit' => 5, 'seat_policy' => 'Max', 'selection_mode' => 'Elected',
        'term_months' => 3, 'max_consecutive_terms' => 4, 'seat_role_codes' => 'STANDING_COMMITTEE_MEMBER',
    ]);
    $bureau = $addUnit([
        'name' => '中央工作局', 'short_name' => '工作局', 'code' => 'BUREAU', 'type' => 'Bureau',
        'level' => 1, 'sort_order' => 2,
        'description' => '统管行政、立法、定税与赦免，为俱乐部最高行政机关。由会长、副会长二人组成，席位固定，不得增补或裁撤。',
        'seat_limit' => 2, 'seat_policy' => 'Fixed', 'selection_mode' => 'Succession',
        'seat_role_codes' => 'FOUNDER,VICE_FOUNDER',
    ]);
    $committee = $addUnit([
        'name' => '中央工作委员会', 'short_name' => '工委会', 'code' => 'COMMITTEE', 'type' => 'Committee',
        'level' => 1, 'sort_order' => 3,
        'description' => '掌管司法、公诉、抗诉与执法，并办理会籍、考试与认证。',
    ]);
    $secretariat = $addUnit([
        'name' => '中央秘书处', 'short_name' => '秘书处', 'code' => 'SECRETARIAT', 'type' => 'Secretariat',
        'level' => 1, 'sort_order' => 4,
        'description' => '收集民意、编定书籍号、管理文书档案与平台权限。',
    ]);
    $audit = $addUnit([
        'name' => '审计席', 'short_name' => '审计', 'code' => 'AUDIT_BOARD', 'type' => 'AuditBoard',
        'level' => 1, 'sort_order' => 5,
        'description' => '由全体会员大会选举产生之独立审计机构；审计员二人，每届任期一年，最多连任二届。',
        'seat_limit' => 2, 'seat_policy' => 'Fixed', 'selection_mode' => 'Elected',
        'term_months' => 12, 'max_consecutive_terms' => 2, 'seat_role_codes' => 'AUDITOR',
    ]);
    $addUnit([
        'name' => '中央工作局办公室', 'short_name' => '工作局办公室', 'code' => 'BUREAU_OFFICE',
        'type' => 'Department', 'parent_id' => $bureau, 'level' => 2, 'sort_order' => 6,
        'description' => '承办工作局日常事务、会务与文书；办公室人员不占工作局合议席位。',
    ]);
    $arts = $addUnit([
        'name' => '文艺工作团', 'short_name' => '文工团', 'code' => 'ARTS_CORPS', 'type' => 'Corps',
        'parent_id' => $bureau, 'level' => 2, 'sort_order' => 7,
        'description' => '文艺创作、出版与相关任务。',
    ]);
    $tech = $addUnit([
        'name' => '科技工作团', 'short_name' => '科工团', 'code' => 'TECH_CORPS', 'type' => 'Corps',
        'parent_id' => $bureau, 'level' => 2, 'sort_order' => 8,
        'description' => '技术标准、工具链、科技项目与考试命题。',
    ]);
    $agency = $addUnit([
        'name' => '文艺工作团中国通史编辑工作特别公署', 'short_name' => '通史编辑公署', 'code' => 'HISTORY_AGENCY',
        'type' => 'Agency', 'parent_id' => $arts, 'level' => 3, 'sort_order' => 9,
        'description' => '依纲要第十七章设立之常设半分离机构，办理《中国通史》编辑事务。',
    ]);
    $addUnit([
        'name' => '排版事务处', 'short_name' => '排版处', 'code' => 'TYPESETTING', 'type' => 'Department',
        'parent_id' => $tech, 'level' => 3, 'sort_order' => 10,
        'description' => '承办排版人员认证之考务与源文件校订。',
    ]);
    $operations = $addUnit([
        'name' => '平台运营部', 'short_name' => '运营部', 'code' => 'OPERATIONS', 'type' => 'Department',
        'parent_id' => $secretariat, 'level' => 2, 'sort_order' => 11,
        'description' => '数字平台之承建、运营与安全。',
    ]);

    $roles = [];
    $addRole = static function (string $code, string $name, int $rank, bool $admin, string $description) use (&$roles, $insert): int {
        $roles[$code] = $insert('roles', [
            'code' => $code, 'name' => $name, 'description' => $description,
            'rank' => $rank, 'is_administrative' => $admin ? 1 : 0, 'created_at' => Support::now(),
        ]);
        return $roles[$code];
    };
    $addRole('FOUNDER', '会长', 100, true, '终身在位，总揽全局，指定继承人。');
    $addRole('VICE_FOUNDER', '副会长', 95, true, '会同会长审议重大事项。');
    $addRole('BUREAU_STAFF', '工作局秘书', 65, true, '办理工作局日常会务、文书与协调；不占工作局合议席位。');
    $addRole('STANDING_COMMITTEE_MEMBER', '常务委员', 90, true, '全体会员大会常务机构成员，由大会选举产生，每届三个月。');
    $addRole('COMMITTEE_MEMBER', '中央工作委员会委员', 80, true, '行使司法、公诉、抗诉与执法之职。');
    $addRole('SECRETARY', '中央秘书处秘书', 70, true, '文书、档案、书籍号与平台权限之经办。');
    $addRole('CORPS_LEADER', '工作团团长', 75, true, '本团业务、项目与人员之统筹。');
    $addRole('AGENCY_DIRECTOR', '公署主任', 70, true, '公署自治范围内事项之决定与签署。');
    $addRole('AUDITOR', '审计员', 50, false, '独立查账，中枢须限期答复。');
    $addRole('MEMBER', '会员', 10, false, '享有纲要所定之基本权利。');

    $hash = Support::hashPassword($password);
    $members = [];
    $addMember = static function (string $handle, string $name, string $email, ?string $orgCode, string $category, bool $founder = false) use (&$members, $units, $insert, $hash): int {
        $id = $insert('members', [
            'handle' => $handle, 'nickname' => $handle, 'display_name' => $name, 'email' => $email,
            'password_hash' => $hash, 'org_unit_id' => $orgCode ? $units[$orgCode] : null,
            'category' => $category, 'status' => 'Active', 'is_founder' => $founder ? 1 : 0,
            // 会长只能用部署时注入的独立口令完成首次登录，成功改密后才解除首登限制。
            'totp_secret' => '', 'totp_enabled' => 0, 'force_password_change' => $founder ? 1 : 0,
            'contact' => $email, 'joined_at' => Support::beforeMonths(18), 'created_at' => Support::beforeMonths(18),
        ]);
        $members[$handle] = $id;
        return $id;
    };
    $addMember('founder', '会长', 'founder@example.org', 'BUREAU', 'Institutional', true);
    // 生产初始化只建立会长；其余示例会员、事项和业务记录必须由开发者显式开启，
    // 避免把可猜的演示账号及假数据带入运营库。演示模式仍沿用环境注入的独立口令，
    // 代码和仓库不保存任何演示口令。
    if ($demo) {
        $addMember('vice', '副会长', 'vice@example.org', 'BUREAU', 'Institutional');
        $addMember('bureau', '局务秘书', 'bureau@example.org', 'BUREAU_OFFICE', 'Institutional');
        $addMember('judge', '工委会委员', 'judge@example.org', 'COMMITTEE', 'Institutional');
        $addMember('secretary', '秘书处秘书', 'secretary@example.org', 'SECRETARIAT', 'Institutional');
        $addMember('arts', '文工团团长', 'arts@example.org', 'ARTS_CORPS', 'Institutional');
        $addMember('tech', '科工团团长', 'tech@example.org', 'TECH_CORPS', 'Institutional');
        $addMember('auditor', '审计员', 'auditor@example.org', 'AUDIT_BOARD', 'Institutional');
        $addMember('member', '会员甲', 'member@example.org', null, 'Client');
        $addMember('escort', '护航甲', 'escort@example.org', null, 'Escort');
    }

    $appoint = static function (string $handle, string $roleCode, ?string $orgCode, string $note = '') use ($members, $roles, $units, $insert): void {
        $insert('appointments', [
            'member_id' => $members[$handle], 'role_id' => $roles[$roleCode],
            'org_unit_id' => $orgCode ? $units[$orgCode] : null,
            'appointed_by_member_id' => null, 'start_at' => Support::now(), 'end_at' => null,
            'term_no' => 1, 'revoked_at' => null, 'note' => $note, 'created_at' => Support::now(),
        ]);
    };
    $appoint('founder', 'FOUNDER', 'BUREAU', '首任');
    if ($demo) {
        $appoint('vice', 'VICE_FOUNDER', 'BUREAU');
        $appoint('bureau', 'BUREAU_STAFF', 'BUREAU_OFFICE');
        $appoint('judge', 'COMMITTEE_MEMBER', 'COMMITTEE');
        $appoint('secretary', 'SECRETARY', 'SECRETARIAT');
        $appoint('arts', 'CORPS_LEADER', 'ARTS_CORPS');
        $appoint('tech', 'CORPS_LEADER', 'TECH_CORPS');
        $appoint('auditor', 'AUDITOR', 'AUDIT_BOARD');
        $appoint('member', 'MEMBER', null);
        $appoint('escort', 'MEMBER', null);
    }

    // ---- 通用事项类型：24 类，覆盖证件、财务、文书、出版、安全、组织、平台 ----
    $matterTypes = [
        ['MB-CARD', '会员证件申领', '会员与证件', '依会员与证件章，申领或换发会员证；逐级核验后出证。', [['kind', '证件类型', 'select', true, true, ['会员证', '工作证', '特别通行证']], ['reason', '申领事由', 'textarea', true], ['photoNote', '照片说明', 'text', false]], 'MB', 7, 'TargetChain', 0, null, 'MEM', false, 1],
        ['MB-PROOF', '会员关系证明', '会员与证件', '开具在册、职务、会龄等证明，供对外使用。', [['purpose', '证明用途', 'text', true, true], ['items', '需证明事项', 'textarea', true]], 'MBP', 3, 'TargetChain', 0, null, 'PROOF', false, 2],
        ['MB-CHANGE', '会籍变更备案', '会员与证件', '机关调动、称谓变更、联系方式变更等备案。', [['changeType', '变更类型', 'select', true, true, ['机关调动', '称谓变更', '联系方式变更', '其它']], ['detail', '变更内容', 'textarea', true]], 'MBC', 5, 'Auto', 0, null, null, false, 3],
        ['FIN-RECEIPT', '收费票据开具', '财务与收费', '会费、工本费、违约金等收款后开具票据，票号自动生成。', [['payer', '缴款人', 'text', true, true], ['item', '收费项目', 'text', true], ['amount', '金额（元）', 'money', true], ['period', '所属期间', 'text', false]], 'FIN', 3, 'Auto', 0, null, 'RCPT', false, 4],
        ['FIN-REFUND', '退费申请', '财务与收费', '多缴、错缴或事项取消后的退费。', [['receiptNo', '原票据号', 'text', true, true], ['amount', '退费金额（元）', 'money', true], ['reason', '退费理由', 'textarea', true]], 'REF', 10, 'TargetChain', 0, null, null, false, 5],
        ['FIN-BUDGET', '预算调整备案', '财务与收费', '机关预算科目间调剂或追加，报工作局备案。', [['orgUnit', '机关', 'text', true], ['fromItem', '调出科目', 'text', true], ['toItem', '调入科目', 'text', true, true], ['amount', '金额（元）', 'money', true], ['reason', '理由', 'textarea', true]], 'BUD', 7, 'TargetChain', 0, null, null, false, 6],
        ['DOC-SEAL', '用印申请', '文书与档案', '文书、证明、协议等用印；批准后由秘书处加盖并留痕。', [['docName', '文书名称', 'text', true, true], ['copies', '份数', 'number', true], ['seal', '印章', 'select', true, false, ['会印', '工作局印', '秘书处印', '公署印']], ['purpose', '用途', 'textarea', true]], 'SEAL', 2, 'TargetChain', 0, null, null, true, 7],
        ['DOC-ARCHIVE', '档案借阅', '文书与档案', '借阅归档文书，须注明档号、用途与归还日期。', [['archiveNo', '档号', 'text', true, true], ['purpose', '借阅用途', 'textarea', true], ['returnDate', '拟归还日期', 'date', true]], 'ARC', 3, 'TargetChain', 0, null, null, false, 8],
        ['DOC-DELIVER', '文书送达', '文书与档案', '向会员或外部单位送达文书，登记送达方式与凭证。', [['receiver', '受送达人', 'text', true, true], ['docName', '文书名称', 'text', true], ['method', '送达方式', 'select', true, false, ['站内送达', '电子邮件', '邮寄', '当面签收']], ['address', '地址/邮箱', 'text', false]], 'DLV', 2, 'Auto', 0, null, null, false, 9],
        ['DOC-COPY', '文书副本申领', '文书与档案', '申领已公布文书的副本或摘录，按份收取工本费。', [['docName', '文书名称', 'text', true, true], ['copies', '份数', 'number', true], ['purpose', '用途', 'text', false]], 'COPY', 3, 'Auto', 5, '每份 5 元工本费，办结前缴纳。', null, false, 10],
        ['PUB-PRINT', '出版印行备案', '对外与出版', '书籍、期刊印行前备案，登记书籍号、印数与承印方。', [['bookName', '书名', 'text', true, true], ['bookNumber', '书籍号', 'text', true], ['copies', '印数', 'number', true], ['printer', '承印方', 'text', true]], 'PUB', 10, 'TargetChain', 0, null, null, true, 11],
        ['PUB-AD', '广告刊布申请', '对外与出版', '在会内出版物或平台刊布广告，审查内容与载体。', [['advertiser', '广告主', 'text', true, true], ['content', '广告内容', 'textarea', true], ['medium', '载体', 'select', true, false, ['会刊', '网站', '社交媒体', '线下活动']], ['period', '刊布期间', 'text', true]], 'AD', 5, 'TargetChain', 50, '刊布审查费 50 元。', null, true, 12],
        ['PUB-COOP', '对外合作协议', '对外与出版', '与外部机构签订合作协议，明确事项、期限与金额。', [['partner', '对方机构', 'text', true, true], ['subject', '合作事项', 'textarea', true], ['term', '期限', 'text', true], ['amount', '涉及金额（元）', 'money', false]], 'COOP', 15, 'TargetChain', 0, null, null, true, 13],
        ['PUB-GOV', '配合政府事务备案', '对外与出版', '依配合政府章，登记来文机关、事项与办理时限。', [['agency', '来文机关', 'text', true, true], ['subject', '事项', 'textarea', true], ['deadline', '要求时限', 'date', false], ['handler', '承办人', 'text', true]], 'GOV', 5, 'Auto', 0, null, null, true, 14],
        ['SEC-EMERG', '紧急状态宣布', '安全与应急', '遇重大事故、灾害或安全威胁时宣布紧急状态并采取必要措施。', [['reason', '事由', 'textarea', true, true], ['scope', '适用范围', 'text', true], ['period', '期限', 'text', true], ['measures', '措施', 'textarea', true]], 'EMG', 1, 'TargetChain', 0, null, null, false, 15],
        ['SEC-INCIDENT', '事故报告', '安全与应急', '事故发生后即时报告，登记经过、损失与先期处置。', [['occurredAt', '发生时间', 'date', true, true], ['place', '地点', 'text', true], ['process', '经过', 'textarea', true], ['loss', '损失', 'textarea', true], ['action', '先期处置', 'textarea', true]], 'INC', 1, 'Auto', 0, null, null, true, 16],
        ['ORG-ESTABLISH', '机关设立与变更', '组织与清算', '设立机关、调整层级或变更职责，报上级批准。', [['name', '机关名称', 'text', true, true], ['type', '机关类型', 'select', true, false, ['工作局', '工作委员会', '秘书处', '工作团', '特别公署', '部门', '分支机构']], ['parent', '上级机关', 'text', true], ['duty', '职责', 'textarea', true]], 'ORG', 10, 'TargetChain', 0, null, null, false, 17],
        ['ORG-CORPS', '专项工作团组建', '组织与清算', '为专项任务组建临时工作团，明确任务、人数与期限。', [['name', '工作团名称', 'text', true, true], ['mission', '任务', 'textarea', true], ['headcount', '人数', 'number', true], ['term', '存续期限', 'text', true]], 'CORPS', 7, 'TargetChain', 0, null, null, false, 18],
        ['ORG-TERMINATE', '机构终止与清算', '组织与清算', '机构撤销、合并或终止，登记资产处置与债务清偿。', [['orgUnit', '机构', 'text', true, true], ['reason', '终止理由', 'textarea', true], ['assets', '资产处置', 'textarea', true], ['debts', '债务清偿', 'textarea', true]], 'TERM', 30, 'TargetChain', 0, null, null, true, 19],
        ['PLT-ACCESS', '数字平台接入', '平台与数字', '外部系统或工具申请接入平台，登记用途、数据范围与责任人。', [['system', '系统名称', 'text', true, true], ['purpose', '用途', 'textarea', true], ['dataScope', '数据范围', 'textarea', true], ['owner', '责任人', 'text', true]], 'PLT', 5, 'TargetChain', 0, null, null, false, 20],
        ['PLT-DATA', '数据导出与更正', '平台与数字', '导出本人或本机关数据，或申请更正错误记录。', [['dataType', '数据类别', 'select', true, true, ['会员信息', '表决记录', '财务记录', '文书档案', '其它']], ['purpose', '用途', 'textarea', true], ['detail', '范围或更正内容', 'textarea', true]], 'DATA', 3, 'TargetChain', 0, null, null, false, 21],
        ['PLT-LOGO', '标识使用许可', '平台与数字', '申请在活动、出版物或外部渠道使用俱乐部标识。', [['user', '使用人/单位', 'text', true, true], ['scene', '使用场景', 'textarea', true], ['term', '使用期限', 'text', true]], 'LOGO', 5, 'TargetChain', 0, null, 'LOGO', false, 22],
        ['PLT-TRAIN', '培训报名', '平台与数字', '会内培训与讲座报名，按人收取材料费。', [['course', '课程', 'text', true, true], ['session', '期次', 'text', true], ['name', '参加人', 'text', true], ['contact', '联系方式', 'text', true]], 'TRN', 2, 'Auto', 20, '材料费 20 元/人。', 'TRN', false, 23],
        ['PLT-ISSUE', '平台故障报告', '平台与数字', '报告平台功能异常、数据错误或访问故障。', [['symptom', '现象', 'textarea', true, true], ['impact', '影响范围', 'text', true], ['occurredAt', '发生时间', 'date', true]], 'ISS', 1, 'Auto', 0, null, null, false, 24],
    ];
    foreach ($matterTypes as $type) {
        [$code, $name, $category, $description, $fields, $prefix, $sla, $mode, $fee, $feeNote, $cert, $attachment, $sort] = $type;
        $schema = [];
        foreach ($fields as $field) {
            $item = ['key' => $field[0], 'label' => $field[1], 'type' => $field[2], 'required' => $field[3]];
            if (!empty($field[4])) $item['title'] = true;
            if (!empty($field[5])) $item['options'] = $field[5];
            $schema[] = $item;
        }
        $insert('matter_types', [
            'code' => $code, 'name' => $name, 'category' => $category, 'description' => $description,
            'form_schema' => Support::encodeJson($schema), 'number_prefix' => $prefix,
            'sla_days' => $sla, 'approval_mode' => $mode, 'approver_role_code' => null,
            'fee_amount' => $fee, 'fee_note' => $feeNote, 'certificate_prefix' => $cert,
            'requires_attachment' => $attachment ? 1 : 0, 'is_active' => 1, 'sort_order' => $sort,
            'created_at' => $now,
        ]);
    }

    // ---- 书籍号代码表 ----
    foreach ([[5, '英文', '以英文书写者'], [6, '繁体中文', '以繁体字书写之现代中文'], [7, '葡萄牙文', '以葡萄牙文书写者'], [8, '简体中文文言文', '以简体字书写之文言文'], [9, '简体中文白话文', '以简体字书写之现代白话文']] as $row) {
        $insert('code_table_entries', ['table_type' => 'Language', 'code' => $row[0], 'label' => $row[1], 'description' => $row[2], 'is_active' => 1, 'created_at' => $now]);
    }
    foreach ([[15, '技术性文档', '规范、标准、手册、说明等技术文件'], [59, '篇幅较短之单篇文章', '独立成篇而篇幅较短者'], [17, '篇幅中长之单篇文章', '独立成篇而篇幅中等以上者'], [27, '综合文集', '题材不限之合集'], [61, '专题文集', '围绕单一主题之合集'], [42, '丛书', '同一系列之多册出版物']] as $row) {
        $insert('code_table_entries', ['table_type' => 'Content', 'code' => $row[0], 'label' => $row[1], 'description' => $row[2], 'is_active' => 1, 'created_at' => $now]);
    }

    // ---- 排版人员认证 ----
    $certId = $insert('certifications', [
        'code' => 'TYPESET', 'name' => '排版人员认证', 'category' => 'Typesetting',
        'basis' => '令字〔2026〕第004号', 'description' => '俱乐部就排版、源文件校订与出版物格式等技术工作所发之能力证明。',
        'is_active' => 1, 'created_at' => $now,
    ]);
    foreach ([[1, '初级', '', 36, 96], [2, '中级', '初级', 36, 110], [3, '高级', '中级', 36, 128]] as $level) {
        $insert('certification_levels', ['certification_id' => $certId, 'name' => $level[1], 'rank' => $level[0], 'prerequisite_level' => $level[2], 'valid_months' => $level[3], 'pass_score' => $level[4], 'created_at' => $now]);
    }
    foreach ([['DRT 与 Dtex 基础', '版式模型、源文件结构与编译流程。'], ['LaTeX 专项', '宏包、模板、交叉引用与书版排版。']] as $subject) {
        $insert('certification_subjects', ['certification_id' => $certId, 'name' => $subject[0], 'description' => $subject[1], 'created_at' => $now]);
    }

    if ($demo) {
    // ---- 事项演示 ----
    $cardType = (int) $pdo->query("SELECT id FROM matter_types WHERE code='MB-CARD'")->fetchColumn();
    $issueType = (int) $pdo->query("SELECT id FROM matter_types WHERE code='PLT-ISSUE'")->fetchColumn();
    $cardId = $insert('matters', [
        'code' => 'MB-2026-0001', 'matter_type_id' => $cardType, 'title' => '会员证',
        'applicant_id' => $members['member'], 'org_unit_id' => $tech,
        'form_data' => '{"kind":"会员证","reason":"参加对外活动需出示会内证件","photoNote":""}',
        'status' => 'Submitted', 'current_step' => 1, 'submitted_at' => $now,
        'deadline' => Support::afterDays(7), 'fee_amount' => 0, 'fee_status' => 'NotRequired',
        'created_at' => $now,
    ]);
    foreach ([$tech, $bureau, $committee] as $i => $unitId) {
        $insert('matter_steps', ['matter_id' => $cardId, 'order' => $i + 1, 'org_unit_id' => $unitId, 'role_code' => null, 'decision' => 'Pending', 'created_at' => $now]);
    }
    $insert('matter_events', ['matter_id' => $cardId, 'action' => 'submitted', 'detail' => '提交会员证件申领，办理机关 科技工作团', 'by_member_id' => $members['member'], 'created_at' => $now]);

    $issueId = $insert('matters', [
        'code' => 'ISS-2026-0001', 'matter_type_id' => $issueType, 'title' => '文书列表偶发空白',
        'applicant_id' => $members['secretary'], 'org_unit_id' => $operations,
        'form_data' => '{"symptom":"文书列表在筛选后偶发空白，刷新后恢复","impact":"仅影响展示，不影响数据","occurredAt":"2026-12-10"}',
        'status' => 'Approved', 'current_step' => 0, 'submitted_at' => Support::afterDays(-1),
        'deadline' => Support::afterDays(1), 'fee_amount' => 0, 'fee_status' => 'NotRequired', 'created_at' => $now,
    ]);
    $insert('matter_events', ['matter_id' => $issueId, 'action' => 'submitted', 'detail' => '提交平台故障报告', 'by_member_id' => $members['secretary'], 'created_at' => $now]);

    // ---- 协赞表决 ----
    $voteId = $insert('votes', [
        'title' => '关于调整 2027 年度会费与收费项目之协赞',
        'description' => '依议事规则，就 2027 年度会费标准及新增收费项目提请全体会员大会协赞。',
        'type' => 'Assent', 'status' => 'Active', 'is_anonymous' => 0, 'threshold' => 'SimpleMajority',
        'scope' => 'AllMembers', 'org_unit_id' => null, 'role_code' => '', 'quorum_ratio' => 0,
        'initiated_by_member_id' => $members['bureau'], 'deadline' => Support::afterDays(5),
        'related_type' => 'matter_type', 'related_id' => null,
        'total_eligible' => (int) $pdo->query("SELECT COUNT(*) FROM members WHERE status='Active'")->fetchColumn(),
        'result_summary' => '', 'created_at' => $now,
    ]);
    foreach ([['赞成', 'yes'], ['反对', 'no'], ['弃权', 'abstain']] as $i => $opt) {
        $insert('vote_options', ['vote_id' => $voteId, 'text' => $opt[0], 'value' => $opt[1], 'sort_order' => $i + 1, 'created_at' => $now]);
    }

    $insert('proposals', [
        'code' => 'P-2026-0001', 'title' => '关于增设「电子出版物」内容类别代码之修正案',
        'body' => '拟于《书籍号代码设置令》附表二增设代码 71「电子出版物」，适用于以电子载体发行之单行本。',
        'type' => 'Amendment', 'status' => 'Review', 'proposer_id' => $members['tech'],
        'org_unit_id' => $tech, 'target_member_id' => null, 'target_sanction' => null,
        'requires_assent' => 1, 'vote_id' => null, 'decision_note' => '', 'decided_at' => null, 'created_at' => $now,
    ]);

    $insert('tickets', [
        'code' => 'T-2026-0001', 'title' => '文书上传后预览乱码',
        'description' => '在中文字体路径下上传 PDF，预览页显示方框，下载原文正常。',
        'submitter_id' => $members['member'], 'receiver_org_unit_id' => $operations,
        'status' => 'Processing', 'priority' => 'High', 'handler_id' => $members['secretary'],
        'resolution' => '', 'deadline' => Support::afterDays(3), 'updated_at' => $now,
        'closed_at' => null, 'created_at' => Support::afterDays(-1),
    ]);
    $insert('tickets', [
        'code' => 'T-2026-0002', 'title' => '申请调取《通史》第二册改稿执行表',
        'description' => '核校专员需比对第二册执行表与正文，请予调阅。',
        'submitter_id' => $members['arts'], 'receiver_org_unit_id' => $secretariat,
        'status' => 'Submitted', 'priority' => 'Normal', 'handler_id' => null,
        'resolution' => '', 'deadline' => Support::afterDays(7), 'updated_at' => null,
        'closed_at' => null, 'created_at' => $now,
    ]);

    $insert('meetings', [
        'title' => '中央工作局第 12 次例会',
        'description' => '议程：科技计划执行、排版认证考务、书籍号编定时限。',
        'org_unit_id' => $bureau, 'host_id' => $members['vice'], 'status' => 'Scheduled',
        'scheduled_at' => Support::afterDays(2),
        'agenda' => '一、科技计划里程碑；二、排版认证首考安排；三、书籍号编定时限之执行。',
        'minutes' => '', 'started_at' => null, 'ended_at' => null, 'created_at' => $now,
    ]);

    $insert('qualifications', [
        'member_id' => $members['member'], 'level' => 'Small', 'status' => 'Approved',
        'deposit_amount' => 0, 'deposit_status' => '', 'experience' => '入会十月，完成订单 12 单，好评率 96%。',
        'statement' => '本人承诺接单资格仅限本人使用，不出借、不代接、不转接。',
        'reviewer_id' => $members['bureau'], 'review_note' => '', 'reviewed_at' => Support::afterDays(-10),
        'created_at' => $now,
    ]);
    $insert('escort_tasks', [
        'code' => 'RW-' . gmdate('Ymd') . '-001', 'title' => '《星海远征》深渊副本护航（三小时）',
        'game' => '星海远征', 'category' => '副本护航', 'description' => '委托人需完成深渊十层通关，要求全程语音陪同。',
        'client_name' => '委托人·甲', 'required_level' => 'Small', 'reward' => 180, 'deposit' => 0,
        'taker_id' => null, 'dispatcher_id' => $members['bureau'], 'status' => 'Open',
        'deadline' => Support::afterDays(2), 'started_at' => null, 'completed_at' => null,
        'acceptance_note' => '', 'rating' => 0, 'created_at' => $now,
    ]);
    $insert('funding_requests', [
        'code' => 'F-2026-0001', 'applicant_member_id' => $members['tech'], 'org_unit_id' => $tech,
        'purpose' => '排版认证首考之命题、印卷与线上考场保障', 'amount' => 3200,
        'amount_in_words' => Support::moneyWords(3200), 'items_json' => '[{"item":"命题与审题","unitPrice":1200,"quantity":1,"subtotal":1200},{"item":"线上考场租赁","unitPrice":2000,"quantity":1,"subtotal":2000}]',
        'basis' => '《基本纲要》第四十一章、第四十二章及第一百六十五条。', 'status' => 'Submitted',
        'org_opinion' => '', 'committee_opinion' => '', 'bureau_opinion' => '',
        'payment_method' => '', 'paid_at' => null, 'paid_by' => '', 'created_at' => $now, 'updated_at' => $now,
    ]);

    foreach ([[9, 15, 2026, 1, 'Penumbra 语言规范书', '简体中文白话文', '技术性文档', 180000, 2026, $tech, $members['tech']], [9, 42, 2026, 2, '中国通史（五册本）', '简体中文白话文', '丛书', 1200000, 2027, $agency, $members['arts']]] as $book) {
        $insert('book_numbers', [
            'number' => BookNumberRules::format($book[0], $book[1], $book[2], $book[3]), 'language_code' => $book[0],
            'content_code' => $book[1], 'year' => $book[2], 'serial' => $book[3], 'title' => $book[4],
            'language' => $book[5], 'category' => $book[6], 'word_count' => $book[7], 'first_print_year' => $book[8],
            'applicant_org_unit_id' => $book[9], 'applicant_member_id' => $book[10], 'status' => 'Allocated',
            'allocated_at' => $now, 'deadline' => Support::afterDays(5), 'note' => '', 'created_at' => $now,
        ]);
    }

    $insert('discipline_cases', [
        'code' => 'D-2026-0001', 'type' => 'Report', 'subject_member_id' => $members['member'],
        'complainant_id' => null, 'complainant_handle' => '匿名检举人',
        'summary' => '被检举人在派单群中公开他人委托信息。',
        'evidence' => '聊天记录截图两份，经核对与平台记录一致。', 'status' => 'Closed',
        'investigator_id' => $members['judge'], 'hearing_at' => null, 'sanction_type' => 'Warning',
        'decision' => '经调查属实，依处罚章给予警告，并责令删除相关信息。',
        'decision_basis' => '《基本纲要》第二十七章、第二十八章。', 'decided_at' => Support::afterDays(-5),
        'is_anonymous_complainant' => 1, 'created_at' => $now,
    ]);

    $insert('notifications', [
        'member_id' => $members['founder'], 'title' => '欢迎使用枢衡',
        'content' => 'PHP 版已承接旧系统全部业务流程；事项类型、制度库、考试与书籍号模块已就绪。',
        'type' => 'System', 'related_type' => '', 'related_id' => null, 'is_read' => 0, 'created_at' => $now,
    ]);
    }

    foreach ([
        'platform.name' => '枢衡',
        'platform.organization' => $demo ? '示例组织' : (string) (getenv('SHUHENG_ORGANIZATION') ?: ''),
        'vote.default_hours' => '72',
        'vote.removal_hours' => '168',
        'ticket.timeout_days' => '7',
        'log.retention_months' => '6',
        'book.sla_workdays' => '30',
        'exam.retake_gap_days' => '7',
        'registration.enabled' => 'true',
        'installed_at' => $now,
    ] as $key => $value) {
        $insert('settings', ['key' => $key, 'value' => $value, 'updated_at' => $now]);
    }

    // 编号序列必须写入 sequences 表；只写 settings 会导致首条业务单号与种子数据重号。
    foreach ([
        'T-2026-' => 2, 'P-2026-' => 1, 'F-2026-' => 1, 'D-2026-' => 1,
        'MB-2026-' => 1, 'ISS-2026-' => 1,
    ] as $scope => $value) {
        $insert('sequences', ['scope' => $scope, 'value' => $value]);
    }
}
