<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：DocumentsView.vue
// 说明：文书与印章页。上传文书、维护版本和可见范围，办理用印、归档、撤销；草稿不能直接生效，已生效文书实质字段冻结。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 20, q: '', category: '', error: '' })
const orgUnits = ref([])
const showUpload = ref(false)
const showDetail = ref(false)
const showEdit = ref(false)
const detail = ref(null)
const busy = ref(false)
const fileInput = ref(null)
const editForm = reactive({
  title: '', description: '', visibility: 'All', status: 'Draft', version: '1.0',
  visibleOrgUnitIds: '', visibleMemberIds: ''
})
const form = reactive({
  title: '', category: '', description: '', classification: 'Internal', visibility: 'All',
  ownerOrgUnitId: null, visibleOrgUnitIds: '', visibleMemberIds: ''
})
const stampForm = reactive({ stampName: '中央秘书处', posX: 420, posY: 680, page: 1, signature: '' })

async function load() {
  try {
    const data = await api.get('/documents', { q: state.q, category: state.category, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

async function openDetail(item) {
  try {
    detail.value = await api.get(`/documents/${item.id}`)
    showDetail.value = true
  } catch (e) { state.error = e.message }
}

async function upload() {
  const file = fileInput.value?.files?.[0]
  if (!file) { state.error = '请选择文件。'; return }
  busy.value = true
  try {
    const data = new FormData()
    data.append('file', file)
    data.append('title', form.title || file.name)
    data.append('category', form.category)
    data.append('description', form.description)
    data.append('classification', form.classification)
    data.append('visibility', form.visibility)
    if (form.ownerOrgUnitId) data.append('ownerOrgUnitId', form.ownerOrgUnitId)
    // 只有“指定人员”才需要可见名单；其他范围传了也会被后端忽略，这里主动不传避免误以为是白名单。
    if (form.visibility === 'Specific') {
      data.append('visibleOrgUnitIds', form.visibleOrgUnitIds)
      data.append('visibleMemberIds', form.visibleMemberIds)
    }
    await api.upload('/documents', data)
    showUpload.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function stamp() {
  busy.value = true
  try {
    await api.post(`/documents/${detail.value.id}/stamps`, {
      ...stampForm, posX: Number(stampForm.posX), posY: Number(stampForm.posY), page: Number(stampForm.page)
    })
    detail.value = await api.get(`/documents/${detail.value.id}`)
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

function openEdit() {
  Object.assign(editForm, {
    title: detail.value.title,
    description: detail.value.description || '',
    visibility: detail.value.visibility,
    version: detail.value.version,
    visibleOrgUnitIds: detail.value.visibleOrgUnitIds || '',
    visibleMemberIds: detail.value.visibleMemberIds || ''
  })
  showEdit.value = true
}

async function saveEdit() {
  busy.value = true
  try {
    await api.put(`/documents/${detail.value.id}`, {
      title: editForm.title,
      description: editForm.description,
      visibility: editForm.visibility,
      version: editForm.version,
      visibleOrgUnitIds: editForm.visibleOrgUnitIds,
      visibleMemberIds: editForm.visibleMemberIds
    })
    showEdit.value = false
    detail.value = await api.get(`/documents/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function archive() {
  if (!confirm('归档后文书不再作为现行文书流通，确认？')) return
  try {
    // 归档是状态迁移，不删除文件；历史版本和用印记录仍保留，便于追溯。
    await api.put(`/documents/${detail.value.id}`, { status: 'Archived' })
    detail.value = await api.get(`/documents/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message }
}

async function revoke() {
  if (!confirm('撤销后文书不再流通，确认？')) return
  try {
    await api.del(`/documents/${detail.value.id}`)
    detail.value = await api.get(`/documents/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message }
}

onMounted(async () => {
  await load()
  try { orgUnits.value = await api.get('/org-units', { operational: true }) } catch { /* ignore */ }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <input v-model="state.q" class="form-control form-control-sm" style="max-width: 220px" placeholder="标题 / 编号" @keyup.enter="state.page = 1; load()" />
    <input v-model="state.category" class="form-control form-control-sm" style="max-width: 160px" placeholder="类别" @keyup.enter="state.page = 1; load()" />
    <button class="btn btn-sm btn-outline-secondary" @click="state.page = 1; load()"><i class="bi bi-search"></i></button>
    <button class="btn btn-sm btn-primary ms-auto" @click="showUpload = true"><i class="bi bi-upload me-1"></i>上传文书</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>编号</th><th>标题</th><th>类别</th><th>密级</th><th>版本</th><th>用印</th><th>状态</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td class="mono small">{{ item.code }}</td>
          <td>
            <button class="btn btn-link p-0 text-decoration-none" @click="openDetail(item)">{{ item.title }}</button>
            <div class="small muted">{{ item.category }} · {{ item.uploader }}</div>
          </td>
          <td class="small">{{ item.category }}</td>
          <td><span class="badge" :class="item.classification === 'Secret' ? 'text-bg-danger' : item.classification === 'Internal' ? 'badge-soft' : 'text-bg-light'">{{ item.classification }}</span></td>
          <td class="small mono">{{ item.version }}</td>
          <td class="small">{{ item.stamps }} 枚</td>
          <td><StatusBadge :status="item.status" :label="item.statusLabel" /></td>
          <td class="text-end"><a class="btn btn-sm btn-link" :href="`/api/documents/${item.id}/download`">下载</a></td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="8" class="empty"><i class="bi bi-file-earmark-lock"></i>暂无可见文书</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showUpload" title="上传文书" size="modal-lg" :busy="busy" @confirm="upload">
    <div class="row g-3">
      <div class="col-12">
        <label class="form-label small">文件 *（PDF / Word / 图片 / 文本等，50MB 内）</label>
        <input ref="fileInput" type="file" class="form-control" />
      </div>
      <div class="col-md-8"><label class="form-label small">标题 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">类别</label><input v-model="form.category" class="form-control" placeholder="通知 / 决议 / 函" /></div>
      <div class="col-md-4">
        <label class="form-label small">密级</label>
        <select v-model="form.classification" class="form-select">
          <option value="Public">公开</option><option value="Internal">内部</option><option value="Secret">机密</option>
        </select>
      </div>
      <div class="col-md-4">
        <label class="form-label small">可见范围</label>
        <select v-model="form.visibility" class="form-select">
          <option value="All">全体会员</option><option value="OrgUnit">本机关</option><option value="Specific">指定人员</option>
        </select>
      </div>
      <div v-if="form.visibility === 'Specific'" class="col-md-4">
        <label class="form-label small">可见机关编号（逗号分隔）</label>
        <input v-model="form.visibleOrgUnitIds" class="form-control" placeholder="如 2,3" />
      </div>
      <div v-if="form.visibility === 'Specific'" class="col-md-4">
        <label class="form-label small">可见会员编号（逗号分隔）</label>
        <input v-model="form.visibleMemberIds" class="form-control" placeholder="如 1,5" />
      </div>
      <div class="col-md-4">
        <label class="form-label small">所属机关</label>
        <select v-model="form.ownerOrgUnitId" class="form-select">
          <option :value="null">—</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-12"><label class="form-label small">说明</label><textarea v-model="form.description" class="form-control" rows="2"></textarea></div>
    </div>
  </AppModal>

  <AppModal v-model="showDetail" :title="detail?.title || '文书'" size="modal-lg">
    <div v-if="detail">
      <div class="row small g-2 mb-3">
        <div class="col-md-4"><span class="muted">编号：</span><span class="mono">{{ detail.code }}</span></div>
        <div class="col-md-4"><span class="muted">版本：</span>{{ detail.version }}</div>
        <div class="col-md-4"><span class="muted">密级：</span>{{ detail.classification }}</div>
        <div class="col-md-4"><span class="muted">文件：</span>{{ detail.fileName }}</div>
        <div class="col-md-4"><span class="muted">大小：</span>{{ detail.fileSize }} 字节</div>
        <div class="col-md-4"><span class="muted">生效：</span>{{ formatDate(detail.effectiveAt, false) }}</div>
        <div class="col-12"><span class="muted">说明：</span>{{ detail.description || '—' }}</div>
      </div>

      <div class="section-title">用印记录</div>
      <ul class="list-group mb-3">
        <li v-for="s in detail.stamps || []" :key="s.id" class="list-group-item small">
          {{ s.stampName }} · 第 {{ s.page }} 页 ({{ s.posX }}, {{ s.posY }}) · {{ formatDate(s.createdAt) }}
        </li>
        <li v-if="!(detail.stamps || []).length" class="list-group-item small muted">尚未用印</li>
      </ul>

      <div class="border-top pt-3">
        <div class="section-title">用印</div>
        <div class="row g-2">
          <div class="col-md-6"><input v-model="stampForm.stampName" class="form-control form-control-sm" placeholder="印章名称" /></div>
          <div class="col-md-2"><input v-model="stampForm.posX" type="number" class="form-control form-control-sm" placeholder="X" /></div>
          <div class="col-md-2"><input v-model="stampForm.posY" type="number" class="form-control form-control-sm" placeholder="Y" /></div>
          <div class="col-md-2"><input v-model="stampForm.page" type="number" min="1" class="form-control form-control-sm" placeholder="页" /></div>
          <div class="col-12"><input v-model="stampForm.signature" class="form-control form-control-sm" placeholder="签名（可选，ASCII armored）" /></div>
        </div>
        <div class="d-flex justify-content-between mt-2">
          <a class="btn btn-sm btn-outline-primary" :href="`/api/documents/${detail.id}/download`">下载</a>
          <div class="d-flex gap-2">
            <button v-if="detail.canEdit && detail.status !== 'Revoked'" class="btn btn-sm btn-outline-primary" @click="openEdit">编辑</button>
            <button v-if="detail.canEdit && detail.status === 'Effective'" class="btn btn-sm btn-outline-secondary" @click="archive">归档</button>
            <button v-if="detail.status !== 'Revoked' && detail.status !== 'Archived'" class="btn btn-sm btn-outline-danger" @click="revoke">撤销</button>
            <button v-if="detail.canStamp" class="btn btn-sm btn-primary" :disabled="busy" @click="stamp">用印</button>
          </div>
        </div>
      </div>
    </div>
  </AppModal>

  <AppModal v-model="showEdit" title="编辑文书" size="modal-lg" :busy="busy" @confirm="saveEdit">
    <div class="row g-3">
      <div class="col-md-8"><label class="form-label small">标题 *</label><input v-model="editForm.title" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">版本</label><input v-model="editForm.version" class="form-control" /></div>
      <div class="col-md-4">
        <label class="form-label small">可见范围</label>
        <select v-model="editForm.visibility" class="form-select">
          <option value="All">全体会员</option><option value="OrgUnit">本机关</option><option value="Specific">指定人员</option>
        </select>
      </div>
      <div v-if="editForm.visibility === 'Specific'" class="col-md-4">
        <label class="form-label small">可见机关编号</label><input v-model="editForm.visibleOrgUnitIds" class="form-control" />
      </div>
      <div v-if="editForm.visibility === 'Specific'" class="col-md-4">
        <label class="form-label small">可见会员编号</label><input v-model="editForm.visibleMemberIds" class="form-control" />
      </div>
      <div class="col-12"><label class="form-label small">说明</label><textarea v-model="editForm.description" class="form-control" rows="3"></textarea></div>
    </div>
  </AppModal>
</template>

