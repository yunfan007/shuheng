<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：MatterTypesView.vue
// 说明：事项类型配置页。维护表单 schema、审批方式、时限、收费、出证前缀和启停；保存时由后端校验 schema 与审批链，停用不影响历史事项。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'

const items = ref([])
const error = ref('')
const showForm = ref(false)
const busy = ref(false)
const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)

const blank = {
  id: null, code: '', name: '', category: '平台与数字', description: '',
  numberPrefix: 'M', slaDays: 3, approvalMode: 'TargetChain', approverRoleCode: '',
  feeAmount: 0, feeNote: '', feeKind: '', certificatePrefix: '', requiresAttachment: false,
  isActive: true, sortOrder: 100, formSchema: '[\n  {"key":"subject","label":"事由","type":"text","required":true,"title":true}\n]'
}
const form = reactive({ ...blank })

const categories = ['会员与证件', '财务与收费', '文书与档案', '对外与出版', '安全与应急', '组织与清算', '平台与数字']
const modes = [['TargetChain', '目标机关逐级审批'], ['RoleCode', '指定职务审批'], ['Auto', '受理即办（登记/备案）']]

async function load() {
  try {
    items.value = await api.get('/matters/types', { includeInactive: true })
  } catch (e) { error.value = e.message }
}

function openCreate() {
  error.value = ''
  Object.assign(form, blank)
  showForm.value = true
}

function openEdit(type) {
  error.value = ''
  Object.assign(form, {
    ...type,
    feeKind: type.feeNotice?.kind === 'Free' ? '' : type.feeNotice?.kind || '',
    approverRoleCode: type.approverRoleCode || '',
    certificatePrefix: type.certificatePrefix || '',
    feeNote: type.feeNote || ''
  })
  showForm.value = true
}

function addField() {
  try {
    const fields = JSON.parse(form.formSchema || '[]')
    fields.push({ key: `field${fields.length + 1}`, label: '新字段', type: 'text', required: false })
    form.formSchema = JSON.stringify(fields, null, 2)
  } catch { error.value = '当前表单定义不是合法 JSON，无法追加字段。' }
}

async function save() {
  // 收费依据随事项保存，必须在发起和扣款前向申请人公示。
  if (form.feeAmount > 0 && (!form.feeKind || !form.feeNote.trim() || form.feeAmount > 50)) {
    error.value = '请选择收费种类、填写收费依据，单项不得超过 50 元。'
    return
  }
  busy.value = true
  error.value = ''
  try {
    const payload = {
      code: form.code, name: form.name, category: form.category, description: form.description,
      formSchema: form.formSchema, numberPrefix: form.numberPrefix, slaDays: Number(form.slaDays),
      approvalMode: form.approvalMode, approverRoleCode: form.approverRoleCode || null,
      feeAmount: Number(form.feeAmount), feeNote: form.feeNote.trim(), feeKind: form.feeKind,
      certificatePrefix: form.certificatePrefix || null,
      requiresAttachment: !!form.requiresAttachment, isActive: !!form.isActive,
      sortOrder: Number(form.sortOrder)
    }
    if (form.id) await api.put(`/matters/types/${form.id}`, payload)
    else await api.post('/matters/types', payload)
    showForm.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function deactivate(type) {
  if (!confirm(`停用事项类型「${type.name}」？停用后不可再发起，历史事项不受影响。`)) return
  try {
    await api.del(`/matters/types/${type.id}`)
    await load()
  } catch (e) { error.value = e.message }
}

async function cloneType(type) {
  if (!confirm(`复制「${type.name}」为新类型？副本默认停用，便于修改后启用。`)) return
  busy.value = true
  error.value = ''
  try {
    await api.post(`/matters/types/${type.id}/clone`, {})
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

onMounted(load)
</script>

<template>
  <div class="d-flex justify-content-between align-items-center mb-3">
    <div class="muted small">事项类型由数据定义：表单、审批方式、时限、编号、收费、出证均可配置，新增事务无需改代码。</div>
    <button v-if="isAdmin" class="btn btn-sm btn-primary" @click="openCreate"><i class="bi bi-plus-lg me-1"></i>新增类型</button>
  </div>

  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div class="card">
    <div class="table-responsive">
      <table class="table align-middle mb-0">
        <thead>
          <tr><th>代码</th><th>名称</th><th>分类</th><th>审批</th><th>时限</th><th>收费</th><th>出证</th><th class="text-end">已办</th><th>状态</th><th class="text-end">操作</th></tr>
        </thead>
        <tbody>
          <tr v-for="type in items" :key="type.id">
            <td class="mono small">{{ type.code }}</td>
            <td>
              <div class="fw-semibold small">{{ type.name }}</div>
              <div class="small muted">{{ type.description }}</div>
            </td>
            <td class="small">{{ type.category }}</td>
            <td class="small">{{ (modes.find(m => m[0] === type.approvalMode) || [])[1] || type.approvalMode }}</td>
            <td class="small">{{ type.slaDays }} 日</td>
            <td class="small">{{ type.feeAmount > 0 ? type.feeAmount + ' 元' : '—' }}
              <div v-if="type.feeAmount > 0" class="muted">{{ type.feeNotice ? '生效 ' + formatDate(type.feeNotice.effectiveAt) : '待工作局公示' }}</div>
            </td>
            <td class="small mono">{{ type.certificatePrefix || '—' }}</td>
            <td class="text-end small">{{ type.matterCount }}</td>
            <td><span class="badge" :class="type.isActive ? 'text-bg-success' : 'text-bg-secondary'">{{ type.isActive ? '启用' : '停用' }}</span></td>
            <td class="text-end">
              <button v-if="isAdmin" class="btn btn-sm btn-link" @click="openEdit(type)">编辑</button>
              <button v-if="isAdmin" class="btn btn-sm btn-link" @click="cloneType(type)">复制</button>
              <button v-if="isAdmin && type.isActive" class="btn btn-sm btn-link text-danger" @click="deactivate(type)">停用</button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>

  <AppModal v-model="showForm" :title="form.id ? '编辑事项类型' : '新增事项类型'" size="modal-lg" :busy="busy" @confirm="save">
    <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
    <div class="row g-3">
      <div class="col-md-4"><label class="form-label small">代码 *</label><input v-model="form.code" class="form-control mono" /></div>
      <div class="col-md-4"><label class="form-label small">名称 *</label><input v-model="form.name" class="form-control" /></div>
      <div class="col-md-4">
        <label class="form-label small">分类</label>
        <select v-model="form.category" class="form-select">
          <option v-for="c in categories" :key="c" :value="c">{{ c }}</option>
        </select>
      </div>
      <div class="col-12"><label class="form-label small">说明</label><input v-model="form.description" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">编号前缀 *</label><input v-model="form.numberPrefix" class="form-control mono" /></div>
      <div class="col-md-4"><label class="form-label small">办理时限（日）</label><input v-model="form.slaDays" type="number" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">排序</label><input v-model="form.sortOrder" type="number" class="form-control" /></div>
      <div class="col-md-4">
        <label class="form-label small">审批方式</label>
        <select v-model="form.approvalMode" class="form-select">
          <option v-for="m in modes" :key="m[0]" :value="m[0]">{{ m[1] }}</option>
        </select>
      </div>
      <div class="col-md-4" v-if="form.approvalMode === 'RoleCode'">
        <label class="form-label small">职务代码</label>
        <input v-model="form.approverRoleCode" class="form-control mono" placeholder="如 SECRETARY" />
      </div>
      <div class="col-md-4"><label class="form-label small">收费（元）</label><input v-model="form.feeAmount" type="number" min="0" max="50" step="0.01" class="form-control" /></div>
      <div v-if="form.feeAmount > 0" class="col-md-4"><label class="form-label small">收费种类 *</label>
        <select v-model="form.feeKind" class="form-select"><option value="">请选择</option><option value="Membership">会费</option>
          <option value="Service">服务费（含委派任务）</option><option value="Publication">对外出版或发行</option><option value="Copy">约定复制与邮寄成本</option></select>
      </div>
      <div class="col-md-4"><label class="form-label small">收费依据{{ form.feeAmount > 0 ? ' *' : '' }}</label><input v-model="form.feeNote" maxlength="120" class="form-control" placeholder="公示文件或制度条款" /></div>
      <div v-if="form.feeAmount > 0" class="col-12 small text-secondary">收费由中央工作局公示，每人每年累计不超过 100 元。调价预告期为 7 日，服务费为 15 日、每年最多调整两次。会员认证考试免费。</div>
      <div class="col-md-4"><label class="form-label small">出证前缀（留空不出证）</label><input v-model="form.certificatePrefix" class="form-control mono" /></div>
      <div class="col-md-4 d-flex align-items-end gap-4">
        <div class="form-check"><input v-model="form.requiresAttachment" type="checkbox" class="form-check-input" /><label class="form-check-label small">需附件</label></div>
        <div class="form-check"><input v-model="form.isActive" type="checkbox" class="form-check-input" /><label class="form-check-label small">启用</label></div>
      </div>
      <div class="col-12">
        <div class="d-flex justify-content-between">
          <label class="form-label small">表单定义（JSON 数组）</label>
          <button class="btn btn-sm btn-link p-0" @click="addField">追加字段</button>
        </div>
        <textarea v-model="form.formSchema" class="form-control mono" rows="9"></textarea>
        <div class="form-text">字段属性：key、label、type（text/textarea/number/money/date/select/checkbox）、required、options、title、placeholder、help。</div>
      </div>
    </div>
  </AppModal>
</template>
