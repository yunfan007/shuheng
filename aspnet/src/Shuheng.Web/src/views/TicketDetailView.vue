<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：TicketDetailView.vue
// 说明：工单详情。展示工单内容、往来回复和状态时间线；会员可补充材料或撤回，承办机关可受理、办理、答复、关闭，终态不能倒回。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, formatDate } from '../api'
import StatusBadge from '../components/StatusBadge.vue'

const route = useRoute()
const ticket = ref(null)
const error = ref('')
const remark = ref('')
const busy = ref(false)

async function load() {
  try { ticket.value = await api.get(`/tickets/${route.params.id}`) } catch (e) { error.value = e.message }
}

async function act(action, status) {
  busy.value = true
  try {
    // 每个按钮携带目标状态；后端按统一状态机校验，例如 Submitted 不能直接跳到 Resolved，Closed 不能倒回。
    await api.post(`/tickets/${route.params.id}/updates`, { action, remark: remark.value, status })
    remark.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function close() {
  if (!confirm('确认关闭工单？')) return
  busy.value = true
  try {
    // 关闭进入终态；关闭后不再允许办理或撤回，历史办理记录保留可追溯。
    await api.post(`/tickets/${route.params.id}/close`, { remark: remark.value })
    remark.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function withdraw() {
  if (!confirm('确认撤回该工单？撤回后受理机关将收到通知。')) return
  busy.value = true
  try {
    await api.post(`/tickets/${route.params.id}/withdraw`, { remark: remark.value })
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

onMounted(load)

const priorityLabels = { Low: '低', Normal: '一般', High: '高', Urgent: '紧急' }
const overdue = computed(() => {
  if (!ticket.value?.deadline) return false
  if (['Resolved', 'Closed', 'Expired', 'Rejected', 'Withdrawn'].includes(ticket.value.status)) return false
  return new Date(ticket.value.deadline) < new Date()
})
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div v-if="ticket">
    <div class="d-flex flex-wrap justify-content-between align-items-start mb-3">
      <div>
        <div class="mono small text-secondary">{{ ticket.code }}</div>
        <h4 class="mb-1">{{ ticket.title }}</h4>
        <div class="small muted">
          受理机关 {{ ticket.receiver }} · 提交人 {{ ticket.submitter || '—' }} ·
          期限 {{ formatDate(ticket.deadline) }}
        </div>
      </div>
      <div class="d-flex gap-2 align-items-center">
        <StatusBadge :status="ticket.status" :label="ticket.statusLabel || ticket.status" />
        <button v-if="ticket.canHandle && ['Accepted', 'Processing', 'Resolved'].includes(ticket.status)" class="btn btn-sm btn-outline-danger" @click="close">关闭</button>
        <button v-if="ticket.canWithdraw" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="withdraw">撤回工单</button>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-8">
        <div class="card mb-3">
          <div class="card-header">事项说明</div>
          <div class="card-body"><p class="mb-0" style="white-space: pre-wrap">{{ ticket.description }}</p></div>
        </div>

        <div class="card">
          <div class="card-header"><i class="bi bi-chat-left-text"></i>办理记录</div>
          <div class="card-body">
            <ul class="timeline">
              <li v-for="update in ticket.updates || []" :key="update.id">
                <div class="d-flex justify-content-between">
                  <strong class="small">{{ update.action }}</strong>
                  <span class="small text-secondary">{{ formatDate(update.createdAt) }}</span>
                </div>
                <div class="small">{{ update.remark }}</div>
                <div class="small muted">{{ update.by || update.member }}</div>
              </li>
              <li v-if="!(ticket.updates || []).length" class="small muted">尚无办理记录</li>
            </ul>

            <div v-if="ticket.canHandle && ticket.status !== 'Closed'" class="mt-3 border-top pt-3">
              <label class="form-label small">办理意见</label>
              <textarea v-model="remark" class="form-control form-control-sm mb-2" rows="2"></textarea>
              <div class="d-flex flex-wrap gap-2">
                <template v-if="ticket.status === 'Submitted'">
                  <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="act('受理', 'Accepted')">受理</button>
                  <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="act('驳回', 'Rejected')">驳回</button>
                </template>
                <template v-else-if="ticket.status === 'Accepted'">
                  <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="act('办理中', 'Processing')">转为办理中</button>
                  <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="act('驳回', 'Rejected')">驳回</button>
                </template>
                <button v-if="ticket.status === 'Processing'" class="btn btn-sm btn-primary" :disabled="busy" @click="act('已答复', 'Resolved')">答复并办结</button>
                <button v-if="ticket.status === 'Resolved'" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="close">关闭工单</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="col-lg-4">
        <div class="card">
          <div class="card-header">工单信息</div>
          <div class="card-body small">
            <div class="d-flex justify-content-between py-1"><span class="muted">优先级</span><span>{{ priorityLabels[ticket.priority] || ticket.priority }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">提交时间</span><span>{{ formatDate(ticket.createdAt) }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">办理期限</span><span>{{ formatDate(ticket.deadline) }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">逾限自动关闭</span><span>{{ overdue ? '已逾期' : '未逾期' }}</span></div>
          </div>
        </div>
        <div class="alert alert-light border small mt-3 mb-0">
          依平台规程：工单自受理起七日内未办结者，系统自动关闭并记入日志；如有正当理由，应另开工单说明。
        </div>
      </div>
    </div>
  </div>
</template>

