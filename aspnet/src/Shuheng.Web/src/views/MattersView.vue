<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：MattersView.vue
// 说明：事项中心。按类型、状态、关键字筛选事项，支持 CSV 导出和新建申请；导出沿用当前筛选条件，不绕过详情可见性。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import Pagination from '../components/Pagination.vue'
import StatusBadge from '../components/StatusBadge.vue'

const router = useRouter()
const state = reactive({
  scope: 'mine', status: '', q: '', items: [], total: 0, page: 1, pageSize: 20, error: ''
})
const types = ref([])
const units = ref([])
const showPicker = ref(false)
const showForm = ref(false)
const busy = ref(false)
const activeType = ref(null)
const values = reactive({})
const form = reactive({ title: '', orgUnitId: null })
const formError = ref('')

const scopeTabs = [
  ['mine', '我的事项'],
  ['inbox', '待我办理'],
  ['all', '全部事项']
]

const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)

const grouped = computed(() => {
  const map = new Map()
  for (const type of types.value) {
    const key = type.category || '其它'
    if (!map.has(key)) map.set(key, [])
    map.get(key).push(type)
  }
  return [...map.entries()].map(([category, list]) => ({ category, list }))
})

async function load() {
  state.error = ''
  try {
    const data = await api.get('/matters', {
      scope: state.scope, status: state.status || undefined, q: state.q || undefined,
      page: state.page, pageSize: state.pageSize
    })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

function switchScope(scope) {
  state.scope = scope
  state.page = 1
  load()
}

function exportCsv() {
  const params = new URLSearchParams({ scope: state.scope })
  if (state.status) params.set('status', state.status)
  if (state.q) params.set('q', state.q)
  window.open(`/api/matters/export?${params.toString()}`, '_blank')
}

async function openPicker() {
  formError.value = ''
  try {
    showPicker.value = true
    // 公示版本可能已调整；重新打开时不沿用旧价格，提交时再由服务端比对版本。
    types.value = await api.get('/matters/types')
    if (!units.value.length) units.value = await api.get('/org-units', { operational: true })
  } catch (e) {
    showPicker.value = false
    state.error = e.message
  }
}

function chooseType(type) {
  activeType.value = type
  for (const key of Object.keys(values)) delete values[key]
  formError.value = ''
  try {
    for (const field of JSON.parse(type.formSchema || '[]')) values[field.key] = field.type === 'checkbox' ? false : ''
  } catch {
    formError.value = '该事项的表单定义无法解析，请联系管理员修正后再发起。'
  }
  form.title = ''
  form.orgUnitId = session.user?.orgUnitId || (units.value[0]?.id ?? null)
  showPicker.value = false
  showForm.value = true
}

function schemaOf(type) {
  try { return JSON.parse(type?.formSchema || '[]') } catch { return [] }
}

async function submit() {
  busy.value = true
  formError.value = ''
  try {
    const notice = activeType.value.feeNotice
    if (activeType.value.feeAmount > 0 && (!notice || Date.parse(notice.effectiveAt) > Date.now())) {
      throw new Error('收费标准尚未公示或未生效，请在公示生效后再申请。')
    }
    const created = await api.post('/matters', {
      typeId: activeType.value.id,
      noticeId: notice?.id,
      orgUnitId: Number(form.orgUnitId),
      title: form.title || null,
      formData: JSON.stringify(values)
    })
    showForm.value = false
    router.push(`/matters/${created.id}`)
  } catch (e) { formError.value = e.message } finally { busy.value = false }
}

onMounted(load)
</script>

<template>
  <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
    <div class="btn-group btn-group-sm">
      <button v-for="[value, label] in scopeTabs" :key="value" class="btn"
        :class="state.scope === value ? 'btn-primary' : 'btn-outline-secondary'"
        @click="switchScope(value)">{{ label }}</button>
    </div>
    <div class="d-flex gap-2">
      <select v-model="state.status" class="form-select form-select-sm" style="width: 130px" @change="state.page = 1; load()">
        <option value="">全部状态</option>
        <option value="Submitted">已受理</option>
        <option value="InReview">审批中</option>
        <option value="Approved">已批准</option>
        <option value="Completed">已办结</option>
        <option value="Rejected">已驳回</option>
        <option value="Cancelled">已撤销</option>
        <option value="Archived">已归档</option>
      </select>
      <input v-model="state.q" class="form-control form-control-sm" style="width: 220px"
        placeholder="编号或标题…" @keyup.enter="state.page = 1; load()" />
      <button class="btn btn-sm btn-outline-secondary" @click="state.page = 1; load()"><i class="bi bi-search"></i></button>
      <button class="btn btn-sm btn-outline-secondary" @click="exportCsv" title="按当前筛选导出">
        <i class="bi bi-download me-1"></i>导出
      </button>
      <button class="btn btn-sm btn-primary" @click="openPicker"><i class="bi bi-plus-lg me-1"></i>发起事项</button>
    </div>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <div class="table-responsive">
      <table class="table align-middle mb-0">
        <thead>
          <tr>
            <th>编号</th><th>事项</th><th>类别</th><th>申请人</th><th>办理机关</th>
            <th>进度</th><th>时限</th><th>状态</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in state.items" :key="item.id" style="cursor: pointer" @click="router.push(`/matters/${item.id}`)">
            <td class="mono small">{{ item.code }}</td>
            <td>
              <div class="fw-semibold">{{ item.title }}</div>
              <div class="small muted">{{ item.type }}</div>
            </td>
            <td class="small">{{ item.category }}</td>
            <td class="small">{{ item.applicant }}</td>
            <td class="small">{{ item.orgUnit }}</td>
            <td class="small">{{ item.totalSteps ? `${item.currentStep || 0} / ${item.totalSteps}` : '即办' }}</td>
            <td class="small" :class="{ 'text-danger': item.overdue }">{{ formatDate(item.deadline) }}</td>
            <td><StatusBadge :status="item.status" :label="item.statusLabel" /></td>
          </tr>
        </tbody>
      </table>
    </div>
    <div v-if="!state.items.length" class="empty py-5">
      <i class="bi bi-inbox"></i>
      <div class="mt-2">暂无事项</div>
      <div v-if="state.scope === 'mine'" class="small">可切换到「全部事项」查看，或发起新事项。</div>
    </div>
    <div class="d-flex justify-content-between align-items-center p-3 border-top">
      <span class="small muted">共 {{ state.total }} 件</span>
      <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total"
        @change="(p) => { state.page = p; load() }" />
    </div>
  </div>

  <AppModal v-model="showPicker" title="选择事项类型" size="lg">
    <div v-for="group in grouped" :key="group.category" class="mb-3">
      <div class="small fw-semibold text-secondary mb-2">{{ group.category }}</div>
      <div class="row g-2">
        <div v-for="type in group.list" :key="type.id" class="col-md-6 col-xl-4">
          <button class="type-card w-100 text-start" @click="chooseType(type)">
            <div class="d-flex justify-content-between">
              <strong class="small">{{ type.name }}</strong>
              <span class="mono small muted">{{ type.code }}</span>
            </div>
            <div class="small muted mt-1">{{ type.description }}</div>
            <div class="small mt-2">
              <span class="badge badge-soft me-1">{{ type.slaDays ? type.slaDays + ' 日' : '即时' }}</span>
              <span v-if="type.feeAmount > 0" class="badge badge-soft me-1">{{ type.feeAmount }} 元</span>
              <span v-if="type.certificatePrefix" class="badge badge-soft">出证</span>
            </div>
          </button>
        </div>
      </div>
    </div>
  </AppModal>

  <AppModal v-model="showForm" :title="activeType ? '发起：' + activeType.name : '发起事项'" size="lg" :busy="busy" @confirm="submit">
    <div v-if="formError" class="alert alert-danger py-2 small">{{ formError }}</div>
    <div class="row g-3">
      <div class="col-md-8">
        <label class="form-label small">标题（留空则按表单首项生成）</label>
        <input v-model="form.title" class="form-control" placeholder="简要事由" />
      </div>
      <div class="col-md-4">
        <label class="form-label small">办理机关 *</label>
        <select v-model="form.orgUnitId" class="form-select">
          <option v-for="unit in units" :key="unit.id" :value="unit.id">{{ '　'.repeat(unit.level - 1) }}{{ unit.name }}</option>
        </select>
      </div>
      <div v-for="field in schemaOf(activeType)" :key="field.key" class="col-md-6" :class="{ 'col-12': field.type === 'textarea' }">
        <label class="form-label small">{{ field.label }}<span v-if="field.required" class="text-danger"> *</span></label>
        <select v-if="field.type === 'select'" v-model="values[field.key]" class="form-select">
          <option value="">请选择</option>
          <option v-for="option in field.options || []" :key="option" :value="option">{{ option }}</option>
        </select>
        <textarea v-else-if="field.type === 'textarea'" v-model="values[field.key]" class="form-control" rows="3"></textarea>
        <input v-else-if="field.type === 'number'" v-model="values[field.key]" type="number" class="form-control" />
        <input v-else-if="field.type === 'money'" v-model="values[field.key]" type="number" step="0.01" class="form-control" />
        <input v-else-if="field.type === 'date'" v-model="values[field.key]" type="date" class="form-control" />
        <div v-else-if="field.type === 'checkbox'" class="form-check mt-2">
          <input v-model="values[field.key]" type="checkbox" class="form-check-input" />
        </div>
        <input v-else v-model="values[field.key]" class="form-control" :placeholder="field.placeholder || ''" />
        <div v-if="field.help" class="form-text">{{ field.help }}</div>
      </div>
    </div>
    <div v-if="activeType?.feeAmount > 0" class="alert alert-light border small mt-3 mb-0">
      <strong>应收 {{ activeType.feeAmount }} 元</strong> · {{ activeType.feeNote }}
      <template v-if="activeType.feeNotice">
        <div class="my-1">公示 #{{ activeType.feeNotice.id }} · {{ formatDate(activeType.feeNotice.publishedAt) }} 发布 · {{ formatDate(activeType.feeNotice.effectiveAt) }} 生效</div>
        <div>{{ activeType.feeNotice.terms }}</div>
        <label v-if="activeType.feeNotice.kind === 'Service'" class="mt-2 d-block">服务事项金额（元，须由经办人核实）
          <input v-model.number="values.serviceAmount" class="form-control form-control-sm" type="number" min="0" step="0.01" />
          <span class="form-text">不满 100、500、2,000 元及 2,000 元以上对应的上限为 5、10、20、50 元。</span>
        </label>
      </template>
      <div v-else class="text-danger">尚未公示，请联系工作局。</div>
    </div>
  </AppModal>
</template>

<style scoped>
.type-card {
  border: 1px solid var(--sh-line, #e3e3e3);
  border-radius: 6px;
  padding: 12px;
  background: #fff;
}
.type-card:hover { border-color: var(--sh-gold, #b08a3e); background: #fffdf6; }
</style>

