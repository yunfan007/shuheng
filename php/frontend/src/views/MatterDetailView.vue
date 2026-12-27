<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：MatterDetailView.vue
// 说明：事项详情页。展示表单快照、审批链、附件、留言、收费和办结结果；申请人不能审批或收取自己的事项，办理动作按当前步骤和管辖范围收敛。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, formatDate, money } from '../api'
import StatusBadge from '../components/StatusBadge.vue'
import FeeCases from '../components/FeeCases.vue'

const route = useRoute()
const matter = ref(null)
const error = ref('')
const payment = ref('')
const remark = ref('')
const result = ref('')
const comment = ref('')
const busy = ref(false)
const fileInput = ref(null)

const labels = computed(() => {
  const map = {}
  for (const field of matter.value?.schema || []) map[field.key] = field.label || field.key
  return map
})

const formRows = computed(() => {
  const data = matter.value?.form || {}
  // 表单以 schema 快照渲染：即使事项类型后来改名，历史事项仍显示提交时的字段标签；没有标签时回退到字段键。
  return Object.entries(data).map(([key, value]) => ({
    key,
    label: key === 'serviceAmount' ? '服务事项金额（元）' : labels.value[key] || key,
    value: typeof value === 'boolean' ? (value ? '是' : '否') : (value ?? '')
  }))
})

const feeText = computed(() => {
  const map = { NotRequired: '无需缴费', Unpaid: '待缴费', Paid: '已缴费', Waived: '已减免' }
  return map[matter.value?.feeStatus] || matter.value?.feeStatus || '—'
})

async function load() {
  error.value = ''
  try {
    matter.value = await api.get(`/matters/${route.params.id}`)
    if (matter.value.result) result.value = matter.value.result
  } catch (e) { error.value = e.message }
}

async function decide(approve) {
  busy.value = true
  try {
    // 审批按当前环推进；越级、申请人自审、已终态等都会被后端拒绝，前端不预先猜测当前环。
    await api.post(`/matters/${matter.value.id}/approve`, { approve, remark: remark.value })
    remark.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function complete() {
  busy.value = true
  try {
    await api.post(`/matters/${matter.value.id}/complete`, { result: result.value })
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function pay(wallet) {
  const item = matter.value
  if (busy.value || !(wallet ? item.canPayWithWallet : item.canPay)) return
  const amount = `${money(item.feeAmount)} 元`
  const action = wallet ? `从本人钱包扣款 ${amount}` : `已收到线下款项 ${amount} 并登记开票`
  if (!confirm(`事项 ${item.code} · ${item.charge?.project || item.type.name}\n确认${action}？`)) return
  busy.value = true
  error.value = ''
  try {
    // 仅本人显式选择钱包时才传付款方式。线下登记保留原请求，不提交金额或代付账号。
    const receipt = await api.post(`/matters/${item.id}/pay`, wallet ? { method: 'wallet' } : {})
    if (!receipt?.receiptNo || receipt.feeStatus !== 'Paid' || receipt.charge?.receiptNo !== receipt.receiptNo) {
      throw new Error('缴费回执不完整，请先核对票据与流水，不要重复缴费。')
    }
    // 先应用回执，再刷新详情；若刷新失败，仍保留票据和已付款状态，避免二次提交。
    item.canPayWithWallet = item.canPay = item.canCancel = false
    item.feeStatus = receipt.feeStatus || 'Paid'
    item.receiptNo = receipt.receiptNo
    item.charge = receipt.charge || item.charge
    payment.value = wallet && receipt.balanceCents != null
      ? `缴费成功，钱包余额 ${money(receipt.balanceCents / 100)} 元。` : '已登记缴费。'
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function archive() {
  busy.value = true
  try {
    // 归档只对已办结事项开放；归档号由后端按年度流水生成，前端不自行拼号。
    await api.post(`/matters/${matter.value.id}/archive`, {})
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function cancel() {
  if (!confirm('撤销该事项？')) return
  busy.value = true
  try {
    await api.post(`/matters/${matter.value.id}/cancel`, {})
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function postComment() {
  const content = comment.value.trim()
  if (!content) return
  busy.value = true
  try {
    await api.post(`/matters/${matter.value.id}/comments`, { content })
    comment.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

const actionLabels = {
  submitted: '提交', approved: '批准', rejected: '驳回', completed: '办结',
  paid: '收费', feeDecision: '收费决定', cancelled: '撤销', archived: '归档', attachment: '补件', comment: '留言'
}

function actionLabel(action) {
  return actionLabels[action] || action
}

async function upload() {
  const file = fileInput.value?.files?.[0]
  if (!file) return
  const data = new FormData()
  data.append('file', file)
  busy.value = true
  try {
    await api.upload(`/matters/${matter.value.id}/attachments`, data)
    fileInput.value.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

function download(att) {
  window.open(`/api/matters/${matter.value.id}/attachments/${att.id}/download`, '_blank')
}

function printMatter() { window.print() }

onMounted(load)
</script>

<template>
  <div v-if="payment" class="alert alert-success no-print" role="status">{{ payment }}</div>
  <div v-if="error" class="alert alert-danger" role="alert">{{ error }}
    <button class="btn btn-link btn-sm" :disabled="busy" @click="load">刷新详情</button>
  </div>

  <div v-if="matter">
    <div class="d-flex flex-wrap justify-content-between align-items-start mb-3">
      <div>
        <div class="mono small text-secondary">{{ matter.code }} · {{ matter.type.category }}</div>
        <h4 class="mb-1">{{ matter.title }}</h4>
        <div class="small muted">
          {{ matter.type.name }} · 申请人 {{ matter.applicant }}（{{ matter.applicantHandle }}） ·
          办理机关 {{ matter.orgUnit }} · 提交 {{ formatDate(matter.submittedAt) }}
        </div>
      </div>
      <div class="d-flex flex-wrap gap-2 align-items-center no-print">
        <StatusBadge :status="matter.status" :label="matter.statusLabel" />
        <span v-if="matter.overdue" class="badge text-bg-danger">已逾期</span>
        <button class="btn btn-sm btn-outline-secondary" @click="printMatter"><i class="bi bi-printer"></i></button>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-8">
        <div class="card mb-3">
          <div class="card-header">事项内容</div>
          <div class="card-body">
            <div v-if="matter.type.description" class="alert alert-light border small">{{ matter.type.description }}</div>
            <table class="table table-sm mb-0">
              <tbody>
                <tr v-for="row in formRows" :key="row.key">
                  <th class="text-secondary fw-normal" style="width: 32%">{{ row.label }}</th>
                  <td style="white-space: pre-wrap">{{ row.value === '' ? '—' : row.value }}</td>
                </tr>
              </tbody>
            </table>
          </div>
        </div>

        <div class="card mb-3">
          <div class="card-header d-flex justify-content-between">
            <span>审批与办理</span>
            <span class="small muted">时限 {{ formatDate(matter.deadline, false) }}</span>
          </div>
          <div class="card-body">
            <ul class="timeline mb-0">
              <li v-for="step in matter.steps" :key="step.id" class="timeline-item">
                <div class="d-flex justify-content-between">
                  <strong class="small">第 {{ step.order }} 环 · {{ step.orgUnit || step.roleCode }}</strong>
                  <StatusBadge :status="step.decision" :label="step.decisionLabel" />
                </div>
                <div class="small muted" v-if="step.decidedBy">
                  {{ step.decidedBy }} · {{ formatDate(step.decidedAt, false) }}
                </div>
                <div class="small" v-if="step.remark">{{ step.remark }}</div>
              </li>
              <li v-if="!matter.steps.length" class="text-muted small">本事项受理即办，无需逐级审批。</li>
            </ul>

            <div v-if="matter.canApprove" class="border-top pt-3 mt-3 no-print">
              <label class="form-label small">审批意见</label>
              <input v-model="remark" class="form-control form-control-sm mb-2" placeholder="可留空" />
              <div class="d-flex gap-2">
                <button class="btn btn-sm btn-primary" :disabled="busy" @click="decide(true)">批准</button>
                <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="decide(false)">驳回</button>
              </div>
            </div>

            <div v-if="matter.canComplete" class="border-top pt-3 mt-3 no-print">
              <label class="form-label small">办结说明</label>
              <textarea v-model="result" class="form-control form-control-sm mb-2" rows="3" placeholder="办理结果、发放方式等"></textarea>
              <button class="btn btn-sm btn-primary" :disabled="busy" @click="complete">办结</button>
              <span v-if="matter.type.certificatePrefix" class="small muted ms-2">办结后自动出证（{{ matter.type.certificatePrefix }}-年份-流水）</span>
            </div>
          </div>
        </div>

        <div class="card">
          <div class="card-header">附件与补件</div>
          <div class="card-body">
            <ul class="list-unstyled mb-3">
              <li v-for="att in matter.attachments" :key="att.id" class="d-flex justify-content-between border-bottom py-2">
                <button class="btn btn-link btn-sm p-0 text-decoration-none" @click="download(att)">
                  <i class="bi bi-paperclip me-1"></i>{{ att.fileName }}
                </button>
                <span class="small muted">{{ (att.size / 1024).toFixed(1) }} KB · {{ formatDate(att.createdAt, false) }}</span>
              </li>
              <li v-if="!matter.attachments.length" class="small muted">暂无附件</li>
            </ul>
            <div class="d-flex gap-2 no-print">
              <input ref="fileInput" type="file" class="form-control form-control-sm" />
              <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="upload">上传</button>
            </div>
          </div>
        </div>
      </div>

      <div class="col-lg-4">
        <div class="card mb-3">
          <div class="card-header">办理状态</div>
          <div class="card-body small">
            <div class="d-flex justify-content-between py-1"><span class="muted">当前状态</span><span>{{ matter.statusLabel }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">审批进度</span><span>{{ matter.currentStep || '—' }} / {{ matter.steps.length || '即办' }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">收费</span>
              <span>{{ matter.feeAmount > 0 ? money(matter.feeAmount) + ' 元' : '不收费' }}</span>
            </div>
            <div class="d-flex justify-content-between py-1"><span class="muted">缴费状态</span><span>{{ feeText }}</span></div>
            <!-- 老票据缺少收费快照时，不能拿今天的定价依据冒充当时的公示。 -->
            <div v-if="matter.feeStatus === 'Paid' && !matter.charge" class="muted py-1">历史票据未留存收费快照，请向办理机关核对。</div>
            <div v-else-if="matter.feeAmount > 0" class="text-break border-top my-2 pt-2">
              <div>收费项目：{{ matter.charge?.project || matter.type.name }}</div>
              <div>收款机关：{{ matter.charge?.collector || matter.orgUnit }}</div>
              <div>收费依据：{{ matter.charge?.basis || '缺少原始公示快照，请联系办理机关' }}</div>
              <template v-if="matter.charge?.paidAt">
                <div>收款方式：{{ matter.charge.method === 'wallet' ? '钱包扣款' : '线下登记' }}</div>
                <div>缴费人：{{ matter.charge.payer }} · 经办：{{ matter.charge.handler }}</div>
                <div>缴费时间：{{ formatDate(matter.charge.paidAt) }}</div>
              </template>
            </div>
            <div class="d-flex justify-content-between py-1" v-if="matter.receiptNo"><span class="muted">票据号</span><span class="mono">{{ matter.receiptNo }}</span></div>
            <div class="d-flex justify-content-between py-1" v-if="matter.certificateNo"><span class="muted">证书号</span><span class="mono">{{ matter.certificateNo }}</span></div>
            <div class="d-flex justify-content-between py-1" v-if="matter.archiveRef"><span class="muted">档号</span><span class="mono">{{ matter.archiveRef }}</span></div>
            <div class="d-flex justify-content-between py-1" v-if="matter.completedAt"><span class="muted">办结</span><span>{{ formatDate(matter.completedAt, false) }}</span></div>

            <div class="d-grid gap-2 mt-3 no-print">
              <template v-if="matter.canPayWithWallet">
                <button class="btn btn-sm btn-primary" :disabled="busy" @click="pay(true)">本人钱包缴费 · {{ money(matter.feeAmount) }} 元</button>
                <RouterLink class="btn btn-sm btn-outline-primary" :to="{ name: 'wallet', query: { matter: matter.id } }">查看余额 / 卡密充值</RouterLink>
              </template>
              <button v-if="matter.canPay" class="btn btn-sm btn-warning" :disabled="busy" @click="pay(false)">登记线下收款并开票</button>
              <button v-if="matter.canArchive" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="archive">归档</button>
              <button v-if="matter.canCancel" class="btn btn-sm btn-outline-danger" :disabled="busy" @click="cancel">撤销</button>
            </div>
          </div>
        </div>

        <FeeCases :key="matter.id" :matter="matter" @changed="load" />
        <div class="card">
          <div class="card-header">办理留痕</div>
          <div class="card-body">
            <ul class="timeline mb-0">
              <li v-for="event in matter.events" :key="event.id" class="timeline-item">
                <div class="small"><span class="badge badge-soft me-1">{{ actionLabel(event.action) }}</span><span style="white-space: pre-wrap">{{ event.detail }}</span></div>
                <div class="small muted">{{ event.by }} · {{ formatDate(event.createdAt) }}</div>
              </li>
            </ul>

            <div v-if="matter.canComment" class="border-top pt-3 mt-3 no-print">
              <label class="form-label small">留言（申请人、办理机关与审批人可见）</label>
              <textarea v-model="comment" class="form-control form-control-sm mb-2" rows="2" maxlength="1000" placeholder="补充说明、催办或答复…"></textarea>
              <button class="btn btn-sm btn-outline-primary" :disabled="busy || !comment.trim()" @click="postComment">发送留言</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
