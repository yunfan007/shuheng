<?php
declare(strict_types=1);

namespace Shuheng;

/**
 * 枚举中文标签。前端仍以字符串枚举值传参，展示层统一走这里。
 */
final class Labels
{
    private const MAP = [
        'Pending' => '待处理', 'Active' => '在册', 'Suspended' => '停权', 'Banned' => '封禁',
        'Expelled' => '除名', 'Deleted' => '已删除', 'Submitted' => '已提交', 'Approved' => '已批准',
        'Rejected' => '已驳回', 'Cancelled' => '已取消', 'Skipped' => '已跳过',
        'Resolved' => '已解决', 'Accepted' => '已验收',
        'Draft' => '草稿', 'Review' => '审议中', 'Voting' => '表决中', 'Adopted' => '已通过',
        'Withdrawn' => '已撤回', 'Closed' => '已关闭', 'Preparation' => '筹备', 'Candidates' => '候选人登记',
        'Completed' => '已完成', 'Ended' => '已结束', 'Scheduled' => '已排期', 'Ongoing' => '进行中',
        'Grading' => '评阅中', 'Published' => '已公布', 'Registered' => '已报名', 'Admitted' => '已准考',
        'NoShow' => '缺考', 'InProgress' => '答题中', 'Graded' => '已评阅', 'Passed' => '已通过',
        'Allocated' => '已分配', 'Printed' => '已印行', 'Voided' => '已作废', 'Valid' => '有效',
        'Revoked' => '已撤销', 'Expired' => '已过期', 'Open' => '待接单', 'Assigned' => '已派单',
        'Disputed' => '有争议', 'OrgApproved' => '机关已审', 'CommitteeApproved' => '工委会已审',
        'Paid' => '已付款', 'Filed' => '已立案', 'Investigating' => '调查中', 'Hearing' => '听证',
        'Decided' => '已决定', 'Appealed' => '已申诉', 'InReview' => '审批中', 'Archived' => '已归档',
        'Effective' => '现行', 'Repealed' => '已废止', 'Unpaid' => '未缴', 'Waived' => '已免',
        'NotRequired' => '无需缴费', 'Unlimited' => '不限', 'Max' => '上限', 'Fixed' => '固定',
        'Appointed' => '任命', 'Elected' => '选举', 'Succession' => '继承', 'ExOfficio' => '当然',
        'Assembly' => '全体会员大会', 'Bureau' => '中央工作局', 'Committee' => '中央工作委员会',
        'Secretariat' => '中央秘书处', 'Corps' => '工作团', 'Agency' => '特别公署',
        'Department' => '部门', 'Branch' => '分支机构', 'StandingCommittee' => '大会常务机构',
        'AuditBoard' => '审计席', 'Client' => '普通会员', 'Escort' => '护航人员',
        'Institutional' => '机构成员', 'Founder' => '会长', 'ViceFounder' => '副会长',
        'None' => '无', 'Warning' => '警告', 'Fine' => '罚金', 'Suspension' => '停权',
        'Expulsion' => '除名', 'Report' => '检举', 'SelfComplaint' => '自诉', 'Prosecution' => '公诉',
        'Amendment' => '修正案', 'Initiative' => '创制', 'Rejection' => '驳回', 'Recall' => '罢免',
        'Sanction' => '处罚', 'Cooperation' => '对外合作', 'Qualification' => '资质', 'Budget' => '预算',
        'Other' => '其他', 'SimpleMajority' => '过半数', 'TwoThirds' => '三分之二',
        'Unanimous' => '全体一致', 'AllMembers' => '全体会员', 'OrgUnit' => '指定机关',
        'RoleCode' => '指定职务', 'OrgUnitTree' => '机关树', 'Public' => '公开', 'Internal' => '内部',
        'Secret' => '机密', 'All' => '全体', 'Specific' => '指定人员',
        'System' => '系统', 'Vote' => '表决', 'Ticket' => '工单', 'Approval' => '审批',
        'Meeting' => '会议', 'Account' => '账户', 'Document' => '文书', 'Exam' => '考试',
        'Task' => '任务', 'Finance' => '财务', 'Application' => '入会申请',
        'Small' => '小单', 'Medium' => '中单', 'Large' => '大单',
        'TechCorps' => '科技工作团考试', 'ArtsCorps' => '文艺工作团考试', 'JointA' => '联合考试·甲卷',
        'JointB' => '联合考试·乙卷', 'TypesettingBasic' => '排版认证·DRT 与 Dtex 基础',
        'TypesettingLatex' => '排版认证·LaTeX 专项',
    ];

    public static function of(mixed $value): string
    {
        $key = is_string($value) ? $value : (string) $value;
        return self::MAP[$key] ?? $key;
    }
}

/**
 * 机关规则：议事/监督机构、受保护机构、入会意向机关与席位职务。
 */
final class OrgRules
{
    public static function isGovernanceBody(string $type): bool
    {
        return in_array($type, ['Assembly', 'StandingCommittee', 'AuditBoard'], true);
    }

    public static function isProtected(array $unit): bool
    {
        return self::isGovernanceBody((string) $unit['type']) || ($unit['code'] ?? '') === 'BUREAU';
    }

    public static function acceptsMembership(array $unit): bool
    {
        return !self::isGovernanceBody((string) $unit['type']) && ($unit['code'] ?? '') !== 'BUREAU';
    }

    public static function seatRoleCodes(array $unit): array
    {
        return array_values(array_filter(array_map('trim', explode(',', (string) ($unit['seat_role_codes'] ?? '')))));
    }
}

/**
 * 表决计票：先看是否达到法定人数，再按有效票计算门槛；弃权计入投票率但不计入有效票。
 */
final class VoteRules
{
    public static function tally(int $eligible, array $counts, string $threshold, float $quorumRatio): array
    {
        $approve = (int) ($counts['yes'] ?? 0);
        $oppose = (int) ($counts['no'] ?? 0);
        $abstain = (int) ($counts['abstain'] ?? 0);
        $cast = $approve + $oppose + $abstain;
        $turnout = $eligible > 0 ? round($cast / $eligible, 4) : 0.0;
        $quorumRatio = max(0.0, min(1.0, $quorumRatio));
        // "过半数出席" is strict: with four eligible members, two votes do
        // 不构成法定人数。其他配置比例按最小值向上取整。
        $required = $quorumRatio <= 0 ? 0
            : (abs($quorumRatio - 0.5) < 0.000001 ? intdiv($eligible, 2) + 1 : (int) ceil($eligible * $quorumRatio));
        $quorumMet = $cast >= $required;
        $valid = $approve + $oppose;
        $ratio = $valid > 0 ? round($approve / $valid, 4) : 0.0;

        $passed = $quorumMet && $valid > 0;
        if ($passed) {
            $passed = match ($threshold) {
                'TwoThirds' => $approve * 3 >= $valid * 2,
                'Unanimous' => $oppose === 0 && $abstain === 0 && $approve > 0,
                default => $approve > $oppose,
            };
        }

        $summary = $quorumMet
            ? "有效票 {$valid}：赞成 {$approve}、反对 {$oppose}、弃权 {$abstain}；投票率 " . round($turnout * 100, 1)
              . '%；门槛 ' . Labels::of($threshold) . '，' . ($passed ? '通过' : '未通过') . '。'
            : '投票率 ' . round($turnout * 100, 1) . "%；未达法定人数（须 {$required} 人投票），表决无效。";

        return [
            'passed' => $passed, 'quorumMet' => $quorumMet, 'eligible' => $eligible, 'cast' => $cast,
            'approve' => $approve, 'oppose' => $oppose, 'abstain' => $abstain, 'turnout' => $turnout,
            'approveRatio' => $ratio, 'summary' => $summary,
        ];
    }
}

/** 审批链：从目标机关沿上级回溯到根，最多 64 层，防止脏数据成环。 */
final class ApprovalChain
{
    public static function build(array $parentByUnit, int $targetId): array
    {
        $chain = [];
        $current = $targetId;
        $guard = 0;
        while ($current && $guard++ < 64) {
            $chain[] = $current;
            $current = $parentByUnit[$current] ?? null;
        }
        return $chain;
    }
}

/** 书籍号：九位，语言一位 + 内容二位 + 连接号 + 年份二位 + 流水三位。 */
final class BookNumberRules
{
    public static function format(int $language, int $content, int $year, int $serial): string
    {
        if ($language < 0 || $language > 9) throw new DomainException('语言类别代码应为一位数字。');
        if ($content < 10 || $content > 99) throw new DomainException('内容类别代码应为二位数字。');
        if ($year < 2000 || $year > 2099) throw new DomainException('年份应在 2000 至 2099 之间。');
        if ($serial < 1 || $serial > 999) throw new DomainException('流水号应在 1 至 999 之间。');
        return sprintf('%d%02d-%02d%03d', $language, $content, $year % 100, $serial);
    }
}

/** 事项表单校验：保存类型时挡坏 schema，提交时挡缺件。 */
final class MatterRules
{
    public static function validateSchema(?string $schemaJson): void
    {
        $schema = json_decode($schemaJson ?: '[]', true);
        if (!str_starts_with(ltrim($schemaJson ?: '[]'), '[') || !is_array($schema) || !array_is_list($schema)) throw new DomainException('表单定义应为字段数组。');
        if (count($schema) > 60) throw new DomainException('表单字段不应超过 60 个。');
        $keys = [];
        $titles = 0;
        $fieldTypes = ['text', 'textarea', 'number', 'money', 'date', 'select', 'checkbox'];
        foreach ($schema as $index => $field) {
            if (!is_array($field)) throw new DomainException('第 ' . ($index + 1) . ' 个字段应为对象。');
            $key = trim((string) ($field['key'] ?? ''));
            if ($key === '' || !preg_match('/^[A-Za-z][A-Za-z0-9_]{0,39}$/', $key)) {
                throw new DomainException("字段 key「{$key}」应以字母开头，只含字母、数字、下划线，最长 40 字符。");
            }
            if (isset($keys[strtolower($key)])) throw new DomainException("字段 key「{$key}」重复。");
            $keys[strtolower($key)] = true;
            if (trim((string) ($field['label'] ?? '')) === '') throw new DomainException("字段「{$key}」缺少 label。");
            $type = strtolower(trim((string) ($field['type'] ?? 'text')));
            if (!in_array($type, $fieldTypes, true)) throw new DomainException("字段「{$key}」的 type「{$type}」不受支持。");
            if ($type === 'select') {
                $options = $field['options'] ?? null;
                if (!is_array($options) || !$options) throw new DomainException("下拉字段「{$key}」须提供非空 options。");
            }
            if (($field['title'] ?? false) === true) $titles++;
        }
        if ($titles > 1) throw new DomainException('只能有一个字段标记 title，用于生成事项标题。');
    }

    public static function validateForm(?string $schemaJson, ?string $dataJson): void
    {
        $schema = json_decode($schemaJson ?: '[]', true);
        // 关联数组模式会把 {} 与 [] 都解码成空数组，导致无需字段的受理即办事项无法提交。
        $object = json_decode($dataJson ?? '{}');
        if (!is_array($schema) || !array_is_list($schema)) throw new DomainException('表单定义应为字段数组。');
        if (!$object instanceof \stdClass) throw new DomainException('提交内容应为键值对象。');
        $data = (array) $object;
        foreach ($schema as $field) {
            if (!is_array($field) || empty($field['required'])) continue;
            $key = (string) ($field['key'] ?? '');
            if ($key === '') continue;
            $value = $data[$key] ?? null;
            if ($value === null || (is_string($value) && trim($value) === '') || (is_array($value) && !$value)) {
                throw new DomainException('「' . ($field['label'] ?? $key) . '」为必填项。');
            }
        }
    }

    public static function summarize(?string $schemaJson, ?string $dataJson, int $maxLength = 80): string
    {
        $schema = json_decode($schemaJson ?: '[]', true);
        $data = json_decode($dataJson ?: '{}', true);
        if (!is_array($schema) || !is_array($data)) return '';
        foreach ($schema as $field) {
            $key = (string) ($field['key'] ?? '');
            if ($key === '' || ($field['title'] ?? false) !== true || !isset($data[$key])) continue;
            $text = is_scalar($data[$key]) ? (string) $data[$key] : '';
            if (trim($text) === '') continue;
            return mb_substr($text, 0, $maxLength);
        }
        return '';
    }
}

/** 接单资质门槛（纲要第八百七十三条）。 */
final class QualificationRules
{
    public static function eligibilityError(string $level, string $joinedAt, string $now, bool $hasAnySanction, bool $hasRecentSanction): ?string
    {
        $joined = strtotime($joinedAt) ?: 0;
        $base = strtotime($now) ?: time();
        return match ($level) {
            'None' => '资质等级无效。',
            'Small' => null,
            'Medium' => $joined > strtotime('-2 months', $base) ? '中单资质须入会满两个月。' : ($hasAnySanction ? '有违规记录者不得取得或使用中单资质。' : null),
            'Large' => $joined > strtotime('-3 months', $base) ? '大单资质须入会满三个月。' : ($hasRecentSanction ? '最近两个月内有违规记录者不得取得或使用大单资质。' : null),
            default => '资质等级无效。',
        };
    }
}

/** 考试评分：多选错选不得分、漏选按比例；简答题待人工评阅。 */
final class ExamScoring
{
    public static function grade(array $questions, array $answers): array
    {
        $objective = 0.0;
        $pending = 0;
        $details = [];
        usort($questions, fn ($a, $b) => [$a['section'], $a['number']] <=> [$b['section'], $b['number']]);
        foreach ($questions as $question) {
            $id = (int) $question['id'];
            $raw = trim((string) ($answers[$id] ?? $answers[(string) $id] ?? ''));
            $section = (string) $question['section'];
            $score = (float) $question['score'];
            if ($section === 'Essay') {
                $pending++;
                $details[] = ['questionId' => $id, 'awarded' => 0, 'max' => $score, 'needsManual' => true, 'note' => '待人工评阅'];
                continue;
            }
            $awarded = 0.0;
            $note = null;
            if ($section === 'MultipleChoice') {
                $correct = self::choiceSet((string) $question['answer']);
                $given = self::choiceSet($raw);
                if (!$given) {
                    $note = '未作答';
                } elseif (array_diff($given, $correct)) {
                    $note = '错选，不得分';
                } else {
                    $awarded = round($score * count($given) / max(1, count($correct)), 2);
                    $note = count($given) === count($correct) ? null : '漏选，按比例给分';
                }
            } elseif ($section === 'TrueFalse') {
                $awarded = self::boolValue($raw) === self::boolValue((string) $question['answer']) && self::boolValue($raw) !== null ? $score : 0.0;
                if ($awarded == 0.0) $note = '答案不符';
            } else {
                $awarded = self::token($raw) === self::token((string) $question['answer']) && self::token($raw) !== '' ? $score : 0.0;
                if ($awarded == 0.0) $note = '答案不符';
            }
            $objective += $awarded;
            $details[] = ['questionId' => $id, 'awarded' => $awarded, 'max' => $score, 'needsManual' => false, 'note' => $note];
        }
        return ['objectiveScore' => round($objective, 2), 'manualPending' => $pending, 'details' => $details];
    }

    public static function token(string $value): string
    {
        return str_replace([' ', '，'], ['', ','], strtoupper(trim($value)));
    }

    public static function choiceSet(string $value): array
    {
        $token = self::token($value);
        $chars = preg_split('//u', $token, -1, PREG_SPLIT_NO_EMPTY) ?: [];
        return array_values(array_unique(array_filter($chars, fn ($c) => ctype_alnum($c))));
    }

    private static function boolValue(string $value): ?bool
    {
        return match (self::token($value)) {
            '√', '对', '正确', 'T', 'TRUE', '1' => true,
            '×', 'X', '错', '错误', 'F', 'FALSE', '0' => false,
            default => null,
        };
    }
}
