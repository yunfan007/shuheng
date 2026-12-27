<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：DisciplineView.vue
// 说明：司法案件工作台。覆盖分级受理、审判组织、起诉送达、证据质证、听证笔录、审判、公示、上诉与再审、执行与异议、赦免、调解、抗诉、回避与不受欢迎名单。
// 维护：接口路径以 /api/judicial 为准；修改状态机时同步 PHP 版同名页面与手册。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const items = ref([])
const offenses = ref([])
const members = ref([])
const mediations = ref([])
const protests = ref([])
const recusals = ref([])
const unwelcome = ref([])
const error = ref('')
const notice = ref('')
const busy = ref(false)
const showReport = ref(false)
const showDetail = ref(false)
const detail = ref(null)
const tab = ref('file')
const appealText = ref('')
const appealGrounds = ref('')

const statusLabels = {
  Filed: '已立案', PreliminaryReview: '初步审查', Accepted: '已受理', Indicted: '已起诉',
  Investigating: '调查中', Hearing: '听证中', Trial: '审判中', Decided: '已决', Appealed: '上诉/申诉中',
  Retrial: '再审中', Executing: '执行中', Closed: '已结案', Rejected: '不予受理',
  NoViolation: '无违规', Pardoned: '已赦免'
}
const sanctionLabels = {
  None: '免罚', Warning: '警告', Fine: '罚金', Suspension: '停权', Expulsion: '除名',
  Confiscation: '没收个人所得', RightsDeprivation: '剥夺权利', Guarantee: '保证书',
  UnwelcomeList: '不受欢迎名单', ExpulsionSuspended: '开除缓期执行'
}
const typeLabels = { Report: '检举', SelfComplaint: '自诉', Prosecution: '公诉' }
const levelLabels = { Simple: '简单程序', Normal: '一般程序', Complex: '复杂程序' }
const appealKindLabels = { Appeal: '上诉', Review: '复核', Retrial: '再审' }
const decisionLabels = { Pending: '待决', Uphold: '维持', Revoke: '撤销', Modify: '变更', Remand: '发回重审', NoViolation: '无违规' }
const evidenceLabels = {
  Document: '书证', ElectronicData: '电子数据', AudioVideo: '视听资料', WitnessStatement: '证人证言',
  PartyStatement: '当事人陈述', ExpertOpinion: '鉴定意见', InspectionRecord: '勘验笔录',
  MeetingRecord: '会议记录', Transcript: '转录记录', PlatformRecord: '平台记录', Other: '其他'
}

const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
// 原审判决后冻结证据、听证与审判入口；依法进入再审时由服务端重新开放再审卷宗。
const canAmendRecord = computed(() => !detail.value?.judgmentAt || detail.value?.status === 'Retrial')

const reportForm = reactive({
  type: 'Report', subjectHandle: '', summary: '', evidence: '', anonymous: true,
  offenseCode: '', proposedSanction: 'Warning', fineAmount: 0, suspensionDays: 0, confiscation: false
})
const acceptForm = reactive({ procedureLevel: 'Normal', offenseCode: '', proposedSanction: 'Warning', fineAmount: 0, suspensionDays: 0, confiscation: false, note: '' })
const panelForm = reactive({ judgeIds: [], juryIds: [] })
const indictmentForm = reactive({ charges: '', proposedSanction: 'Warning', fineAmount: 0, suspensionDays: 0, confiscation: false, defenseDays: 3 })
const serviceForm = reactive({ docType: '权利告知书', method: 'Platform', deadlineDays: 3, note: '' })
const evidenceForm = reactive({ type: 'Document', title: '', source: '', description: '', filePath: '', hash: '', exhibitNo: '', isSealed: false })
// 司法听证默认闭门，涉及匿名举报时后端也会强制闭门；公开是明确的例外选择。
const hearingForm = reactive({ hearingAt: '', isPublic: false, participants: '' })
const recordForm = reactive({ heldAt: '', presidedById: null, participants: '', isPublic: false, transcript: '', statements: '', evidenceNote: '', finalStatement: '', absentNote: '' })
const trialForm = reactive({ judgmentNo: '', judgmentSummary: '', judgmentReasoning: '', decision: '', sanctionType: 'Warning', fineAmount: 0, suspensionDays: 0, confiscation: false, unwelcomeMonths: 0, guaranteeRequired: false })
const trialVotes = ref([])
const publishForm = reactive({ publicSummary: '' })
const executeForm = reactive({ measures: '', fineAmount: 0, finePaid: 0, note: '', suspendedUntil: '' })
const reviewForm = reactive({ decisionType: 'Uphold', decision: '' })
const retrialGrounds = ref('')
const objectionForm = reactive({ reason: '' })
const objectionDecision = reactive({ decision: '' })
const pardonForm = reactive({ type: 'Special', reason: '', scope: '', orderText: '' })
const mediationForm = reactive({ respondentHandle: '', subject: '' })
const mediatorForm = reactive({ mediatorId: null })
const protestForm = reactive({ scope: '', grounds: '' })
const recusalForm = reactive({ caseId: null, targetMemberId: null, reason: '' })

async function load() {
  try {
    const data = await api.get('/judicial', { scope: isAdmin.value ? 'all' : 'mine', pageSize: 100 })
    items.value = data.items
    error.value = ''
  } catch (e) { error.value = e.message }
}

async function loadAux() {
  if (!isAdmin.value) return
  try {
    const [o, m, med, pro, rec, unw] = await Promise.all([
      api.get('/judicial/offenses'), api.get('/members', { pageSize: 200 }),
      api.get('/judicial/mediations'), api.get('/judicial/protests').catch(() => []),
      api.get('/judicial/recusals'), api.get('/judicial/unwelcome')
    ])
    offenses.value = o
    members.value = m.items
    mediations.value = med
    protests.value = pro
    recusals.value = rec
    unwelcome.value = unw
  } catch (e) { /* 辅助模块按权限隐藏，不阻断主案卷 */ }
}

async function report() {
  busy.value = true
  try {
    await api.post('/judicial', { ...reportForm, fineAmount: Number(reportForm.fineAmount || 0), suspensionDays: Number(reportForm.suspensionDays || 0) })
    showReport.value = false
    notice.value = '案件已立案'
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function openDetail(item) {
  try {
    detail.value = await api.get(`/judicial/${item.id}`)
    tab.value = 'file'
    appealText.value = ''
    appealGrounds.value = ''
    trialVotes.value = (detail.value.panel || []).map(p => ({
      memberId: p.memberId,
      role: p.role,
      roleLabel: p.role === 'Jury' ? '裁决团' : (p.role === 'Presiding' ? '审判长' : '审判员'),
      vote: p.vote || 'Guilty',
      opinion: p.opinion || ''
    }))
    Object.assign(acceptForm, {
      procedureLevel: detail.value.procedureLevel || 'Normal', offenseCode: detail.value.offenseCode || '',
      proposedSanction: detail.value.proposedSanction || 'Warning', fineAmount: detail.value.fineAmount || 0,
      suspensionDays: detail.value.suspensionDays || 0, confiscation: !!detail.value.confiscation,
      note: detail.value.procedureNote || ''
    })
    Object.assign(indictmentForm, {
      charges: detail.value.chargesJson ? '（已在卷）' : '', proposedSanction: detail.value.proposedSanction || 'Warning',
      fineAmount: detail.value.fineAmount || 0, suspensionDays: detail.value.suspensionDays || 0,
      confiscation: !!detail.value.confiscation, defenseDays: 3
    })
    Object.assign(trialForm, {
      judgmentNo: detail.value.judgmentNo || '', judgmentSummary: detail.value.judgmentSummary || '',
      judgmentReasoning: detail.value.judgmentReasoning || '', decision: detail.value.decision || '',
      sanctionType: detail.value.sanctionType || 'Warning', fineAmount: detail.value.fineAmount || 0,
      suspensionDays: detail.value.suspensionDays || 0, confiscation: !!detail.value.confiscation,
      unwelcomeMonths: detail.value.unwelcomeMonths || 0, guaranteeRequired: !!detail.value.guaranteeRequired
    })
    Object.assign(executeForm, {
      measures: detail.value.executions?.[0]?.measures || '', fineAmount: detail.value.fineAmount || 0,
      finePaid: detail.value.executions?.[0]?.finePaid || 0, note: '', suspendedUntil: ''
    })
    showDetail.value = true
  } catch (e) { error.value = e.message }
}

async function reload() {
  detail.value = await api.get(`/judicial/${detail.value.id}`)
  await load()
}

async function act(path, body = {}) {
  busy.value = true
  try {
    await api.post(`/judicial/${detail.value.id}/${path}`, body)
    notice.value = '已办理'
    await reload()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function actUrl(path, body = {}) {
  busy.value = true
  try {
    await api.post(path, body)
    notice.value = '已办理'
    await reload()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function accept() {
  await act('accept', { ...acceptForm, fineAmount: Number(acceptForm.fineAmount || 0), suspensionDays: Number(acceptForm.suspensionDays || 0) })
}
async function panel() {
  await act('panel', { judgeIds: panelForm.judgeIds.map(Number), juryIds: panelForm.juryIds.map(Number) })
}
async function indict() {
  await act('indict', { ...indictmentForm, fineAmount: Number(indictmentForm.fineAmount || 0), suspensionDays: Number(indictmentForm.suspensionDays || 0), defenseDays: Number(indictmentForm.defenseDays || 3) })
}
async function serve() { await act('service', { ...serviceForm, deadlineDays: Number(serviceForm.deadlineDays || 0) }) }
async function addEvidence() { await act('evidence', evidenceForm); Object.assign(evidenceForm, { title: '', source: '', description: '', filePath: '', hash: '', exhibitNo: '', isSealed: false }) }
async function examine(e) {
  const choice = prompt('质证结论：Admitted（采纳）/ Excluded（排除）/ Disputed（有争议）', e.admissibility || 'Admitted')
  if (choice === null) return
  const normalized = ['Admitted', 'Excluded', 'Disputed'].includes(choice) ? choice : 'Admitted'
  const note = prompt('质证意见（采纳、排除或争议之理由）', e.examinationNote || '')
  if (note === null) return
  await act(`evidence/${e.id}/examine`, { admissibility: normalized, note })
}
async function scheduleHearing() {
  if (!hearingForm.hearingAt) return
  await act('hearing', { ...hearingForm, hearingAt: new Date(hearingForm.hearingAt).toISOString() })
}
async function saveRecord(h) {
  await actUrl(`/judicial/hearings/${h.id}/record`, { ...recordForm, heldAt: recordForm.heldAt ? new Date(recordForm.heldAt).toISOString() : null })
}
async function trial() {
  await act('trial', { ...trialForm, fineAmount: Number(trialForm.fineAmount || 0), suspensionDays: Number(trialForm.suspensionDays || 0), votes: trialVotes.value })
}
async function publish() { await act('publish', publishForm) }
async function execute() {
  await act('execute', { ...executeForm, fineAmount: Number(executeForm.fineAmount || 0), finePaid: Number(executeForm.finePaid || 0), suspendedUntil: executeForm.suspendedUntil ? new Date(executeForm.suspendedUntil).toISOString() : null })
}
async function completeExecution(x) { await actUrl(`/judicial/executions/${x.id}/complete`) }
async function appeal() { await act('appeal', { content: appealText.value, grounds: appealGrounds.value || appealText.value }) }
async function reviewAppeal(a) { await actUrl(`/judicial/appeals/${a.id}/review`, reviewForm) }
async function retrial() { await act('retrial', { grounds: retrialGrounds.value }) }
async function waive() { await act('waive-appeal') }
async function closeCase() { await act('close') }
async function pardon() { await act('pardon', pardonForm) }
async function objectExecution(x) { await actUrl(`/judicial/executions/${x.id}/objections`, objectionForm) }
async function decideObjection(o, sustained) {
  if (!objectionDecision.decision) return
  await actUrl(`/judicial/objections/${o.id}/decide`, { sustained, decision: objectionDecision.decision })
}

async function createMediation() { busy.value = true; try { await api.post('/judicial/mediations', mediationForm); notice.value = '调解申请已提交'; await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }
async function assignMediator(m) { busy.value = true; try { await api.post(`/judicial/mediations/${m.id}/assign`, mediatorForm); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }
async function settleMediation(m, settled) {
  busy.value = true
  try { await api.post(`/judicial/mediations/${m.id}/settle`, { settled, agreement: settled ? prompt('调解协议内容') || '' : '', failureNote: settled ? '' : prompt('调解不成之原因') || '' }); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false }
}
async function createProtest() { busy.value = true; try { await api.post('/judicial/protests', protestForm); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }
async function reviewProtest(p, upheld) { busy.value = true; try { await api.post(`/judicial/protests/${p.id}/review`, { upheld, decision: prompt('审议结论') || '' }); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }
async function createRecusal() { busy.value = true; try { await api.post('/judicial/recusals', recusalForm); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }
async function decideRecusal(r, granted) { busy.value = true; try { await api.post(`/judicial/recusals/${r.id}/decide`, { granted, decision: prompt('回避决定') || '' }); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }
async function removeUnwelcome(u) { busy.value = true; try { await api.del(`/judicial/unwelcome/${u.id}`); await loadAux() } catch (e) { error.value = e.message } finally { busy.value = false } }

onMounted(async () => { await load(); await loadAux() })
</script>

<template>
  <div class="d-flex justify-content-between align-items-center mb-3">
    <div class="small muted">检举、自诉、公诉三途并列；分级审理、证据质证、听证笔录、上诉再审、执行异议与赦免全程留痕。</div>
    <div class="d-flex gap-2">
      <button class="btn btn-sm btn-outline-primary" @click="showReport = true">提出检举 / 自诉 / 公诉</button>
    </div>
  </div>

  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>
  <div class="alert alert-info py-2 small">
    权限与隐私提示：受理、听证、质证、审判等按钮仅代表当前会话可见，服务端仍会核验司法权限、案件身份与回避状态；听证默认不公开，匿名检举案件强制不公开，审判作成后原审证据与笔录不可修改。
  </div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>编号</th><th>类型</th><th>被诉人</th><th>罪名 / 摘要</th><th>程序</th><th>状态</th><th>立案</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in items" :key="item.id">
          <td class="mono small">{{ item.code }}</td>
          <td class="small">{{ typeLabels[item.type] || item.type }}</td>
          <td class="small">{{ item.subject }}</td>
          <td class="small">{{ item.offenseName || (item.summary || '').slice(0, 48) }}</td>
          <td class="small">{{ levelLabels[item.procedureLevel] || item.procedureLevel }}</td>
          <td><StatusBadge :status="item.status" :label="statusLabels[item.status] || item.status" /></td>
          <td class="small text-secondary">{{ formatDate(item.createdAt, false) }}</td>
          <td class="text-end"><button class="btn btn-sm btn-link" @click="openDetail(item)">查看</button></td>
        </tr>
        <tr v-if="!items.length"><td colspan="8" class="empty"><i class="bi bi-bank"></i>暂无司法案件</td></tr>
      </tbody>
    </table>
  </div>

  <div v-if="isAdmin" class="row g-3 mt-3">
    <div class="col-lg-4">
      <div class="card h-100"><div class="card-body">
        <div class="section-title">调解</div>
        <div class="d-flex gap-2 mb-2">
          <input v-model="mediationForm.respondentHandle" class="form-control form-control-sm" placeholder="相对方会内称谓" />
          <input v-model="mediationForm.subject" class="form-control form-control-sm" placeholder="纠纷事项" />
          <button class="btn btn-sm btn-primary" :disabled="!mediationForm.respondentHandle || !mediationForm.subject" @click="createMediation">申请</button>
        </div>
        <div v-for="m in mediations" :key="m.id" class="border-top py-2 small">
          <div class="d-flex justify-content-between"><span class="mono">{{ m.code }}</span><StatusBadge :status="m.status" :label="m.status" /></div>
          <div>{{ m.subject }}</div>
          <div class="muted">{{ m.applicant }} → {{ m.respondent }} · {{ m.mediator || '未指定调解员' }}</div>
          <div class="d-flex gap-2 mt-1">
            <select v-model="mediatorForm.mediatorId" class="form-select form-select-sm"><option :value="null">指定调解员</option><option v-for="x in members" :key="x.id" :value="x.id">{{ x.name }}</option></select>
            <button class="btn btn-sm btn-outline-secondary" :disabled="!mediatorForm.mediatorId" @click="assignMediator(m)">指定</button>
            <button class="btn btn-sm btn-outline-success" @click="settleMediation(m, true)">达成</button>
            <button class="btn btn-sm btn-outline-danger" @click="settleMediation(m, false)">不成</button>
          </div>
        </div>
      </div></div>
    </div>
    <div class="col-lg-4">
      <div class="card h-100"><div class="card-body">
        <div class="section-title">抗诉 / 回避</div>
        <div class="d-flex gap-2 mb-2"><input v-model="protestForm.scope" class="form-control form-control-sm" placeholder="抗诉范围" /><input v-model="protestForm.grounds" class="form-control form-control-sm" placeholder="抗诉事由" /><button class="btn btn-sm btn-primary" @click="createProtest">抗诉</button></div>
        <div v-for="p in protests" :key="p.id" class="border-top py-2 small">
          <div class="d-flex justify-content-between"><span class="mono">{{ p.code }}</span><StatusBadge :status="p.status" :label="p.status" /></div>
          <div>{{ p.scope }} · {{ p.grounds }}</div>
          <div class="d-flex gap-2 mt-1"><button class="btn btn-sm btn-outline-success" @click="reviewProtest(p, true)">支持</button><button class="btn btn-sm btn-outline-danger" @click="reviewProtest(p, false)">驳回</button></div>
        </div>
        <div class="border-top pt-2 mt-2">
          <div class="d-flex gap-2">
            <select v-model="recusalForm.targetMemberId" class="form-select form-select-sm"><option :value="null">被申请回避人</option><option v-for="x in members" :key="x.id" :value="x.id">{{ x.name }}</option></select>
            <input v-model="recusalForm.reason" class="form-control form-control-sm" placeholder="回避理由" />
            <button class="btn btn-sm btn-outline-primary" :disabled="!recusalForm.targetMemberId || !recusalForm.reason" @click="createRecusal">申请</button>
          </div>
          <div v-for="r in recusals" :key="r.id" class="small border-top py-1">
            {{ r.target }}：{{ r.reason }}
            <button class="btn btn-sm btn-link p-0 ms-2" @click="decideRecusal(r, true)">准许</button>
            <button class="btn btn-sm btn-link p-0 ms-1 text-danger" @click="decideRecusal(r, false)">驳回</button>
          </div>
        </div>
      </div></div>
    </div>
    <div class="col-lg-4">
      <div class="card h-100"><div class="card-body">
        <div class="section-title">不受欢迎名单</div>
        <div v-for="u in unwelcome" :key="u.id" class="border-top py-2 small d-flex justify-content-between">
          <div><strong>{{ u.member }}</strong> · {{ formatDate(u.endAt, false) }}<div class="muted">{{ u.reason }}</div></div>
          <button class="btn btn-sm btn-link text-danger" @click="removeUnwelcome(u)">移出</button>
        </div>
        <div v-if="!unwelcome.length" class="small muted">暂无在列人员</div>
      </div></div>
    </div>
  </div>

  <AppModal v-model="showReport" title="提起司法案件" size="modal-lg" :busy="busy" @confirm="report">
    <div class="row g-3">
      <div class="col-md-4"><label class="form-label small">类型</label><select v-model="reportForm.type" class="form-select"><option value="Report">检举</option><option value="SelfComplaint">自诉</option><option value="Prosecution">公诉</option></select></div>
      <div class="col-md-4"><label class="form-label small">被诉人会内称谓 *</label><input v-model="reportForm.subjectHandle" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">罪名</label><select v-model="reportForm.offenseCode" class="form-select"><option value="">未列明</option><option v-for="o in offenses" :key="o.code" :value="o.code">{{ o.article }} {{ o.name }}</option></select></div>
      <div class="col-12"><label class="form-label small">事实与理由 *</label><textarea v-model="reportForm.summary" class="form-control" rows="4"></textarea></div>
      <div class="col-12"><label class="form-label small">证据说明</label><textarea v-model="reportForm.evidence" class="form-control" rows="2"></textarea></div>
      <div class="col-md-3"><label class="form-label small">拟处</label><select v-model="reportForm.proposedSanction" class="form-select"><option v-for="(label, key) in sanctionLabels" :key="key" :value="key">{{ label }}</option></select></div>
      <div class="col-md-3"><label class="form-label small">罚金</label><input v-model.number="reportForm.fineAmount" type="number" min="0" step="0.01" class="form-control" /></div>
      <div class="col-md-3"><label class="form-label small">停权日数</label><input v-model.number="reportForm.suspensionDays" type="number" min="0" class="form-control" /></div>
      <div class="col-md-3 d-flex align-items-end"><div class="form-check"><input id="conf" v-model="reportForm.confiscation" class="form-check-input" type="checkbox" /><label class="form-check-label small" for="conf">并处没收</label></div></div>
      <div class="col-12"><div class="form-check"><input id="anon" v-model="reportForm.anonymous" class="form-check-input" type="checkbox" /><label class="form-check-label small" for="anon">匿名检举（不显示检举人）</label></div></div>
    </div>
  </AppModal>

  <AppModal v-model="showDetail" :title="detail ? `${detail.code} · ${statusLabels[detail.status] || detail.status}` : '司法案件'" size="modal-xl">
    <div v-if="detail">
      <ul class="nav nav-pills nav-sm mb-3">
        <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'file' }" @click="tab = 'file'">卷宗</button></li>
        <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'trial' }" @click="tab = 'trial'">审理</button></li>
        <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'exec' }" @click="tab = 'exec'">执行</button></li>
        <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'relief' }" @click="tab = 'relief'">救济</button></li>
        <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'log' }" @click="tab = 'log'">日志</button></li>
      </ul>

      <div v-show="tab === 'file'">
        <div class="row small g-2 mb-3">
          <div class="col-md-4"><span class="muted">被诉人：</span>{{ detail.subject }}</div>
          <div class="col-md-4"><span class="muted">检举人：</span>{{ detail.complainant }}</div>
          <div class="col-md-4"><span class="muted">程序级别：</span>{{ levelLabels[detail.procedureLevel] || detail.procedureLevel }}</div>
          <div class="col-md-4"><span class="muted">罪名：</span>{{ detail.offenseName || '未列明' }}</div>
          <div class="col-md-4"><span class="muted">公诉人：</span>{{ detail.prosecutor || '—' }}</div>
          <div class="col-md-4"><span class="muted">辩护人：</span>{{ detail.defenseAgent || '—' }}</div>
          <div class="col-12"><span class="muted">事实：</span>{{ detail.summary }}</div>
          <div class="col-12"><span class="muted">证据说明：</span>{{ detail.evidenceSummary || '—' }}</div>
        </div>

        <div v-if="detail.canManage" class="border-top pt-3">
          <div class="section-title">受理与分级</div>
          <div class="row g-2 small">
            <div class="col-md-2"><select v-model="acceptForm.procedureLevel" class="form-select form-select-sm"><option value="Simple">简单</option><option value="Normal">一般</option><option value="Complex">复杂</option></select></div>
            <div class="col-md-4"><select v-model="acceptForm.offenseCode" class="form-select form-select-sm"><option value="">罪名待定</option><option v-for="o in offenses" :key="o.code" :value="o.code">{{ o.article }} {{ o.name }}</option></select></div>
            <div class="col-md-2"><select v-model="acceptForm.proposedSanction" class="form-select form-select-sm"><option v-for="(label, key) in sanctionLabels" :key="key" :value="key">{{ label }}</option></select></div>
            <div class="col-md-2"><input v-model.number="acceptForm.fineAmount" type="number" min="0" class="form-control form-control-sm" placeholder="罚金" /></div>
            <div class="col-md-1"><input v-model.number="acceptForm.suspensionDays" type="number" min="0" class="form-control form-control-sm" placeholder="停权日" /></div>
            <div class="col-md-1"><button class="btn btn-sm btn-primary w-100" @click="accept">受理</button></div>
          </div>
          <div class="row g-2 small mt-2">
            <div class="col-md-4"><select v-model="panelForm.judgeIds" multiple class="form-select form-select-sm" size="4"><option v-for="m in members" :key="m.id" :value="m.id">{{ m.name }}（{{ m.handle }}）</option></select><div class="form-text">审判员：简单一或三人，一般一至三人，复杂三人。</div></div>
            <div class="col-md-4"><select v-model="panelForm.juryIds" multiple class="form-select form-select-sm" size="4"><option v-for="m in members" :key="m.id" :value="m.id">{{ m.name }}（{{ m.handle }}）</option></select><div class="form-text">复杂程序会员裁决团：五人或者七人。</div></div>
            <div class="col-md-2"><button class="btn btn-sm btn-outline-primary w-100" @click="panel">组成审判组织</button></div>
          </div>
          <div class="row g-2 small mt-2">
            <div class="col-md-7"><input v-model="indictmentForm.charges" class="form-control form-control-sm" placeholder="公诉指控事实与适用条文" /></div>
            <div class="col-md-2"><select v-model="indictmentForm.proposedSanction" class="form-select form-select-sm"><option v-for="(label, key) in sanctionLabels" :key="key" :value="key">{{ label }}</option></select></div>
            <div class="col-md-1"><input v-model.number="indictmentForm.defenseDays" type="number" min="1" max="15" class="form-control form-control-sm" placeholder="辩护日" /></div>
            <div class="col-md-2"><button class="btn btn-sm btn-primary w-100" @click="indict">提起公诉</button></div>
          </div>
          <div class="row g-2 small mt-2">
            <div class="col-md-4"><input v-model="serviceForm.docType" class="form-control form-control-sm" placeholder="文书种类" /></div>
            <div class="col-md-3"><select v-model="serviceForm.method" class="form-select form-select-sm"><option value="Platform">平台送达</option><option value="Email">电子邮件</option><option value="Written">书面送达</option></select></div>
            <div class="col-md-2"><input v-model.number="serviceForm.deadlineDays" type="number" min="0" class="form-control form-control-sm" placeholder="期限日" /></div>
            <div class="col-md-3"><button class="btn btn-sm btn-outline-primary w-100" @click="serve">记录送达</button></div>
          </div>
        </div>

        <div class="section-title mt-3">证据与质证</div>
        <div class="table-responsive"><table class="table table-sm small align-middle">
          <thead><tr><th>编号</th><th>种类</th><th>名称 / 来源</th><th>采信</th><th></th></tr></thead>
          <tbody>
            <tr v-for="e in detail.evidenceItems" :key="e.id">
              <td class="mono">{{ e.exhibitNo }}</td><td>{{ evidenceLabels[e.type] || e.type }}</td>
              <td><strong>{{ e.title }}</strong><div class="muted">{{ e.source }} · {{ e.description }}</div><div v-if="e.hash" class="mono muted">{{ e.hash }}</div></td>
              <td><StatusBadge :status="e.admissibility" :label="e.admissibility" /><div class="muted">{{ e.examinationNote }}</div></td>
               <td class="text-end"><button v-if="detail.canManage && canAmendRecord" class="btn btn-sm btn-link" @click="examine(e)">质证</button></td>
            </tr>
            <tr v-if="!detail.evidenceItems.length"><td colspan="5" class="muted">暂无证据</td></tr>
          </tbody>
        </table></div>
        <div v-if="detail.canManage && canAmendRecord" class="row g-2 small">
          <div class="col-md-2"><select v-model="evidenceForm.type" class="form-select form-select-sm"><option v-for="(label, key) in evidenceLabels" :key="key" :value="key">{{ label }}</option></select></div>
          <div class="col-md-3"><input v-model="evidenceForm.title" class="form-control form-control-sm" placeholder="证据名称" /></div>
          <div class="col-md-2"><input v-model="evidenceForm.source" class="form-control form-control-sm" placeholder="来源" /></div>
          <div class="col-md-3"><input v-model="evidenceForm.description" class="form-control form-control-sm" placeholder="证明内容" /></div>
          <div class="col-md-2"><button class="btn btn-sm btn-outline-primary w-100" @click="addEvidence">提交证据</button></div>
        </div>
      </div>

      <div v-show="tab === 'trial'">
        <div v-if="detail.canManage && canAmendRecord" class="border-bottom pb-3">
          <div class="section-title">听证排期</div>
          <div class="row g-2 small">
            <div class="col-md-4"><input v-model="hearingForm.hearingAt" type="datetime-local" class="form-control form-control-sm" /></div>
            <div class="col-md-4"><input v-model="hearingForm.participants" class="form-control form-control-sm" placeholder="参加人员" /></div>
            <div class="col-md-2 form-check mt-1"><input id="pub" v-model="hearingForm.isPublic" class="form-check-input" type="checkbox" /><label class="form-check-label" for="pub">公开</label></div>
            <div class="col-md-2"><button class="btn btn-sm btn-outline-primary w-100" :disabled="!hearingForm.hearingAt" @click="scheduleHearing">安排听证</button></div>
          </div>
        </div>
        <div v-for="h in detail.hearings" :key="h.id" class="border-top py-3 small">
          <div class="d-flex justify-content-between"><strong>听证 {{ formatDate(h.scheduledAt) }}</strong><span>{{ h.heldAt ? '已举行' : '待举行' }}</span></div>
          <div class="muted">参加：{{ h.participants || '—' }} · {{ h.isPublic ? '公开' : '不公开' }}</div>
          <div v-if="h.transcript" class="alert alert-light small mt-2 mb-0"><div><strong>笔录：</strong>{{ h.transcript }}</div><div><strong>陈述：</strong>{{ h.statements }}</div><div><strong>质证：</strong>{{ h.evidenceNote }}</div><div><strong>最后陈述：</strong>{{ h.finalStatement }}</div></div>
           <div v-if="detail.canManage && canAmendRecord && !h.heldAt" class="row g-2 mt-1">
            <div class="col-md-3"><input v-model="recordForm.transcript" class="form-control form-control-sm" placeholder="听证过程" /></div>
            <div class="col-md-3"><input v-model="recordForm.statements" class="form-control form-control-sm" placeholder="陈述与申辩" /></div>
            <div class="col-md-3"><input v-model="recordForm.evidenceNote" class="form-control form-control-sm" placeholder="质证情况" /></div>
            <div class="col-md-2"><input v-model="recordForm.finalStatement" class="form-control form-control-sm" placeholder="最后陈述" /></div>
            <div class="col-md-1"><button class="btn btn-sm btn-primary w-100" @click="saveRecord(h)">记录</button></div>
          </div>
        </div>
        <div v-if="detail.canManage" class="border-top pt-3">
          <div class="section-title">审判与审判书</div>
           <div v-if="detail.canTry && canAmendRecord" class="row g-2 small">
            <div class="col-md-4"><input v-model="trialForm.judgmentSummary" class="form-control form-control-sm" placeholder="事实认定" /></div>
            <div class="col-md-4"><input v-model="trialForm.judgmentReasoning" class="form-control form-control-sm" placeholder="裁判理由" /></div>
            <div class="col-md-4"><input v-model="trialForm.decision" class="form-control form-control-sm" placeholder="决定主文" /></div>
            <div class="col-md-3"><select v-model="trialForm.sanctionType" class="form-select form-select-sm"><option v-for="(label, key) in sanctionLabels" :key="key" :value="key">{{ label }}</option></select></div>
            <div class="col-md-2"><input v-model.number="trialForm.fineAmount" type="number" min="0" class="form-control form-control-sm" placeholder="罚金" /></div>
            <div class="col-md-2"><input v-model.number="trialForm.suspensionDays" type="number" min="0" class="form-control form-control-sm" placeholder="停权日" /></div>
            <div class="col-md-2"><input v-model.number="trialForm.unwelcomeMonths" type="number" min="0" class="form-control form-control-sm" placeholder="不受欢迎月数" /></div>
            <div class="col-md-3"><div class="form-check"><input id="conf2" v-model="trialForm.confiscation" class="form-check-input" type="checkbox" /><label class="form-check-label" for="conf2">没收个人所得</label></div></div>
          </div>
           <div v-if="detail.canTry && canAmendRecord" class="row g-2 small mt-2">
            <div v-for="v in trialVotes" :key="v.memberId" class="col-md-4 d-flex gap-1 align-items-center">
              <span class="text-nowrap">{{ members.find(m => m.id === v.memberId)?.name || v.memberId }}<small class="muted ms-1">{{ v.roleLabel }}</small></span>
              <select v-model="v.vote" class="form-select form-select-sm"><option value="Guilty">有责</option><option value="NotGuilty">无责</option><option value="Abstain">弃权</option></select>
              <input v-model="v.opinion" class="form-control form-control-sm" placeholder="意见" />
            </div>
            <div class="col-md-3"><button class="btn btn-sm btn-primary w-100" @click="trial">宣判并作成审判书</button></div>
          </div>
          <div class="row g-2 small mt-2">
            <div class="col-md-8"><input v-model="publishForm.publicSummary" class="form-control form-control-sm" placeholder="对外公示摘要" /></div>
            <div class="col-md-2"><button class="btn btn-sm btn-outline-primary w-100" @click="publish">公示审判书</button></div>
            <div class="col-md-2"><button class="btn btn-sm btn-outline-secondary w-100" @click="closeCase">结案</button></div>
          </div>
        </div>
      </div>

      <div v-show="tab === 'exec'">
        <div v-if="detail.judgmentNo" class="alert alert-light small">
          <strong>{{ detail.judgmentNo }}</strong> · {{ sanctionLabels[detail.sanctionType] || detail.sanctionType }}
          <div>{{ detail.decision }}</div>
          <div class="muted">生效：{{ formatDate(detail.effectiveAt) }} · 上诉截止：{{ formatDate(detail.appealDeadline) }}</div>
        </div>
        <div v-if="detail.canManage" class="row g-2 small">
          <div class="col-md-5"><input v-model="executeForm.measures" class="form-control form-control-sm" placeholder="执行措施：罚款、停权、除名、名单、保证书……" /></div>
          <div class="col-md-2"><input v-model.number="executeForm.fineAmount" type="number" min="0" class="form-control form-control-sm" placeholder="罚金" /></div>
          <div class="col-md-2"><input v-model.number="executeForm.finePaid" type="number" min="0" class="form-control form-control-sm" placeholder="已缴" /></div>
          <div class="col-md-3"><button class="btn btn-sm btn-primary w-100" @click="execute">启动执行</button></div>
        </div>
        <div v-for="x in detail.executions" :key="x.id" class="border-top py-2 small">
          <div class="d-flex justify-content-between"><strong>执行 #{{ x.id }}</strong><StatusBadge :status="x.status" :label="x.status" /></div>
          <div>{{ x.measures }} · 罚金 {{ x.fineAmount }} / 已缴 {{ x.finePaid }}</div>
          <div class="muted">{{ formatDate(x.startedAt) }} → {{ formatDate(x.completedAt) }} · {{ x.note }}</div>
          <div class="d-flex gap-2 mt-1">
            <button v-if="detail.canManage && x.status !== 'Completed'" class="btn btn-sm btn-outline-success" @click="completeExecution(x)">执行终结</button>
            <button v-if="detail.isSubject || detail.isComplainant" class="btn btn-sm btn-outline-danger" @click="objectExecution(x)">提出异议</button>
          </div>
          <div v-for="o in x.objections" :key="o.id" class="alert alert-light small mt-1 mb-0">
            <div><strong>异议：</strong>{{ o.reason }} · {{ o.status }}</div>
            <div class="d-flex gap-2 mt-1"><input v-model="objectionDecision.decision" class="form-control form-control-sm" placeholder="异议裁决" /><button v-if="detail.canManage && o.status === 'Pending'" class="btn btn-sm btn-outline-primary" @click="decideObjection(o, true)">支持</button><button v-if="detail.canManage && o.status === 'Pending'" class="btn btn-sm btn-outline-danger" @click="decideObjection(o, false)">驳回</button></div>
          </div>
        </div>
        <div v-if="detail.canPardon" class="border-top pt-3 mt-3">
          <div class="section-title">赦免</div>
          <div class="row g-2 small">
            <div class="col-md-2"><select v-model="pardonForm.type" class="form-select form-select-sm"><option value="Special">特赦</option><option value="Amnesty">大赦</option></select></div>
            <div class="col-md-6"><input v-model="pardonForm.reason" class="form-control form-control-sm" placeholder="赦免理由" /></div>
            <div class="col-md-4"><button class="btn btn-sm btn-outline-primary w-100" @click="pardon">发布赦免令</button></div>
          </div>
        </div>
      </div>

      <div v-show="tab === 'relief'">
        <div v-for="a in detail.appeals" :key="a.id" class="border-top py-2 small">
          <div class="d-flex justify-content-between"><strong>{{ appealKindLabels[a.kind] || a.kind }}</strong><StatusBadge :status="a.status" :label="a.status" /></div>
          <div>{{ a.grounds || a.content }}</div>
          <div class="muted">原决定：{{ a.originalDecision }} · {{ decisionLabels[a.decisionType] || a.decisionType }} · {{ a.decision || '待决' }}</div>
          <div v-if="detail.canReviewAppeal && a.status === 'Pending'" class="row g-2 mt-1">
            <div class="col-md-3"><select v-model="reviewForm.decisionType" class="form-select form-select-sm"><option value="Uphold">维持</option><option value="Revoke">撤销</option><option value="Modify">变更</option><option value="Remand">发回重审</option><option value="NoViolation">无违规</option></select></div>
            <div class="col-md-6"><input v-model="reviewForm.decision" class="form-control form-control-sm" placeholder="裁决理由" /></div>
            <div class="col-md-3"><button class="btn btn-sm btn-primary w-100" @click="reviewAppeal(a)">作出裁决</button></div>
          </div>
        </div>
        <div v-if="detail.isSubject && ['Decided', 'NoViolation'].includes(detail.status)" class="border-top pt-3">
          <label class="form-label small">上诉理由（公示后二十四小时内）</label>
          <textarea v-model="appealText" class="form-control form-control-sm" rows="2"></textarea>
          <input v-model="appealGrounds" class="form-control form-control-sm mt-1" placeholder="法律与事实依据" />
          <div class="d-flex gap-2 mt-2"><button class="btn btn-sm btn-outline-primary" :disabled="!appealText" @click="appeal">提起上诉</button><button class="btn btn-sm btn-outline-secondary" @click="waive">拒绝上诉</button></div>
        </div>
        <div v-if="detail.canReviewAppeal" class="border-top pt-3 mt-3">
          <div class="section-title">再审</div>
          <div class="d-flex gap-2"><input v-model="retrialGrounds" class="form-control form-control-sm" placeholder="再审事由" /><button class="btn btn-sm btn-outline-danger" @click="retrial">启动再审</button></div>
        </div>
      </div>

      <div v-show="tab === 'log'">
        <div class="timeline">
          <div v-for="e in detail.events" :key="e.id" class="small border-start ps-3 pb-2">
            <div><strong>{{ e.stage }} · {{ e.action }}</strong> <span class="muted">{{ formatDate(e.createdAt) }}</span></div>
            <div>{{ e.detail }}</div>
            <div class="muted">{{ e.actor || '系统' }}</div>
          </div>
        </div>
      </div>
    </div>
  </AppModal>
</template>
