<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：VotesView.vue
// 说明：表决列表。按状态查看全员、机关、机关树和职务范围表决；全员表决是全体会员大会职权的线上实现，普通会员和护航人员同样计票。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate, notifyError } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 20, status: '', error: '' })
const showCreate = ref(false)
const busy = ref(false)
const orgUnits = ref([])
const roles = ref([])
const form = reactive({
  title: '', description: '', type: 'Assembly', threshold: 'SimpleMajority', scope: 'AllMembers',
  orgUnitId: null, roleCode: '', quorumRatio: 0.5, deadline: '', isAnonymous: false
})

const canCreate = computed(() => session.user?.isAdmin || session.user?.isFounder)

const typeLabels = {
  Assembly: '全体会员大会表决', OrgUnit: '机关表决', Election: '选举',
  Recall: '罢免', Assent: '协赞', Confidence: '信任表决', Proposal: '提案表决'
}
const thresholdLabels = { SimpleMajority: '过半', TwoThirds: '三分之二', Unanimous: '全体一致' }

async function load() {
  try {
    const data = await api.get('/votes', { status: state.status, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

function onTypeChange() {
  if (form.type === 'Assembly') {
    form.scope = 'AllMembers'
    form.orgUnitId = null
    form.roleCode = ''
  } else if (form.type === 'OrgUnit' && form.scope === 'AllMembers') {
    form.scope = 'OrgUnit'
  }
}

function onScopeChange() {
  if (form.scope === 'AllMembers') {
    form.orgUnitId = null
    form.roleCode = ''
  }
}

async function submit() {
  if (!form.title.trim()) return notifyError('表决题目不可为空。')
  const deadline = new Date(form.deadline)
  if (!form.deadline || Number.isNaN(deadline.getTime())) return notifyError('请选择有效的截止时间。')
  if (deadline <= new Date()) return notifyError('截止时间应晚于当前时间。')
  if (form.type === 'Assembly' && form.scope !== 'AllMembers')
    return notifyError('全体会员大会表决必须是线上全员投票。')
  // 机关范围必须落到具体机关；职务范围必须落到具体职务，否则后端无法计算应投票人数。
  if (['OrgUnit', 'OrgUnitTree'].includes(form.scope) && !form.orgUnitId) return notifyError('请选择投票机关。')
  if (form.scope === 'RoleCode' && !form.roleCode) return notifyError('请选择投票职务。')
  busy.value = true
  try {
    await api.post('/votes', {
      ...form,
      orgUnitId: form.orgUnitId ? Number(form.orgUnitId) : null,
      quorumRatio: Number(form.quorumRatio),
      deadline: deadline.toISOString()
    })
    showCreate.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function cancelVote(vote) {
  if (!confirm(`撤销表决“${vote.title}”？撤销后不再计票。`)) return
  try {
    await api.post(`/votes/${vote.id}/cancel`)
    await load()
  } catch (e) { state.error = e.message }
}

onMounted(async () => {
  await load()
  if (canCreate.value) {
    try {
      orgUnits.value = await api.get('/org-units', { operational: true })
      roles.value = await api.get('/members/roles')
    } catch { /* ignore */ }
  }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <select v-model="state.status" class="form-select form-select-sm" style="max-width: 160px" @change="state.page = 1; load()">
      <option value="">全部表决</option>
      <option value="Active">进行中</option>
      <option value="Closed">已结束</option>
      <option value="Draft">草拟</option>
    </select>
    <div class="ms-auto">
      <button v-if="canCreate" class="btn btn-sm btn-primary" @click="showCreate = true"><i class="bi bi-plus-lg me-1"></i>发起表决</button>
    </div>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>表决议题</th><th>类型</th><th>门槛</th><th>截止</th><th>状态</th><th class="text-end">投票率</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="vote in state.items" :key="vote.id">
          <td>
            <RouterLink :to="`/votes/${vote.id}`" class="text-decoration-none fw-semibold">{{ vote.title }}</RouterLink>
            <div class="small muted">{{ vote.description }}</div>
          </td>
          <td class="small">{{ typeLabels[vote.type] || vote.type }}</td>
          <td class="small">{{ thresholdLabels[vote.threshold] || vote.threshold }}</td>
          <td class="small text-secondary">{{ formatDate(vote.deadline) }}</td>
          <td><StatusBadge :status="vote.status" :label="vote.statusLabel || vote.status" /></td>
          <td class="text-end small">{{ vote.cast ?? 0 }} / {{ vote.totalEligible ?? '—' }}</td>
          <td class="text-end">
            <RouterLink :to="`/votes/${vote.id}`" class="btn btn-sm btn-link">进入</RouterLink>
            <button v-if="canCreate && ['Draft', 'Active'].includes(vote.status)" class="btn btn-sm btn-link text-danger" @click="cancelVote(vote)">撤销</button>
          </td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="7" class="empty"><i class="bi bi-check2-square"></i>暂无表决</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="发起表决" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
      <div class="col-12"><label class="form-label small">议题 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">说明</label><textarea v-model="form.description" class="form-control" rows="3"></textarea></div>
      <div class="col-md-4">
        <label class="form-label small">类型</label>
        <select v-model="form.type" class="form-select" @change="onTypeChange">
          <option value="Assembly">全体会员大会表决</option>
          <option value="OrgUnit">机关表决</option>
          <option value="Assent">协赞</option>
          <option value="Confidence">信任表决</option>
          <option value="Recall">罢免</option>
        </select>
      </div>
      <div class="col-md-4">
        <label class="form-label small">通过门槛</label>
        <select v-model="form.threshold" class="form-select">
          <option value="SimpleMajority">过半</option>
          <option value="TwoThirds">三分之二</option>
          <option value="Unanimous">全体一致</option>
        </select>
      </div>
      <div class="col-md-4">
        <label class="form-label small">投票范围</label>
        <select v-model="form.scope" class="form-select" @change="onScopeChange">
          <option value="AllMembers">全体会员</option>
          <option value="OrgUnit">指定机关（含本级）</option>
          <option value="OrgUnitTree">机关及其下级</option>
          <option value="RoleCode">指定职务</option>
        </select>
      </div>
      <div v-if="['OrgUnit', 'OrgUnitTree'].includes(form.scope)" class="col-md-4">
        <label class="form-label small">投票机关 *</label>
        <select v-model="form.orgUnitId" class="form-select">
          <option :value="null">请选择</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div v-if="form.scope === 'RoleCode'" class="col-md-4">
        <label class="form-label small">投票职务 *</label>
        <select v-model="form.roleCode" class="form-select">
          <option value="">请选择</option>
          <option v-for="role in roles" :key="role.id" :value="role.code">{{ role.name }}（{{ role.code }}）</option>
        </select>
      </div>
      <div class="col-md-4"><label class="form-label small">法定人数比例</label><input v-model="form.quorumRatio" type="number" step="0.05" min="0" max="1" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">截止时间 *</label><input v-model="form.deadline" type="datetime-local" class="form-control" /></div>
      <div class="col-md-4 d-flex align-items-end">
        <div class="form-check"><input v-model="form.isAnonymous" class="form-check-input" type="checkbox" id="anon" /><label class="form-check-label small" for="anon">匿名投票</label></div>
      </div>
    </div>
  </AppModal>
</template>

