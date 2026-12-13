<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：CertificationsView.vue
// 说明：认证与证书页。维护认证项目、级别与前置关系，查看持有人并办理核发、续期、暂停、恢复、撤销；前置级别不能成环。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const certifications = ref([])
const holders = ref([])
const error = ref('')
const notice = ref('')
const showIssue = ref(false)
const showCreate = ref(false)
const busy = ref(false)
const members = ref([])
const issueForm = reactive({ memberId: null, certificationId: null, levelRank: 1 })
const createForm = reactive({
  code: '', name: '', category: 'Technology', basis: '', description: '', subjects: '',
  levels: [
    { name: '初级', rank: 1, prerequisiteLevel: '', validMonths: 36, passScore: 96 },
    { name: '中级', rank: 2, prerequisiteLevel: '初级', validMonths: 36, passScore: 96 },
    { name: '高级', rank: 3, prerequisiteLevel: '中级', validMonths: 36, passScore: 96 }
  ]
})
const verifyNo = ref('')
const verifyResult = ref(null)

const statusLabels = { Valid: '有效', Suspended: '已暂停', Revoked: '已撤销', Expired: '已过期' }
const categoryLabels = { Typesetting: '排版', Technology: '科技', Arts: '文艺', General: '通用' }
const canAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
const selectedCert = computed(() => certifications.value.find((c) => c.id === issueForm.certificationId))

async function load() {
  try {
    certifications.value = await api.get('/certifications')
    holders.value = await api.get('/certifications/holders')
  } catch (e) { error.value = e.message }
}

async function createCertification() {
  busy.value = true
  try {
    await api.post('/certifications', {
      code: createForm.code,
      name: createForm.name,
      category: createForm.category,
      basis: createForm.basis,
      description: createForm.description,
      levels: createForm.levels.map((l) => ({
        name: l.name,
        rank: Number(l.rank),
        prerequisiteLevel: l.prerequisiteLevel || '',
        validMonths: Number(l.validMonths),
        passScore: Number(l.passScore)
      })),
      subjects: createForm.subjects.split(/[，,\n]/).map((s) => s.trim()).filter(Boolean)
    })
    showCreate.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

function addLevel() {
  const rank = createForm.levels.length + 1
  const previous = createForm.levels[createForm.levels.length - 1]
  createForm.levels.push({ name: '', rank, prerequisiteLevel: previous?.name || '', validMonths: 36, passScore: 96 })
}
function removeLevel(index) { createForm.levels.splice(index, 1) }

async function issue() {
  busy.value = true
  try {
    const result = await api.post('/certifications/holders', {
      memberId: Number(issueForm.memberId),
      certificationId: Number(issueForm.certificationId),
      levelRank: Number(issueForm.levelRank)
    })
    notice.value = `已核发证书 ${result.certificateNo}`
    showIssue.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function renew(holder) {
  try { await api.post(`/certifications/holders/${holder.id}/renew`); await load() } catch (e) { error.value = e.message }
}

async function suspend(holder) {
  const reason = prompt('暂停理由')
  if (reason === null) return
  try { await api.post(`/certifications/holders/${holder.id}/suspend`, { reason }); await load() } catch (e) { error.value = e.message }
}

async function resume(holder) {
  try { await api.post(`/certifications/holders/${holder.id}/resume`); await load() } catch (e) { error.value = e.message }
}

async function revoke(holder) {
  const reason = prompt('撤销理由')
  if (reason === null) return
  try { await api.post(`/certifications/holders/${holder.id}/revoke`, { reason }); await load() } catch (e) { error.value = e.message }
}

async function verify() {
  verifyResult.value = null
  try { verifyResult.value = await api.get(`/certifications/verify/${encodeURIComponent(verifyNo.value.trim())}`) } catch (e) { error.value = e.message }
}

onMounted(async () => {
  await load()
  if (canAdmin.value) {
    try { members.value = (await api.get('/members', { pageSize: 200 })).items } catch { /* ignore */ }
  }
})
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <div class="d-flex justify-content-between align-items-center mb-3">
    <div class="small muted">认证依设置令设立，分初、中、高三级；高级须先取得中级。证书可对外验真。</div>
    <div class="d-flex gap-2">
      <button v-if="canAdmin" class="btn btn-sm btn-outline-primary" @click="showCreate = true">设立认证</button>
      <button v-if="canAdmin" class="btn btn-sm btn-primary" @click="showIssue = true">核发证书</button>
    </div>
  </div>

  <div class="row g-3 mb-4">
    <div v-for="cert in certifications" :key="cert.id" class="col-md-6 col-xl-4">
      <div class="card h-100">
        <div class="card-body">
          <div class="d-flex justify-content-between">
            <span class="mono small text-secondary">{{ cert.code }}</span>
            <span class="badge badge-soft">{{ categoryLabels[cert.category] || cert.category }}</span>
          </div>
          <h6 class="mt-2">{{ cert.name }}</h6>
          <div class="small muted">{{ cert.basis }}</div>
          <ul class="list-unstyled mt-3 mb-0 small">
            <li v-for="level in cert.levels" :key="level.id" class="d-flex justify-content-between py-1 border-bottom">
              <span>{{ level.name }}（L{{ level.rank }}）</span>
              <span class="text-secondary">有效 {{ level.validMonths }} 月 · 及格 {{ level.passScore }}</span>
            </li>
          </ul>
          <div class="small text-secondary mt-2">在册持证人 {{ cert.holders }} · 科目 {{ cert.subjects.length }}</div>
        </div>
      </div>
    </div>
    <div v-if="!certifications.length" class="col-12"><div class="empty"><i class="bi bi-patch-check"></i>尚无认证项目</div></div>
  </div>

  <div class="row g-3">
    <div class="col-lg-8">
      <div class="card">
        <div class="card-header"><i class="bi bi-person-vcard"></i>持证人</div>
        <div class="table-responsive">
          <table class="table mb-0 align-middle">
            <thead><tr><th>证书编号</th><th>持证人</th><th>认证 · 级别</th><th>有效期</th><th>状态</th><th class="text-end">操作</th></tr></thead>
            <tbody>
              <tr v-for="holder in holders" :key="holder.id">
                <td class="mono small">{{ holder.certificateNo }}</td>
                <td class="small">{{ holder.holder }}</td>
                <td class="small">{{ holder.certification }} · {{ holder.level }}</td>
                <td class="small" :class="{ 'text-danger': holder.expired }">{{ formatDate(holder.expiresAt, false) }}</td>
                <td><StatusBadge :status="holder.status" :label="statusLabels[holder.status] || holder.status" /></td>
                <td v-if="canAdmin" class="text-end">
                  <button v-if="holder.status === 'Valid' || holder.status === 'Expired'" class="btn btn-sm btn-link" @click="renew(holder)">换发</button>
                  <button v-if="holder.status === 'Valid'" class="btn btn-sm btn-link" @click="suspend(holder)">暂停</button>
                  <button v-if="holder.status === 'Suspended'" class="btn btn-sm btn-link" @click="resume(holder)">恢复</button>
                  <button v-if="holder.status !== 'Revoked'" class="btn btn-sm btn-link text-danger" @click="revoke(holder)">撤销</button>
                </td>
                <td v-else></td>
              </tr>
              <tr v-if="!holders.length"><td colspan="6" class="empty">尚无持证人</td></tr>
            </tbody>
          </table>
        </div>
      </div>
    </div>

    <div class="col-lg-4">
      <div class="card">
        <div class="card-header">证书验真</div>
        <div class="card-body">
          <div class="input-group input-group-sm">
            <input v-model="verifyNo" class="form-control mono" placeholder="证书编号" />
            <button class="btn btn-outline-primary" @click="verify">查询</button>
          </div>
          <div v-if="verifyResult" class="alert mt-3 mb-0 small" :class="verifyResult.valid ? 'alert-success' : 'alert-warning'">
            <div><strong>{{ verifyResult.valid ? '证书有效' : '证书无效' }}</strong> · {{ verifyResult.reason }}</div>
            <div v-if="verifyResult.certification">
              {{ verifyResult.certification }} · {{ verifyResult.level }} · {{ verifyResult.holder }}
            </div>
            <div v-if="verifyResult.expiresAt">有效期至 {{ formatDate(verifyResult.expiresAt, false) }}</div>
          </div>
        </div>
      </div>
    </div>
  </div>

  <AppModal v-model="showCreate" title="设立认证项目" size="modal-lg" :busy="busy" @confirm="createCertification">
    <div class="row g-3">
      <div class="col-md-4"><label class="form-label small">认证代码 *</label><input v-model="createForm.code" class="form-control" placeholder="如 TYPESET" /></div>
      <div class="col-md-8"><label class="form-label small">认证名称 *</label><input v-model="createForm.name" class="form-control" /></div>
      <div class="col-md-4">
        <label class="form-label small">类别</label>
        <select v-model="createForm.category" class="form-select">
          <option value="Typesetting">排版</option><option value="Technology">科技</option>
          <option value="Arts">文艺</option><option value="General">通用</option>
        </select>
      </div>
      <div class="col-md-8"><label class="form-label small">依据</label><input v-model="createForm.basis" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">说明</label><input v-model="createForm.description" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">科目（逗号分隔）</label><input v-model="createForm.subjects" class="form-control" placeholder="如 版面设计，字体规范" /></div>
      <div class="col-12">
        <div class="d-flex justify-content-between align-items-center mb-2">
          <label class="form-label small mb-0">级别设置 *</label>
          <button class="btn btn-sm btn-outline-secondary" @click="addLevel">增一级</button>
        </div>
        <div v-for="(level, index) in createForm.levels" :key="index" class="row g-2 align-items-end mb-2">
          <div class="col-md-3"><input v-model="level.name" class="form-control form-control-sm" placeholder="级别名" /></div>
          <div class="col-md-2"><input v-model="level.rank" type="number" class="form-control form-control-sm" placeholder="序号" /></div>
          <div class="col-md-3"><input v-model="level.prerequisiteLevel" class="form-control form-control-sm" placeholder="前置级别（可空）" /></div>
          <div class="col-md-2"><input v-model="level.validMonths" type="number" class="form-control form-control-sm" placeholder="有效月数" /></div>
          <div class="col-md-1"><input v-model="level.passScore" type="number" class="form-control form-control-sm" placeholder="及格" /></div>
          <div class="col-md-1"><button class="btn btn-sm btn-outline-danger" @click="removeLevel(index)">×</button></div>
        </div>
      </div>
    </div>
  </AppModal>

  <AppModal v-model="showIssue" title="核发证书" :busy="busy" @confirm="issue">
    <div class="mb-3">
      <label class="form-label small">持证人</label>
      <select v-model="issueForm.memberId" class="form-select">
        <option :value="null">请选择</option>
        <option v-for="m in members" :key="m.id" :value="m.id">{{ m.displayName }}（{{ m.handle }}）</option>
      </select>
    </div>
    <div class="mb-3">
      <label class="form-label small">认证项目</label>
      <select v-model="issueForm.certificationId" class="form-select">
        <option :value="null">请选择</option>
        <option v-for="cert in certifications" :key="cert.id" :value="cert.id">{{ cert.name }}</option>
      </select>
    </div>
    <div>
      <label class="form-label small">级别</label>
      <select v-model="issueForm.levelRank" class="form-select">
        <option v-for="level in (selectedCert?.levels || [])" :key="level.id" :value="level.rank">{{ level.name }}</option>
      </select>
    </div>
  </AppModal>
</template>

