<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ElectionsView.vue
// 说明：选举页。覆盖常委会、审计席等选举机构，以及会长/副会长继承：原任者指定候选人、全员投票产生继承人，再由原任者发出继承命令；撤销继承恢复原任者。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { hasRole, session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const items = ref([])
const error = ref('')
const notice = ref('')
const showForm = ref(false)
const showCandidate = ref(false)
const busy = ref(false)
const active = ref(null)
const candidates = ref([])
const form = reactive({
  year: new Date().getFullYear(), title: '', startAt: '', deadline: '',
  kind: 'StandingCommittee', orgUnitId: null, seatCount: 5, termMonths: 3, maxConsecutiveTerms: 4
})
const candidateForm = reactive({ memberId: null, isNominated: true, platform: '' })
const startForm = reactive({ deadline: '', quorumRatio: 0.5 })
const members = ref([])
const orgUnits = ref([])

const electedUnits = computed(() => orgUnits.value.filter(u => u.selectionMode === 'Elected' && u.isActive !== false))

const kindLabels = {
  StandingCommittee: '全体会员大会常务机构', Auditor: '审计席',
  PresidentSuccessor: '会长继承', ViceSuccessor: '副会长继承',
  Other: '其他选举'
}

function applyKindDefaults() {
  if (form.kind === 'StandingCommittee') Object.assign(form, { orgUnitId: null, seatCount: 5, termMonths: 3, maxConsecutiveTerms: 4 })
  else if (form.kind === 'Auditor') Object.assign(form, { orgUnitId: null, seatCount: 2, termMonths: 12, maxConsecutiveTerms: 2 })
  else if (form.kind === 'PresidentSuccessor' || form.kind === 'ViceSuccessor') {
    Object.assign(form, { orgUnitId: null, seatCount: 1, termMonths: null, maxConsecutiveTerms: null })
  } else {
    form.orgUnitId = electedUnits.value[0]?.id || null
    applyOrgDefaults()
  }
}

function applyOrgDefaults() {
  const unit = electedUnits.value.find(u => u.id === form.orgUnitId)
  if (!unit) return
  Object.assign(form, {
    seatCount: unit.seatLimit || 1,
    termMonths: unit.termMonths || null,
    maxConsecutiveTerms: unit.maxConsecutiveTerms || null
  })
}

const canManage = computed(() => session.user?.isAdmin || session.user?.isFounder)
const isSuccession = computed(() => ['PresidentSuccessor', 'ViceSuccessor'].includes(active.value?.kind))
const canDesignate = computed(() => {
  if (!active.value) return false
  if (active.value.kind === 'PresidentSuccessor') return hasRole('FOUNDER') && active.value.incumbentMemberId === session.user?.id
  if (active.value.kind === 'ViceSuccessor') return hasRole('VICE_FOUNDER') && active.value.incumbentMemberId === session.user?.id
  return false
})
const canEditCandidates = computed(() => isSuccession.value ? canDesignate.value : canManage.value)
const isSelfCandidate = computed(() => candidates.value.some(c => c.memberId === session.user?.id))
const canSelfNominate = computed(() => !isSuccession.value && !isSelfCandidate.value &&
  ['Preparation', 'Candidates'].includes(active.value?.status) && session.user?.id != null)

const statusLabels = {
  Preparation: '筹备', Candidates: '提名中', Voting: '投票中', Completed: '已完成', Cancelled: '已取消'
}

async function load() {
  try {
    const [elections, units] = await Promise.all([api.get('/elections'), api.get('/org-units')])
    items.value = elections
    orgUnits.value = units
  } catch (e) { error.value = e.message }
}

async function openDetail(election) {
  active.value = election
  try {
    const detail = await api.get(`/elections/${election.id}`)
    active.value = detail
    candidates.value = detail.candidates || []
    if ((canManage.value || canDesignate.value) && !members.value.length) members.value = (await api.get('/members', { pageSize: 200 })).items
    startForm.deadline = new Date(Date.now() + 72 * 3600 * 1000).toISOString().slice(0, 16)
    showCandidate.value = true
  } catch (e) { error.value = e.message }
}

async function create() {
  if (!form.title.trim()) { error.value = '选举名称不可为空。'; return }
  if (!form.deadline) { error.value = '请选择投票截止时间。'; return }
  if (new Date(form.deadline) <= new Date()) { error.value = '截止时间应晚于当前时间。'; return }
  busy.value = true
  try {
    await api.post('/elections', {
      year: Number(form.year), title: form.title, kind: form.kind,
      orgUnitId: form.kind === 'Other' ? Number(form.orgUnitId) || null : null,
      seatCount: Number(form.seatCount) || null,
      termMonths: form.termMonths ? Number(form.termMonths) : null,
      maxConsecutiveTerms: form.maxConsecutiveTerms ? Number(form.maxConsecutiveTerms) : null,
      startAt: form.startAt ? new Date(form.startAt).toISOString() : null,
      deadline: form.deadline ? new Date(form.deadline).toISOString() : null
    })
    showForm.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function addCandidate() {
  busy.value = true
  try {
    await api.post(`/elections/${active.value.id}/candidates`, {
      memberId: Number(candidateForm.memberId), isNominated: candidateForm.isNominated, platform: candidateForm.platform
    })
    const detail = await api.get(`/elections/${active.value.id}`)
    candidates.value = detail.candidates || []
    active.value = detail
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function selfNominate() {
  busy.value = true
  try {
    await api.post(`/elections/${active.value.id}/candidates`, {
      memberId: session.user.id, isNominated: false, platform: ''
    })
    const detail = await api.get(`/elections/${active.value.id}`)
    candidates.value = detail.candidates || []
    active.value = detail
    notice.value = '已登记自荐，等候秘书处公布候选人名单。'
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function removeCandidate(candidate) {
  if (!confirm(`从候选人名单中删除 ${candidate.name || candidate.handle}？`)) return
  try {
    await api.del(`/elections/${active.value.id}/candidates/${candidate.id}`)
    const detail = await api.get(`/elections/${active.value.id}`)
    candidates.value = detail.candidates || []
    active.value = detail
  } catch (e) { error.value = e.message }
}

async function start() {
  if (!startForm.deadline) { error.value = '请选择投票截止时间。'; return }
  if (!confirm('开始投票后将生成候选人选项，确认？')) return
  try {
    const detail = await api.post(`/elections/${active.value.id}/start`, {
      threshold: 'SimpleMajority',
      quorumRatio: Number(startForm.quorumRatio),
      deadline: new Date(startForm.deadline).toISOString(),
      scope: 'AllMembers',
      orgUnitId: null
    })
    showCandidate.value = false
    await load()
    if (detail?.voteId) window.location.href = `/votes/${detail.voteId}`
  } catch (e) { error.value = e.message }
}

async function cancelElection() {
  if (!confirm('取消选举将同时撤销正在进行的关联表决，确认？')) return
  try {
    await api.post(`/elections/${active.value.id}/cancel`)
    showCandidate.value = false
    await load()
  } catch (e) { error.value = e.message }
}

async function inheritCommand() {
  if (!confirm(`确认发出继承命令，由 ${active.value.heir || '当选继承人'} 继承「${active.value.title}」？`)) return
  busy.value = true
  try {
    await api.post(`/elections/${active.value.id}/inherit-command`)
    const detail = await api.get(`/elections/${active.value.id}`)
    active.value = detail
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function revokeInheritance() {
  if (!confirm('撤销继承后原任者复职，继承人仍保留候选资格。确认？')) return
  busy.value = true
  try {
    await api.post(`/elections/${active.value.id}/inherit-revoke`)
    const detail = await api.get(`/elections/${active.value.id}`)
    active.value = detail
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

onMounted(load)
</script>

<template>
  <div class="d-flex justify-content-between align-items-center mb-3">
    <div class="small muted">依纲要「选举」章：常委会每届三个月、最多连任四届，成员不超过五人；审计员二人、每届一年、最多连任二届。候选人须入会满六个月且最近六个月无生效违规记录。</div>
    <button v-if="canManage" class="btn btn-sm btn-primary" @click="showForm = true"><i class="bi bi-plus-lg me-1"></i>设立选举</button>
  </div>

  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <div class="row g-3">
    <div v-for="item in items" :key="item.id" class="col-md-6 col-xl-4">
      <div class="card h-100">
        <div class="card-body">
          <div class="d-flex justify-content-between">
            <span class="mono small text-secondary">{{ item.year }} 年</span>
            <StatusBadge :status="item.status" :label="statusLabels[item.status] || item.status" />
          </div>
          <h6 class="mt-2">{{ item.title }}</h6>
          <div class="small muted">
            {{ kindLabels[item.kind] || item.kind }} · 应选 {{ item.seatCount }} 席
            <span v-if="item.termMonths"> · 每届 {{ item.termMonths }} 个月</span>
          </div>
          <div class="small muted">
            候选人 {{ item.candidates ?? 0 }} 人<span v-if="item.winner"> · 领先 {{ item.winner }}</span>
          </div>
          <div class="small text-secondary mt-2">截止 {{ formatDate(item.deadline) }}</div>
          <button v-if="canManage || ['Preparation', 'Candidates'].includes(item.status)" class="btn btn-sm btn-outline-primary mt-3" @click="openDetail(item)">
            {{ ['Preparation', 'Candidates'].includes(item.status) ? '管理候选人' : '查看选举' }}
          </button>
        </div>
      </div>
    </div>
    <div v-if="!items.length" class="col-12"><div class="empty"><i class="bi bi-award"></i>暂无选举</div></div>
  </div>

  <AppModal v-model="showForm" title="设立选举" :busy="busy" @confirm="create">
    <div class="row g-3">
      <div class="col-md-4"><label class="form-label small">年份</label><input v-model="form.year" type="number" class="form-control" /></div>
      <div class="col-md-8"><label class="form-label small">名称 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-md-6">
        <label class="form-label small">选举机构 *</label>
        <select v-model="form.kind" class="form-select" @change="applyKindDefaults">
          <option value="StandingCommittee">全体会员大会常务机构</option>
          <option value="Auditor">审计席</option>
          <option v-if="hasRole('FOUNDER')" value="PresidentSuccessor">会长继承（限原任者）</option>
          <option v-if="hasRole('VICE_FOUNDER')" value="ViceSuccessor">副会长继承（限原任者）</option>
          <option value="Other">其他选举</option>
        </select>
      </div>
      <div v-if="form.kind === 'Other'" class="col-md-6">
        <label class="form-label small">选举机构（须为选举产生）</label>
        <select v-model="form.orgUnitId" class="form-select" @change="applyOrgDefaults">
          <option :value="null">请选择</option>
          <option v-for="u in electedUnits" :key="u.id" :value="u.id">{{ u.name }}</option>
        </select>
      </div>
      <div class="col-md-2"><label class="form-label small">应选席位</label><input v-model="form.seatCount" type="number" min="1" class="form-control" /></div>
      <div class="col-md-2"><label class="form-label small">每届月数</label><input v-model="form.termMonths" type="number" min="1" class="form-control" /></div>
      <div class="col-md-2"><label class="form-label small">最多连任</label><input v-model="form.maxConsecutiveTerms" type="number" min="1" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">开始时间</label><input v-model="form.startAt" type="datetime-local" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">截止时间</label><input v-model="form.deadline" type="datetime-local" class="form-control" /></div>
      <div class="col-12"><div class="alert alert-light border py-2 small mb-0">
        常委会固定最多 5 席、任期 3 个月、最多连任 4 届；审计席固定 2 席、任期 12 个月、最多连任 2 届。这些上限由纲要固定，超过会被拒绝。
        会长、副会长为终身职位，仅由其原任者指定三名以上继承候选人，经全体会员投票选出继承人后，再由原任者发出继承命令。
      </div></div>
    </div>
  </AppModal>

  <AppModal v-model="showCandidate" :title="active?.title || '候选人'" size="modal-lg">
    <div v-if="active">
      <div class="alert alert-light border py-2 small">
        {{ kindLabels[active.kind] || active.kind }}
        <span v-if="active.orgUnit"> · {{ active.orgUnit }}</span>
        · 应选 {{ active.seatCount }} 席
        <span v-if="active.termMonths"> · 每届 {{ active.termMonths }} 个月</span>
        <span v-if="active.maxConsecutiveTerms"> · 最多连任 {{ active.maxConsecutiveTerms }} 届</span>
        <span v-if="active.resultAppliedAt" class="text-success"> · 已写入任职</span>
      </div>
      <div v-if="isSuccession" class="alert alert-light border py-2 small">
        原任：{{ active.incumbent || '—' }}
        <span class="mx-1">·</span>
        继承人：{{ active.heir || '尚未选出' }}
        <span v-if="active.isInherited" class="text-success ms-1">继承已生效</span>
        <div class="text-secondary mt-1">继承选举只产生继承人；须由原任者发出继承命令，职务方发生移转。原任者撤销后即行复职，继承人仍保留候选资格。</div>
      </div>
      <ul class="list-group mb-3">
        <li v-for="c in candidates" :key="c.id" class="list-group-item d-flex justify-content-between align-items-center">
          <span>{{ c.name || c.memberName }} <span class="small muted">{{ c.platform }}</span>
            <span class="small text-secondary ms-2">{{ c.voteCount || 0 }} 票</span>
            <span class="small text-secondary ms-2">已任 {{ c.priorTerms || 0 }} 届</span></span>
          <span class="d-flex gap-2 align-items-center">
            <span class="badge badge-soft">{{ c.isNominated ? '提名' : '自荐' }}</span>
            <button v-if="canEditCandidates && ['Preparation', 'Candidates'].includes(active.status)"
              class="btn btn-sm btn-link text-danger p-0" @click="removeCandidate(c)">删除</button>
          </span>
        </li>
        <li v-if="!candidates.length" class="list-group-item muted small">尚无候选人</li>
      </ul>

      <div v-if="canSelfNominate" class="d-flex justify-content-end mt-2">
        <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="selfNominate">
          <i class="bi bi-person-plus me-1"></i>自荐为候选人
        </button>
      </div>

      <div v-if="canEditCandidates && ['Preparation', 'Candidates'].includes(active.status)" class="row g-2 align-items-end">
        <div class="col-md-5">
          <label class="form-label small">会员</label>
          <select v-model="candidateForm.memberId" class="form-select form-select-sm">
            <option :value="null">请选择</option>
            <option v-for="m in members" :key="m.id" :value="m.id">{{ m.displayName }}（{{ m.handle }}）</option>
          </select>
        </div>
        <div class="col-md-5"><label class="form-label small">政纲</label><input v-model="candidateForm.platform" class="form-control form-control-sm" /></div>
        <div class="col-md-2"><button class="btn btn-sm btn-primary w-100" :disabled="!candidateForm.memberId || busy" @click="addCandidate">加入</button></div>
      </div>
      <div v-if="canManage && ['Preparation', 'Candidates'].includes(active.status)" class="border-top mt-3 pt-3">
        <div class="section-title">投票设置</div>
        <div class="alert alert-light border py-2 small mb-2">全体会员大会选举，全体在册会员一人一票；不限定机关或职务。</div>
        <div class="row g-2">
          <div class="col-md-4">
            <label class="form-label small">法定人数比例</label>
            <input v-model="startForm.quorumRatio" type="number" step="0.05" min="0" max="1" class="form-control form-control-sm" />
          </div>
          <div class="col-md-5">
            <label class="form-label small">截止时间</label>
            <input v-model="startForm.deadline" type="datetime-local" class="form-control form-control-sm" />
          </div>
        </div>
      </div>
    </div>

    <template #footer>
      <button class="btn btn-sm btn-outline-secondary" @click="showCandidate = false">关闭</button>
      <button v-if="active?.canInherit" class="btn btn-sm btn-success" :disabled="busy" @click="inheritCommand">发出继承命令</button>
      <button v-if="active?.isInherited && active?.incumbentMemberId === session.user?.id" class="btn btn-sm btn-outline-warning" :disabled="busy" @click="revokeInheritance">撤销继承</button>
      <button v-if="canManage && !['Completed', 'Cancelled'].includes(active?.status)" class="btn btn-sm btn-outline-danger" @click="cancelElection">取消选举</button>
      <button v-if="canManage && ['Preparation', 'Candidates'].includes(active?.status)" class="btn btn-sm btn-outline-primary" @click="start">开始投票</button>
    </template>
  </AppModal>
</template>

