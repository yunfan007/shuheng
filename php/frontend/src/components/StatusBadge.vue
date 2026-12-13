<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：StatusBadge.vue
// 说明：状态徽标。优先使用后端返回的中文 label，缺省时用内置枚举中文表回退；新增领域状态时需同时补这里的映射和颜色类。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed } from 'vue'

const props = defineProps({ status: String, label: String })

// 通用中文对照：后端已给出中文标签时优先使用，缺省时按枚举名回退，避免界面出现英文状态。
const zh = {
  // 会员与申请
  Pending: '待处理', Active: '进行中', Suspended: '停权', Banned: '封禁', Expelled: '除名',
  Deleted: '已删除', Submitted: '已提交', Approved: '已通过', Rejected: '已驳回', Cancelled: '已取消',
  Skipped: '已跳过',
  // 文书
  Draft: '草拟', Published: '已公布', Archived: '已归档', Repealed: '已废止',
  // 表决与提案
  Closed: '已结束', Adopted: '已通过', Withdrawn: '已撤回', Review: '审议中', Voting: '表决中',
  // 选举
  Preparation: '筹备', Candidates: '提名中', Completed: '已完成',
  // 工单
  Accepted: '已受理', Processing: '办理中', Resolved: '已办结', Expired: '已逾期',
  // 会议
  Scheduled: '待召开', Ongoing: '进行中', Grading: '评卷中', Ended: '已结束',
  // 考试
  Registered: '已报名', Admitted: '已发证', NoShow: '缺考', InProgress: '答题中', Graded: '已评卷',
  Retired: '已停用',
  // 书籍号
  Allocated: '已编定', Printed: '已编印', Voided: '已作废',
  // 资质
  Revoked: '已撤销', Valid: '有效',
  // 任务
  Open: '待接单', Assigned: '已派单', Disputed: '有争议',
  // 资金
  OrgApproved: '机关已批', CommitteeApproved: '委员会已批', Paid: '已支付',
  // 纪律与司法
  Filed: '已立案', PreliminaryReview: '初步审查', Accepted: '已受理', Indicted: '已起诉',
  Investigating: '调查中', Hearing: '听证中', Trial: '审判中', Decided: '已裁决', Appealed: '上诉/申诉中',
  Retrial: '再审中', Executing: '执行中', Closed: '已结案', Rejected: '不予受理',
  NoViolation: '无违规', Pardoned: '已赦免',
  Warning: '警告', Fine: '罚金', Suspension: '停权', Expulsion: '除名',
  Confiscation: '没收个人所得', RightsDeprivation: '剥夺权利', Guarantee: '保证书',
  UnwelcomeList: '不受欢迎名单', ExpulsionSuspended: '开除缓期执行',
  // 司法从属状态
  Pending: '待处理', Serving: '执行中', Completed: '已完成', Corrected: '已纠正',
  Objected: '已提出异议', Sustained: '异议成立', Dismissed: '异议驳回',
  Admitted: '已采纳', Excluded: '已排除', Disputed: '有争议', Sealed: '密封',
  Mediating: '调解中', Settled: '已达成', Failed: '未达成',
  FiledProtest: '已抗诉', Upheld: '已支持', Dismissed: '已驳回',
  Granted: '已准许', Denied: '已拒绝',
  Special: '特赦', Amnesty: '大赦',
  // 文书分类
  Public: '公开', Internal: '内部', Secret: '机密'
}

const tone = computed(() => {
  const value = (props.status || '').toLowerCase()
  if (/(approved|adopted|passed|valid|effective|accepted|resolved|paid|printed|completed|published|admitted)/.test(value)) return 'text-bg-success'
  if (/(rejected|revoked|expelled|banned|cancelled|failed|expired|voided|disputed)/.test(value)) return 'text-bg-danger'
  if (/(pending|voting|active|ongoing|investigating|hearing|review|draft|submitted|assigned|inprogress|grading|scheduled)/.test(value)) return 'text-bg-warning'
  if (/(closed|archived|ended|graded|allocated|noshow)/.test(value)) return 'text-bg-secondary'
  return 'badge-soft'
})

const text = computed(() => props.label || zh[props.status] || props.status)
</script>

<template>
  <span class="badge badge-state" :class="tone">{{ text }}</span>
</template>

