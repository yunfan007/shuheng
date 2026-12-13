<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：OrgUnitsView.vue
// 说明：机关树页。展示机关层级、类型、席位策略和启停；大会、常委会、审计席、中央工作局为特设机构，不能任意新建、改性质或停用。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'

const units = ref([])
const error = ref('')
const showForm = ref(false)
const busy = ref(false)
const form = reactive({ id: null, name: '', shortName: '', code: '', description: '', type: 'Department', parentId: null, sortOrder: 0 })

const types = [
  ['Assembly', '全体会员大会'], ['StandingCommittee', '大会常务机构'], ['Bureau', '中央工作局'],
  ['Committee', '中央工作委员会'], ['Secretariat', '中央秘书处'], ['AuditBoard', '审计席'],
  ['Corps', '工作团'], ['Agency', '特别公署'], ['Department', '部门'], ['Branch', '分支机构']
]

const selectionLabels = { Appointed: '任命', Elected: '选举', Succession: '继承', ExOfficio: '当然' }
const seatPolicyLabels = { Unlimited: '不限', Max: '上限', Fixed: '固定' }
const governanceTypes = ['Assembly', 'StandingCommittee', 'AuditBoard']
// 与后端 OrgUnitRules.IsProtectedBody 保持一致：议事/监督机构和中央工作局不能在界面上改名、改性质、改上级或停用。
function isLocked(unit) { return governanceTypes.includes(unit.type) || unit.code === 'BUREAU' }

const canAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)

async function load() {
  try {
    units.value = await api.get('/org-units')
  } catch (e) {
    error.value = e.message
  }
}

function openCreate(parent = null) {
  Object.assign(form, {
    id: null, name: '', shortName: '', code: '',
    description: '', type: 'Department',
    parentId: parent ? parent.id : null, sortOrder: 0
  })
  showForm.value = true
}

function openEdit(unit) {
  Object.assign(form, {
    id: unit.id, name: unit.name, shortName: unit.shortName, code: unit.code,
    description: unit.description, type: unit.type, parentId: unit.parentId, sortOrder: unit.sortOrder
  })
  showForm.value = true
}

async function save() {
  busy.value = true
  try {
    // 编辑与新建共用表单；提交前去掉本地 id 字段，避免把主键混进可修改字段。
    const payload = { ...form, parentId: form.parentId ? Number(form.parentId) : null, sortOrder: Number(form.sortOrder) }
    delete payload.id
    if (form.id) await api.put(`/org-units/${form.id}`, payload)
    else await api.post('/org-units', payload)
    showForm.value = false
    await load()
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}

async function deactivate(unit) {
  if (!confirm(`停用机关「${unit.name}」？`)) return
  try {
    await api.del(`/org-units/${unit.id}`)
    await load()
  } catch (e) {
    error.value = e.message
  }
}

onMounted(load)
</script>

<template>
  <div class="d-flex justify-content-between align-items-center mb-3">
    <div class="muted small">机关为树状结构。上级机关管理员对本机关及全部下级有管辖权。</div>
    <button v-if="canAdmin" class="btn btn-sm btn-primary" @click="openCreate()"><i class="bi bi-plus-lg me-1"></i>设立机关</button>
  </div>

  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div class="card">
    <div class="table-responsive">
      <table class="table align-middle mb-0">
        <thead><tr><th>机关</th><th>代码</th><th>类型</th><th>层级</th><th>席位</th><th class="text-end">会员</th><th class="text-end">管理员</th><th>状态</th><th class="text-end">操作</th></tr></thead>
        <tbody>
          <tr v-for="unit in units" :key="unit.id">
            <td>
              <span :style="{ paddingLeft: (unit.level - 1) * 18 + 'px' }">
                <i v-if="unit.level > 1" class="bi bi-arrow-return-right me-1 text-secondary"></i>
                {{ unit.name }}
                <span class="muted small">{{ unit.shortName }}</span>
              </span>
            </td>
            <td class="mono small">{{ unit.code }}</td>
            <td class="small">{{ (types.find(t => t[0] === unit.type) || [])[1] || unit.type }}</td>
            <td class="small">{{ unit.level }}</td>
            <td class="small">
              <template v-if="unit.seatLimit">
                {{ unit.seatsFilled || 0 }}/{{ unit.seatLimit }}
                <span class="badge badge-soft ms-1">{{ seatPolicyLabels[unit.seatPolicy] || unit.seatPolicy }}</span>
                <div class="text-secondary">{{ selectionLabels[unit.selectionMode] || unit.selectionMode }}
                  <span v-if="unit.termMonths"> · {{ unit.termMonths }} 月/届</span>
                </div>
              </template>
              <span v-else class="muted">不限</span>
            </td>
            <td class="text-end">{{ unit.memberCount }}</td>
            <td class="text-end">{{ unit.adminCount }}</td>
            <td><span class="badge" :class="unit.isActive ? 'text-bg-success' : 'text-bg-secondary'">{{ unit.isActive ? '在用' : '停用' }}</span></td>
            <td class="text-end">
              <button v-if="canAdmin && !isLocked(unit)" class="btn btn-sm btn-link" @click="openCreate(unit)">设下级</button>
              <button v-if="canAdmin" class="btn btn-sm btn-link" @click="openEdit(unit)">编辑</button>
              <button v-if="canAdmin && unit.isActive && !isLocked(unit)" class="btn btn-sm btn-link text-danger" @click="deactivate(unit)">停用</button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>

  <AppModal v-model="showForm" :title="form.id ? '编辑机关' : '设立机关'" :busy="busy" @confirm="save">
    <div class="row g-3">
      <div class="col-md-6"><label class="form-label small">名称 *</label><input v-model="form.name" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">简称</label><input v-model="form.shortName" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">代码 *</label><input v-model="form.code" class="form-control mono" /></div>
      <div class="col-md-6">
        <label class="form-label small">类型</label>
        <select v-model="form.type" class="form-select" :disabled="isLocked(form)">
          <option v-for="t in types" :key="t[0]" :value="t[0]"
            :disabled="(governanceTypes.includes(t[0]) || t[0] === 'Bureau') && (!form.id || form.type !== t[0])">{{ t[1] }}</option>
        </select>
        <div v-if="form.type === 'Assembly'" class="form-text">全体会员大会非常设，不隶属于任何机关，也不作为入会申请目标。</div>
        <div v-else-if="form.type === 'StandingCommittee'" class="form-text">常委会由全体会员大会选举产生，最多五席、每届三个月、最多连任四届。</div>
        <div v-else-if="form.type === 'AuditBoard'" class="form-text">审计席由全体会员大会选举产生，固定二席、每届一年、最多连任二届。</div>
        <div v-else-if="form.code === 'BUREAU'" class="form-text">中央工作局固定由会长、副会长二席组成，不得增补或裁撤。</div>
      </div>
      <div class="col-md-6">
        <label class="form-label small">上级机关</label>
        <select v-model="form.parentId" class="form-select" :disabled="isLocked(form)">
          <option :value="null">（顶级）</option>
          <option v-for="unit in units.filter(u => u.id !== form.id && !governanceTypes.includes(u.type))" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-6"><label class="form-label small">排序</label><input v-model="form.sortOrder" type="number" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">说明</label><textarea v-model="form.description" class="form-control" rows="2"></textarea></div>
    </div>
  </AppModal>
</template>

