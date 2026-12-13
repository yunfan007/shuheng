<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：MembersView.vue
// 说明：会员名录与职务页。区分普通会员、护航人员和机构成员；会长/副会长席位只能继承，选举席位不能普通免职，专门职务只能挂法定机关。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 20, q: '', status: '', category: '', error: '' })
const orgUnits = ref([])
const roles = ref([])
const detail = ref(null)
const showDetail = ref(false)
const showCreate = ref(false)
const showEdit = ref(false)
const showAppoint = ref(false)
const busy = ref(false)

// 后端枚举以字符串返回，但表单用数字索引绑定；这里统一转回数字，兼容旧数据直接返回数字的情况。
const categories = [
  { value: 0, label: '普通会员' },
  { value: 1, label: '护航人员' },
  { value: 2, label: '机构成员' }
]
const categoryValue = (value) => ({ Client: 0, Escort: 1, Institutional: 2 }[value] ?? (Number(value) || 0))
const createForm = reactive({ handle: '', email: '', password: '', displayName: '', category: 0, orgUnitId: null, contact: '' })
const editForm = reactive({ id: null, displayName: '', nickname: '', email: '', contact: '', category: 0, orgUnitId: null, status: 'Active' })
const statusOptions = [
  { value: 'Active', label: '在册' }, { value: 'Suspended', label: '停权' }
]
const appointForm = reactive({ memberId: null, roleId: null, orgUnitId: null, note: '' })

const canAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)

async function load() {
  state.error = ''
  try {
    const data = await api.get('/members', { page: state.page, pageSize: state.pageSize, q: state.q, status: state.status, category: state.category })
    state.items = data.items
    state.total = data.total
  } catch (e) {
    state.error = e.message
  }
}

async function openDetail(member) {
  try {
    detail.value = await api.get(`/members/${member.id}`)
    showDetail.value = true
  } catch (e) {
    state.error = e.message
  }
}

async function openAppoint(member) {
  appointForm.memberId = member.id
  appointForm.orgUnitId = member.orgUnitId || null
  showAppoint.value = true
  await openDetail(member)
}

async function submitCreate() {
  busy.value = true
  try {
    // 只有机构成员才提交机关；普通会员和护航人员必须保持“不加入机关”，不能把空值或旧选中值误传成归属。
    await api.post('/members', {
      ...createForm,
      category: Number(createForm.category),
      orgUnitId: Number(createForm.category) === 2 && createForm.orgUnitId ? Number(createForm.orgUnitId) : null
    })
    showCreate.value = false
    Object.assign(createForm, { handle: '', email: '', password: '', displayName: '', category: 0, orgUnitId: null, contact: '' })
    await load()
  } catch (e) {
    state.error = e.message
  } finally {
    busy.value = false
  }
}

function openEdit(member) {
  Object.assign(editForm, {
    id: member.id,
    displayName: member.displayName || '',
    nickname: member.nickname || member.handle || '',
    email: member.email || '',
    contact: member.contact || '',
    category: categoryValue(member.category),
    orgUnitId: member.orgUnitId || null,
    status: member.status || 'Active'
  })
  showEdit.value = true
}

async function submitEdit() {
  busy.value = true
  try {
    await api.put(`/members/${editForm.id}`, {
      displayName: editForm.displayName,
      nickname: editForm.nickname,
      email: editForm.email,
      contact: editForm.contact,
      category: Number(editForm.category),
      orgUnitId: Number(editForm.category) === 2 && editForm.orgUnitId ? Number(editForm.orgUnitId) : null,
      status: editForm.status
    })
    showEdit.value = false
    await load()
    if (detail.value?.id === editForm.id) detail.value = await api.get(`/members/${editForm.id}`)
  } catch (e) {
    state.error = e.message
  } finally {
    busy.value = false
  }
}

async function submitAppoint() {
  busy.value = true
  try {
    // 前端只负责收集“谁、什么职务、哪个机关”；席位上限、选举/继承席位、专门职务归属等硬规则全部由后端裁决。
    await api.post('/members/appointments', {
      memberId: appointForm.memberId,
      roleId: Number(appointForm.roleId),
      orgUnitId: appointForm.orgUnitId ? Number(appointForm.orgUnitId) : null,
      note: appointForm.note
    })
    showAppoint.value = false
    await load()
  } catch (e) {
    state.error = e.message
  } finally {
    busy.value = false
  }
}

async function revoke(appointment) {
  if (!confirm('确认免去该职务？')) return
  try {
    // 免职是软撤销：后端写 RevokedAt/EndAt，保留任职历史；选举或继承席位会被拒绝，须走罢免、改选或继承程序。
    await api.del(`/members/appointments/${appointment.id}`)
    if (detail.value) detail.value = await api.get(`/members/${detail.value.id}`)
    await load()
  } catch (e) {
    state.error = e.message
  }
}

async function resetPassword(member) {
  if (!confirm(`重置 ${member.displayName} 的口令为初始口令？`)) return
  try {
    const result = await api.post(`/members/${member.id}/reset-password`)
    alert(`临时口令：${result.temporaryPassword || result.password || '已重置'}`)
  } catch (e) {
    state.error = e.message
  }
}

onMounted(async () => {
  await load()
  try {
    orgUnits.value = await api.get('/org-units', { operational: true })
    if (canAdmin.value) roles.value = await api.get('/members/roles')
  } catch (e) { /* 权限不足时忽略 */ }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <input v-model="state.q" class="form-control form-control-sm" style="max-width: 220px" placeholder="称谓 / 姓名 / 邮箱" @keyup.enter="state.page = 1; load()" />
    <select v-model="state.status" class="form-select form-select-sm" style="max-width: 140px" @change="state.page = 1; load()">
      <option value="">全部状态</option>
      <option value="Active">在册</option>
      <option value="Pending">待审批</option>
      <option value="Suspended">停权</option>
      <option value="Banned">封禁</option>
      <option value="Expelled">除名</option>
    </select>
    <select v-model="state.category" class="form-select form-select-sm" style="max-width: 140px" @change="state.page = 1; load()">
      <option value="">全部类别</option>
      <option v-for="item in categories" :key="item.value" :value="String(item.value)">{{ item.label }}</option>
    </select>
    <button class="btn btn-sm btn-outline-secondary" @click="state.page = 1; load()"><i class="bi bi-search"></i></button>
    <div class="ms-auto d-flex gap-2">
      <button v-if="canAdmin" class="btn btn-sm btn-primary" @click="showCreate = true"><i class="bi bi-person-plus me-1"></i>新增会员</button>
    </div>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <div class="table-responsive">
      <table class="table align-middle mb-0">
        <thead>
          <tr><th>会内称谓</th><th>姓名</th><th>类别</th><th>机关</th><th>状态</th><th>职务</th><th>加入</th><th class="text-end">操作</th></tr>
        </thead>
        <tbody>
          <tr v-for="member in state.items" :key="member.id">
            <td><span class="mono">{{ member.handle }}</span></td>
            <td>{{ member.displayName }}</td>
            <td class="small">{{ member.categoryLabel || '普通会员' }}</td>
            <td class="small">{{ member.orgUnit || '不加入机关' }}</td>
            <td><StatusBadge :status="member.status" :label="member.statusLabel" /></td>
            <td class="small">{{ (member.roles || []).join('、') || '—' }}</td>
            <td class="small text-secondary">{{ formatDate(member.joinedAt, false) }}</td>
            <td class="text-end">
              <button class="btn btn-sm btn-link" @click="openDetail(member)">详情</button>
              <button v-if="canAdmin" class="btn btn-sm btn-link" @click="openEdit(member)">编辑</button>
              <button v-if="canAdmin" class="btn btn-sm btn-link" @click="openAppoint(member)">任命</button>
              <button v-if="canAdmin" class="btn btn-sm btn-link text-danger" @click="resetPassword(member)">重置口令</button>
            </td>
          </tr>
          <tr v-if="!state.items.length"><td colspan="8" class="empty"><i class="bi bi-people"></i>无符合条件之会员</td></tr>
        </tbody>
      </table>
    </div>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="新增会员" size="modal-lg" :busy="busy" @confirm="submitCreate">
    <div class="row g-3">
      <div class="col-md-6"><label class="form-label small">会内称谓 *</label><input v-model="createForm.handle" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">法定邮箱 *</label><input v-model="createForm.email" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">初始口令 *</label><input v-model="createForm.password" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">显示名</label><input v-model="createForm.displayName" class="form-control" /></div>
      <div class="col-md-6">
        <label class="form-label small">会员类别 *</label>
        <select v-model.number="createForm.category" class="form-select">
          <option v-for="item in categories" :key="item.value" :value="item.value">{{ item.label }}</option>
        </select>
      </div>
      <div v-if="createForm.category === 2" class="col-md-6">
        <label class="form-label small">所属机关 *</label>
        <select v-model="createForm.orgUnitId" class="form-select" required>
          <option :value="null" disabled>请选择</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-6"><label class="form-label small">联络方式</label><input v-model="createForm.contact" class="form-control" /></div>
    </div>
  </AppModal>

  <AppModal v-model="showEdit" title="编辑会员" size="modal-lg" :busy="busy" @confirm="submitEdit">
    <div class="row g-3">
      <div class="col-md-6"><label class="form-label small">姓名</label><input v-model="editForm.displayName" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">会内称谓</label><input v-model="editForm.nickname" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">法定邮箱</label><input v-model="editForm.email" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">联络方式</label><input v-model="editForm.contact" class="form-control" /></div>
      <div class="col-md-6">
        <label class="form-label small">会员类别</label>
        <select v-model.number="editForm.category" class="form-select">
          <option v-for="item in categories" :key="item.value" :value="item.value">{{ item.label }}</option>
        </select>
        <div class="form-text">改为普通会员或护航人员会解除机关归属。</div>
      </div>
      <div v-if="editForm.category === 2" class="col-md-6">
        <label class="form-label small">所属机关 *</label>
        <select v-model="editForm.orgUnitId" class="form-select" required>
          <option :value="null" disabled>请选择</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-6">
        <label class="form-label small">会员状态</label>
        <select v-model="editForm.status" class="form-select">
          <option v-if="!['Active','Suspended'].includes(editForm.status)" :value="editForm.status" disabled>{{ editForm.status }}（须依专门程序变更）</option>
          <option v-for="item in statusOptions" :key="item.value" :value="item.value">{{ item.label }}</option>
        </select>
        <div class="form-text">封禁、除名须经纪律与全体会员表决；此处只保留在册／停权。</div>
      </div>
    </div>
  </AppModal>

  <AppModal v-model="showDetail" :title="detail ? `${detail.displayName} · ${detail.handle}` : '会员详情'" size="modal-lg">
    <div v-if="detail">
      <div class="row small g-2 mb-3">
        <div class="col-md-4"><span class="muted">类别：</span>{{ detail.categoryLabel || '普通会员' }}</div>
        <div class="col-md-4"><span class="muted">机关：</span>{{ detail.orgUnit || '不加入机关' }}</div>
        <div class="col-md-4"><span class="muted">邮箱：</span>{{ detail.email }}</div>
        <div class="col-md-4"><span class="muted">状态：</span><StatusBadge :status="detail.status" :label="detail.statusLabel" /></div>
        <div class="col-md-4"><span class="muted">加入：</span>{{ formatDate(detail.joinedAt, false) }}</div>
        <div class="col-md-4"><span class="muted">最近登录：</span>{{ formatDate(detail.lastLoginAt) }}</div>
        <div class="col-md-4"><span class="muted">动态口令：</span>{{ detail.totpEnabled ? '已启用' : '未启用' }}</div>
      </div>
      <div class="section-title">任职</div>
      <ul class="list-group">
        <li v-for="item in detail.appointments || []" :key="item.id" class="list-group-item d-flex justify-content-between align-items-center">
          <span>{{ item.roleName }} <span class="muted small">· {{ item.orgUnit || '全会' }} · {{ formatDate(item.startAt, false) }} 起</span>
            <span v-if="item.electionSeat" class="badge badge-soft ms-2">选举/继承席位</span>
          </span>
          <button v-if="canAdmin && !item.endAt && !item.electionSeat" class="btn btn-sm btn-outline-danger" @click="revoke(item)">免职</button>
        </li>
        <li v-if="!(detail.appointments || []).length" class="list-group-item muted small">尚无任职</li>
      </ul>
    </div>
  </AppModal>

  <AppModal v-model="showAppoint" title="任命职务" :busy="busy" @confirm="submitAppoint">
    <div class="mb-3">
      <label class="form-label small">职务 *</label>
      <select v-model="appointForm.roleId" class="form-select">
        <option :value="null">请选择</option>
        <option v-for="role in roles" :key="role.id" :value="role.id">{{ role.name }}（{{ role.code }}）</option>
      </select>
    </div>
    <div class="mb-3">
      <label class="form-label small">机关范围</label>
      <select v-model="appointForm.orgUnitId" class="form-select">
        <option :value="null">全会</option>
        <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
      </select>
    </div>
    <div>
      <label class="form-label small">备注</label>
      <input v-model="appointForm.note" class="form-control" />
    </div>
  </AppModal>
</template>

