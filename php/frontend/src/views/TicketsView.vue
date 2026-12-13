<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：TicketsView.vue
// 说明：工单列表。提交工单并跟踪受理、办理、答复、关闭状态；逾期工单由后端标记 Expired 并通知双方。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ scope: 'mine', items: [], total: 0, page: 1, pageSize: 20, error: '' })
const orgUnits = ref([])
const showCreate = ref(false)
const busy = ref(false)
const form = reactive({ title: '', description: '', receiverOrgUnitId: null, priority: 'Normal', timeoutDays: 7 })

const canInbox = computed(() => session.user?.isAdmin || (session.user?.capabilities?.managedOrgUnitIds || []).length)

const priorityLabels = { Low: '低', Normal: '一般', High: '高', Urgent: '紧急' }
const closedStatuses = ['Resolved', 'Closed', 'Expired']

function isOverdue(item) {
  // 只用于列表红色提示；真正的 Expired 状态由后端定时/查询时标记，避免前端时间不准造成越权判断。
  return item.deadline && !closedStatuses.includes(item.status) && new Date(item.deadline) < new Date()
}

async function load() {
  try {
    const data = await api.get('/tickets', { scope: state.scope, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

function switchScope(scope) {
  state.scope = scope
  state.page = 1
  load()
}

async function submit() {
  busy.value = true
  try {
    await api.post('/tickets', { ...form, receiverOrgUnitId: Number(form.receiverOrgUnitId), timeoutDays: Number(form.timeoutDays) })
    showCreate.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

onMounted(async () => {
  await load()
  try { orgUnits.value = await api.get('/org-units', { operational: true }) } catch { /* ignore */ }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <div class="btn-group btn-group-sm">
      <button class="btn" :class="state.scope === 'mine' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('mine')">我提交的</button>
      <button v-if="canInbox" class="btn" :class="state.scope === 'inbox' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('inbox')">待我办理</button>
      <button v-if="session.user?.isAdmin" class="btn" :class="state.scope === 'all' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('all')">全部</button>
    </div>
    <button class="btn btn-sm btn-primary ms-auto" @click="showCreate = true"><i class="bi bi-plus-lg me-1"></i>提交工单</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>编号</th><th>标题</th><th>受理机关</th><th>优先级</th><th>状态</th><th>期限</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td class="mono small">{{ item.code }}</td>
          <td>
            <RouterLink :to="`/tickets/${item.id}`" class="text-decoration-none">{{ item.title }}</RouterLink>
            <div class="small muted">{{ (item.description || '').slice(0, 50) }}</div>
          </td>
          <td class="small">{{ item.receiver }}</td>
          <td><span class="badge" :class="item.priority === 'Urgent' || item.priority === 'High' ? 'text-bg-danger' : 'badge-soft'">{{ priorityLabels[item.priority] || item.priority }}</span></td>
          <td><StatusBadge :status="item.status" :label="item.statusLabel || item.status" /></td>
          <td class="small" :class="{ 'text-danger': isOverdue(item) }">{{ formatDate(item.deadline) }}</td>
          <td class="text-end"><RouterLink :to="`/tickets/${item.id}`" class="btn btn-sm btn-link">查看</RouterLink></td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="7" class="empty"><i class="bi bi-life-preserver"></i>暂无工单</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="提交工单" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
      <div class="col-12"><label class="form-label small">标题 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">事项说明 *</label><textarea v-model="form.description" class="form-control" rows="5"></textarea></div>
      <div class="col-md-6">
        <label class="form-label small">受理机关 *</label>
        <select v-model="form.receiverOrgUnitId" class="form-select">
          <option :value="null">请选择</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-3">
        <label class="form-label small">优先级</label>
        <select v-model="form.priority" class="form-select">
          <option value="Low">低</option><option value="Normal">一般</option>
          <option value="High">高</option><option value="Urgent">紧急</option>
        </select>
      </div>
      <div class="col-md-3"><label class="form-label small">办理期限（日）</label><input v-model="form.timeoutDays" type="number" min="1" max="30" class="form-control" /></div>
    </div>
  </AppModal>
</template>

