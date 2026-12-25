<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：TasksView.vue
// 说明：护航任务列表。按状态和资质筛选任务；小单显示接单，中单/大单显示报名，已报名或资质不足时按钮收敛。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate, money, notifyError } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ scope: 'open', items: [], total: 0, page: 1, pageSize: 20, status: '', error: '' })
const showCreate = ref(false)
const busy = ref(false)
const form = reactive({ title: '', game: 'Minecraft', category: '', description: '', clientName: '', requiredLevel: 'Small', reward: 0, deposit: 0, deadline: '' })

const levelLabel = { None: '无', Small: '小单', Medium: '中单', Large: '大单' }
const statusLabels = { Open: '待接单', Assigned: '已派单', InProgress: '进行中', Submitted: '待验收', Accepted: '已验收', Disputed: '争议中', Cancelled: '已中止', Expired: '已过期' }
const expectedDeposit = computed(() => form.requiredLevel === 'Large' ? Math.min(Math.max(Number(form.reward) || 0, 0) * 0.1, 300) : 0)

function levelForReward(reward) {
  return reward < 300 ? 'Small' : (reward < 1000 ? 'Medium' : 'Large')
}

async function load() {
  state.error = ''
  try {
    const data = await api.get('/tasks', { scope: state.scope, status: state.status, page: state.page, pageSize: state.pageSize })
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
  if (!form.title.trim()) return notifyError('任务名称不可为空。')
  if (!form.game.trim()) return notifyError('游戏名称不可为空。')
  const reward = Number(form.reward)
  if (!Number.isFinite(reward) || reward < 0) return notifyError('酬金必须是不小于零的有效金额。')
  const expectedLevel = levelForReward(reward)
  if (form.requiredLevel !== expectedLevel) return notifyError(`按酬金应选择${levelLabel[expectedLevel]}。`)
  const deadline = new Date(form.deadline)
  if (!form.deadline || Number.isNaN(deadline.getTime()) || deadline <= new Date()) return notifyError('截止时间必须晚于当前时间。')
  busy.value = true
  try {
    await api.post('/tasks', {
      ...form,
       reward, deposit: Number(expectedDeposit.value.toFixed(2)),
      deadline: deadline.toISOString()
    })
    showCreate.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function take(item) {
  if (!confirm(`承接「${item.title}」？`)) return
  try { await api.post(`/tasks/${item.id}/take`); await load() } catch (e) { state.error = e.message }
}

onMounted(load)
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <div class="btn-group btn-group-sm">
      <button class="btn" :class="state.scope === 'open' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('open')">待接单</button>
      <button class="btn" :class="state.scope === 'mine' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('mine')">与我相关</button>
    </div>
    <select v-model="state.status" class="form-select form-select-sm" style="max-width: 150px" @change="state.page = 1; load()">
      <option value="">全部状态</option>
      <option v-for="(label, key) in statusLabels" :key="key" :value="key">{{ label }}</option>
    </select>
    <button class="btn btn-sm btn-primary ms-auto" @click="showCreate = true"><i class="bi bi-plus-lg me-1"></i>发布任务</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>编号</th><th>任务</th><th>游戏</th><th>所需资质</th><th class="text-end">酬金</th><th>期限</th><th>状态</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td class="mono small">{{ item.code }}</td>
          <td>
            <RouterLink :to="`/tasks/${item.id}`" class="text-decoration-none">{{ item.title }}</RouterLink>
            <div class="small muted">{{ item.taker ? '承接：' + item.taker : (item.dispatcher ? '派单：' + item.dispatcher : '') }}</div>
          </td>
          <td class="small">{{ item.game }}</td>
          <td class="small">{{ levelLabel[item.requiredLevel] || item.requiredLevel }}</td>
          <td class="text-end small">{{ money(item.reward) }}</td>
          <td class="small text-secondary">{{ formatDate(item.deadline) }}</td>
          <td><StatusBadge :status="item.status" :label="statusLabels[item.status] || item.status" /></td>
          <td class="text-end">
            <button v-if="item.canTake === true || (item.canTake == null && item.status === 'Open' && item.dispatcherId !== session.user?.id && item.requiredLevel === 'Small')" class="btn btn-sm btn-outline-primary" @click="take(item)">接单</button>
            <RouterLink v-else-if="item.canApply === true || (item.canApply == null && item.status === 'Open' && item.dispatcherId !== session.user?.id && item.requiredLevel !== 'Small')" :to="`/tasks/${item.id}`" class="btn btn-sm btn-outline-primary">报名</RouterLink>
            <RouterLink :to="`/tasks/${item.id}`" class="btn btn-sm btn-link">详情</RouterLink>
          </td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="8" class="empty"><i class="bi bi-shield-shaded"></i>暂无任务</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="发布护航任务" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
       <div class="col-12"><label class="form-label small">任务标题 *</label><input v-model="form.title" maxlength="120" class="form-control" /></div>
       <div class="col-md-6"><label class="form-label small">游戏 *</label><input v-model="form.game" maxlength="80" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">类别</label><input v-model="form.category" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">任务说明</label><textarea v-model="form.description" class="form-control" rows="4"></textarea></div>
      <div class="col-md-6"><label class="form-label small">委托人</label><input v-model="form.clientName" class="form-control" /></div>
      <div class="col-md-3">
        <label class="form-label small">所需资质</label>
        <select v-model="form.requiredLevel" class="form-select">
          <option value="Small">小单</option><option value="Medium">中单</option><option value="Large">大单</option>
        </select>
      </div>
      <div class="col-md-3"><label class="form-label small">截止时间</label><input v-model="form.deadline" type="datetime-local" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">酬金（元）</label><input v-model="form.reward" type="number" step="0.01" class="form-control" /></div>
       <div class="col-md-6"><label class="form-label small">押金（元）</label><input :value="expectedDeposit.toFixed(2)" type="number" step="0.01" class="form-control" readonly /><div class="form-text">大单押金按酬金 10% 计算，最高 300 元。</div></div>
    </div>
  </AppModal>
</template>
