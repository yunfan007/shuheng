<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：MeetingsView.vue
// 说明：会议列表。按机关和状态查看会议，有管辖权的会员可召集会议；会议开始、取消、闭会均受状态机约束。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate, notifyError } from '../api'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 20, error: '' })
const orgUnits = ref([])
const showCreate = ref(false)
const busy = ref(false)
const form = reactive({ title: '', description: '', orgUnitId: null, scheduledAt: '', agenda: '', participantIds: [] })
const memberOptions = ref([])
const memberQuery = ref('')

// 受邀会员可以是本机关之外的成员；后端会重新校验在册状态并发送会议邀请通知。
async function searchMembers() {
  try {
    const data = await api.get('/members', { q: memberQuery.value.trim(), status: 'Active', pageSize: 50 })
    const selected = new Set(form.participantIds)
    // 已勾选的会员即使不在当前搜索结果里也保留在选项中，避免搜索后看不见已选人员。
    const selectedRows = memberOptions.value.filter((m) => selected.has(m.id) && !data.items.some((x) => x.id === m.id))
    memberOptions.value = [...data.items, ...selectedRows]
  } catch { /* 会员检索失败不阻断会议表单其他字段填写 */ }
}

async function load() {
  try {
    const data = await api.get('/meetings', { page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

async function submit() {
  if (!form.title.trim()) return notifyError('会议名称不可为空。')
  // 召集机关决定谁有主持权；普通会员不能凭空召集，最终由后端校验其是否在该机关管辖范围内。
  if (!form.orgUnitId) return notifyError('请选择召集机关。')
  const scheduledAt = new Date(form.scheduledAt)
  if (!form.scheduledAt || Number.isNaN(scheduledAt.getTime())) return notifyError('请选择有效的开会时间。')
  busy.value = true
  try {
    await api.post('/meetings', {
      ...form,
      orgUnitId: Number(form.orgUnitId),
      scheduledAt: scheduledAt.toISOString()
    })
    showCreate.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

onMounted(async () => {
  await load()
  try { orgUnits.value = await api.get('/org-units', { operational: true }) } catch { /* ignore */ }
  await searchMembers()
})
</script>

<template>
  <div class="d-flex justify-content-between align-items-center mb-3">
    <div class="small muted">会议依机关召集。开会后可在会议室即时发言，闭会时录入纪要。</div>
    <button class="btn btn-sm btn-primary" @click="showCreate = true"><i class="bi bi-plus-lg me-1"></i>召集会议</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>会议</th><th>机关</th><th>召集人</th><th>时间</th><th>状态</th><th class="text-end">参加</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td>
            <RouterLink :to="`/meetings/${item.id}`" class="text-decoration-none fw-semibold">{{ item.title }}</RouterLink>
            <div class="small muted">{{ (item.agenda || '').slice(0, 50) }}</div>
          </td>
          <td class="small">{{ item.orgUnit }}</td>
          <td class="small">{{ item.host }}</td>
          <td class="small text-secondary">{{ formatDate(item.scheduledAt) }}</td>
          <td><StatusBadge :status="item.status" :label="item.statusLabel" /></td>
          <td class="text-end small">{{ item.participants }}</td>
          <td class="text-end"><RouterLink :to="`/meetings/${item.id}`" class="btn btn-sm btn-link">进入</RouterLink></td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="7" class="empty"><i class="bi bi-camera-video"></i>暂无会议</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="召集会议" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
      <div class="col-12"><label class="form-label small">会议名称 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-md-6">
        <label class="form-label small">召集机关 *</label>
        <select v-model="form.orgUnitId" class="form-select">
          <option :value="null">请选择</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-6"><label class="form-label small">开会时间 *</label><input v-model="form.scheduledAt" type="datetime-local" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">议题</label><textarea v-model="form.agenda" class="form-control" rows="3"></textarea></div>
      <div class="col-12"><label class="form-label small">说明</label><input v-model="form.description" class="form-control" /></div>
      <div class="col-12">
        <label class="form-label small">受邀参会人员（可选，可多选）</label>
        <input v-model="memberQuery" class="form-control form-control-sm" placeholder="输入姓名或会内称谓搜索在册会员" @input="searchMembers" />
        <div class="border rounded p-2 mt-2" style="max-height: 180px; overflow-y: auto">
          <div v-if="!memberOptions.length" class="small muted">没有匹配的在册会员</div>
          <div v-for="m in memberOptions" :key="m.id" class="form-check">
            <input :id="`meeting-invite-${m.id}`" v-model="form.participantIds" class="form-check-input" type="checkbox" :value="m.id" />
            <label class="form-check-label small" :for="`meeting-invite-${m.id}`">{{ m.displayName }} <span class="muted">（{{ m.handle }}）</span></label>
          </div>
        </div>
        <div class="form-text">已选 {{ form.participantIds.length }} 人；受邀者可在会议详情签到入场，未签到前不计入在场名单。</div>
      </div>
    </div>
  </AppModal>
</template>

