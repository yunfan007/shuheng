<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ExamsView.vue
// 说明：考试管理页。维护试卷、题库、考场、报名、准考证、评阅与证书核发；补考间隔和及格线由后端规则决定，前端只展示可操作项。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, formatDate, notifyError } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const router = useRouter()
const tab = ref('sessions')
const sessions = ref([])
const papers = ref([])
const registrations = ref([])
const attempts = ref([])
const grading = ref([])
const error = ref('')
const notice = ref('')
const busy = ref(false)

const showRegister = ref(false)
const showSession = ref(false)
const showQuestion = ref(false)
const showPaper = ref(false)
const showRegs = ref(false)
const showGrade = ref(false)
const currentSession = ref(null)
const sessionRegs = ref([])
const gradeTarget = ref(null)
const registerForm = reactive({ levelRank: 1, contact: '', isRetake: false })
const sessionForm = reactive({ paperId: null, title: '', startsAt: '', endsAt: '', venue: '线上考场' })
const paperForm = reactive({ title: '', type: 'TechCorps', durationMinutes: 90, totalScore: 160, passScore: 96, certificationId: null, basis: '' })
const gradeForm = reactive({ subjectiveScore: 0, remark: '' })
const questionForm = reactive({ paperId: null, section: 'SingleChoice', number: 1, stem: '', options: '', answer: '', score: 2, clozeGroup: '', explanation: '' })

const canAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
const statusLabels = {
  Scheduled: '待开考', Ongoing: '进行中', Grading: '评阅中', Published: '已结束', Cancelled: '已取消',
  Draft: '草拟', Approved: '已审定', Registered: '已报名', Admitted: '已发证', Rejected: '已驳回',
  Submitted: '待评阅', Graded: '已评阅', InProgress: '答题中'
}

async function load() {
  error.value = ''
  try {
    const [s, p, r, a] = await Promise.all([
      api.get('/exams/sessions'), api.get('/exams/papers'),
      api.get('/exams/registrations/mine'), api.get('/exams/attempts/mine')
    ])
    sessions.value = s
    papers.value = p
    registrations.value = r
    attempts.value = a
    if (canAdmin.value) {
      grading.value = await api.get('/exams/attempts', { status: 'Submitted' })
    }
  } catch (e) { error.value = e.message }
}

function openRegister(item) {
  currentSession.value = item
  registerForm.levelRank = 1
  registerForm.contact = ''
  registerForm.isRetake = false
  showRegister.value = true
}

async function register() {
  busy.value = true
  try {
    const result = await api.post(`/exams/sessions/${currentSession.value.id}/register`, {
      levelRank: Number(registerForm.levelRank), contact: registerForm.contact, isRetake: registerForm.isRetake
    })
    notice.value = `报名成功，本次为第 ${result.attemptNo} 次应试。待核发准考证后可入场。`
    showRegister.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function createSession() {
  const startsAt = new Date(sessionForm.startsAt)
  const endsAt = new Date(sessionForm.endsAt)
  if (!sessionForm.startsAt || Number.isNaN(startsAt.getTime())) return notifyError('请选择有效的开考时间。')
  if (!sessionForm.endsAt || Number.isNaN(endsAt.getTime())) return notifyError('请选择有效的结束时间。')
  if (endsAt <= startsAt) return notifyError('结束时间应晚于开考时间。')
  busy.value = true
  try {
    await api.post('/exams/sessions', {
      ...sessionForm,
      paperId: Number(sessionForm.paperId),
      startsAt: startsAt.toISOString(),
      endsAt: endsAt.toISOString()
    })
    showSession.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function createPaper() {
  if (!paperForm.title.trim()) return notifyError('试卷名称不可为空。')
  busy.value = true
  try {
    await api.post('/exams/papers', {
      ...paperForm,
      durationMinutes: Number(paperForm.durationMinutes),
      totalScore: Number(paperForm.totalScore),
      passScore: Number(paperForm.passScore),
      certificationId: paperForm.certificationId ? Number(paperForm.certificationId) : null
    })
    showPaper.value = false
    paperForm.title = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function openRegs(item) {
  currentSession.value = item
  try {
    sessionRegs.value = await api.get(`/exams/sessions/${item.id}/registrations`)
    showRegs.value = true
  } catch (e) { error.value = e.message }
}

async function closeSession(item) {
  if (!confirm(`结束考场「${item.title}」？结束后不再接受报名与入场。`)) return
  try {
    await api.post(`/exams/sessions/${item.id}/close`)
    await load()
  } catch (e) { error.value = e.message }
}

function openGrade(item) {
  gradeTarget.value = item
  gradeForm.subjectiveScore = 0
  gradeForm.remark = ''
  showGrade.value = true
}

async function submitGrade() {
  busy.value = true
  try {
    await api.post(`/exams/attempts/${gradeTarget.value.id}/grade`, {
      subjectiveScore: Number(gradeForm.subjectiveScore), remark: gradeForm.remark
    })
    showGrade.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function approvePaper(paper) {
  if (!confirm(`审定试卷「${paper.title}」？`)) return
  try { await api.post(`/exams/papers/${paper.id}/approve`); await load() } catch (e) { error.value = e.message }
}

function openQuestion(paper) {
  questionForm.paperId = paper.id
  questionForm.section = 'SingleChoice'
  questionForm.number = 1
  questionForm.stem = ''
  questionForm.options = ''
  questionForm.answer = ''
  questionForm.score = 2
  showQuestion.value = true
}

async function addQuestion() {
  busy.value = true
  try {
    const options = questionForm.options
      ? questionForm.options.split('\n').filter(Boolean).map((line) => {
          const [key, ...rest] = line.split(/[.、|]/)
          return { key: key.trim(), text: rest.join(' ').trim() }
        })
      : []
    await api.post(`/exams/papers/${questionForm.paperId}/questions`, {
      section: questionForm.section,
      number: Number(questionForm.number),
      stem: questionForm.stem,
      options,
      answer: questionForm.answer,
      score: Number(questionForm.score),
      clozeGroup: questionForm.clozeGroup,
      explanation: questionForm.explanation
    })
    showQuestion.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function admit(reg) {
  try {
    const result = await api.post(`/exams/registrations/${reg.id}/admit`)
    notice.value = `准考证号：${result.ticketNo}`
    await load()
  } catch (e) { error.value = e.message }
}

async function enter(reg) {
  try {
    const result = await api.post(`/exams/registrations/${reg.id}/attempt`)
    router.push(`/exams/room/${result.id}`)
  } catch (e) { error.value = e.message }
}

const sectionLabel = { SingleChoice: '单项选择', MultipleChoice: '多项选择', TrueFalse: '判断', Cloze: '完形填空', Essay: '简答' }
const paperTypeLabel = {
  TechCorps: '科工团', ArtsCorps: '文工团', JointA: '联合甲卷', JointB: '联合乙卷',
  TypesettingBasic: '排版基础', TypesettingLatex: 'LaTeX 专项'
}
onMounted(load)
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <ul class="nav nav-tabs mb-3">
    <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'sessions' }" @click="tab = 'sessions'">考场</button></li>
    <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'mine' }" @click="tab = 'mine'">我的报名与成绩</button></li>
    <li class="nav-item"><button class="nav-link" :class="{ active: tab === 'papers' }" @click="tab = 'papers'">试卷</button></li>
    <li v-if="canAdmin" class="nav-item"><button class="nav-link" :class="{ active: tab === 'grading' }" @click="tab = 'grading'">评阅 <span v-if="grading.length" class="badge text-bg-danger">{{ grading.length }}</span></button></li>
  </ul>

  <div v-if="tab === 'sessions'">
    <div class="d-flex justify-content-between mb-2">
      <div class="small muted">闭卷九十分钟，卷面一百六十分，九十六分及格；补考间隔七日，连续两次未通过者间隔三十日。</div>
      <button v-if="canAdmin" class="btn btn-sm btn-primary" @click="showSession = true">设考场</button>
    </div>
    <div class="card">
      <table class="table align-middle mb-0">
        <thead><tr><th>场次</th><th>试卷</th><th>时间</th><th>地点</th><th>报名</th><th>状态</th><th class="text-end"></th></tr></thead>
        <tbody>
          <tr v-for="item in sessions" :key="item.id">
            <td class="fw-semibold">{{ item.title }}</td>
            <td class="small">{{ item.paper }}<span class="muted">（{{ item.passScore }}/{{ item.totalScore }}）</span></td>
            <td class="small text-secondary">{{ formatDate(item.startsAt) }} — {{ formatDate(item.endsAt) }}</td>
            <td class="small">{{ item.venue }}</td>
            <td class="small">{{ item.registered }}</td>
            <td><StatusBadge :status="item.status" :label="statusLabels[item.status] || item.status" /></td>
            <td class="text-end">
              <button v-if="item.isOpen" class="btn btn-sm btn-outline-primary" @click="openRegister(item)">报名</button>
              <button v-if="canAdmin" class="btn btn-sm btn-link" @click="openRegs(item)">名单</button>
              <button v-if="canAdmin && !['Published', 'Cancelled'].includes(item.status)" class="btn btn-sm btn-link text-danger" @click="closeSession(item)">结束</button>
            </td>
          </tr>
          <tr v-if="!sessions.length"><td colspan="7" class="empty"><i class="bi bi-pencil-square"></i>暂无考场</td></tr>
        </tbody>
      </table>
    </div>
  </div>

  <div v-if="tab === 'mine'">
    <div class="card mb-3">
      <div class="card-header">报名记录</div>
      <table class="table align-middle mb-0">
        <thead><tr><th>场次</th><th>级别</th><th>准考证号</th><th>应试次数</th><th>状态</th><th class="text-end"></th></tr></thead>
        <tbody>
          <tr v-for="reg in registrations" :key="reg.id">
            <td>{{ reg.session }}</td>
            <td class="small">L{{ reg.levelRank }}</td>
            <td class="mono small">{{ reg.ticketNo || '待核发' }}</td>
            <td class="small">{{ reg.attemptNo }}{{ reg.isRetake ? '（补考）' : '' }}</td>
            <td><StatusBadge :status="reg.status" :label="reg.status" /></td>
            <td class="text-end">
              <button v-if="canAdmin && reg.status !== 'Admitted'" class="btn btn-sm btn-link" @click="admit(reg)">核发准考证</button>
              <button v-if="reg.status === 'Admitted' && !reg.attemptId" class="btn btn-sm btn-primary" @click="enter(reg)">入场</button>
              <button v-else-if="reg.attemptId" class="btn btn-sm btn-link" @click="router.push(`/exams/room/${reg.attemptId}`)">查看答卷</button>
            </td>
          </tr>
          <tr v-if="!registrations.length"><td colspan="6" class="empty">尚无报名</td></tr>
        </tbody>
      </table>
    </div>

    <div class="card">
      <div class="card-header">历次成绩</div>
      <table class="table align-middle mb-0">
        <thead><tr><th>试卷</th><th>客观</th><th>主观</th><th>总分</th><th>结果</th><th>交卷</th><th class="text-end"></th></tr></thead>
        <tbody>
          <tr v-for="item in attempts" :key="item.id">
            <td>{{ item.paper }}</td>
            <td class="small">{{ item.objectiveScore }}</td>
            <td class="small">{{ item.subjectiveScore }}</td>
            <td class="fw-semibold">{{ item.totalScore }}</td>
            <td><span class="badge" :class="item.passed ? 'text-bg-success' : 'text-bg-danger'">{{ item.passed ? '通过' : '未通过' }}</span></td>
            <td class="small text-secondary">{{ formatDate(item.submittedAt) }}</td>
            <td class="text-end"><button class="btn btn-sm btn-link" @click="router.push(`/exams/room/${item.id}`)">答卷</button></td>
          </tr>
          <tr v-if="!attempts.length"><td colspan="7" class="empty">尚无成绩</td></tr>
        </tbody>
      </table>
    </div>
  </div>

  <div v-if="tab === 'papers'">
    <div class="d-flex justify-content-between mb-2">
      <div class="small muted">试卷须先增题、使分值合计等于卷面总分，方可审定。</div>
      <button v-if="canAdmin" class="btn btn-sm btn-primary" @click="showPaper = true">命题</button>
    </div>
    <div class="row g-3">
      <div v-for="paper in papers" :key="paper.id" class="col-md-6">
        <div class="card h-100">
          <div class="card-body">
            <div class="d-flex justify-content-between">
              <span class="badge badge-soft">{{ paperTypeLabel[paper.type] || paper.type }}</span>
              <StatusBadge :status="paper.status" :label="statusLabels[paper.status] || paper.status" />
            </div>
            <h6 class="mt-2">{{ paper.title }}</h6>
            <div class="small muted">
              {{ paper.questions }} 题 · {{ paper.durationMinutes }} 分钟 · 及格 {{ paper.passScore }}/{{ paper.totalScore }}
            </div>
            <div class="small text-secondary mt-1">{{ paper.certification || '非认证科目' }}</div>
            <div v-if="canAdmin" class="mt-3 d-flex gap-2">
              <button v-if="paper.status === 'Draft'" class="btn btn-sm btn-outline-primary" @click="openQuestion(paper)">增题</button>
              <button v-if="paper.status === 'Draft'" class="btn btn-sm btn-primary" @click="approvePaper(paper)">审定</button>
            </div>
          </div>
        </div>
      </div>
      <div v-if="!papers.length" class="col-12"><div class="empty"><i class="bi bi-file-text"></i>暂无试卷</div></div>
    </div>
  </div>

  <div v-if="tab === 'grading' && canAdmin">
    <div class="card">
      <div class="card-header">待评阅答卷</div>
      <table class="table align-middle mb-0">
        <thead><tr><th>考生</th><th>试卷 / 场次</th><th>客观分</th><th>主观满分</th><th>交卷</th><th class="text-end"></th></tr></thead>
        <tbody>
          <tr v-for="item in grading" :key="item.id">
            <td class="small">{{ item.member }}<span class="muted">（{{ item.handle }}）</span></td>
            <td class="small">{{ item.paper }}<div class="muted">{{ item.session }}</div></td>
            <td>{{ item.objectiveScore }}</td>
            <td>{{ item.essayMax }}</td>
            <td class="small text-secondary">{{ formatDate(item.submittedAt) }}</td>
            <td class="text-end"><button class="btn btn-sm btn-primary" @click="openGrade(item)">评阅</button>
              <button class="btn btn-sm btn-link" @click="router.push(`/exams/room/${item.id}`)">看答卷</button></td>
          </tr>
          <tr v-if="!grading.length"><td colspan="6" class="empty">暂无待评阅答卷</td></tr>
        </tbody>
      </table>
    </div>
  </div>

  <AppModal v-model="showRegister" :title="`报名：${currentSession?.title || ''}`" :busy="busy" @confirm="register">
    <div class="mb-3">
      <label class="form-label small">报考级别</label>
      <select v-model="registerForm.levelRank" class="form-select">
        <option :value="1">初级（L1）</option>
        <option :value="2">中级（L2）</option>
        <option :value="3">高级（L3）</option>
      </select>
      <div class="small muted mt-1">高级须先取得中级；补考须满足间隔要求。</div>
    </div>
    <div class="mb-3"><label class="form-label small">联络方式</label><input v-model="registerForm.contact" class="form-control" /></div>
    <div class="form-check">
      <input v-model="registerForm.isRetake" class="form-check-input" type="checkbox" id="retake" />
      <label class="form-check-label small" for="retake">本次为补考</label>
    </div>
  </AppModal>

  <AppModal v-model="showSession" title="设考场" :busy="busy" @confirm="createSession">
    <div class="mb-3">
      <label class="form-label small">试卷</label>
      <select v-model="sessionForm.paperId" class="form-select">
        <option :value="null">请选择已审定试卷</option>
        <option v-for="paper in papers.filter(p => p.status === 'Approved')" :key="paper.id" :value="paper.id">{{ paper.title }}</option>
      </select>
    </div>
    <div class="mb-3"><label class="form-label small">场次名称</label><input v-model="sessionForm.title" class="form-control" /></div>
    <div class="row g-2">
      <div class="col-6"><label class="form-label small">开始</label><input v-model="sessionForm.startsAt" type="datetime-local" class="form-control" /></div>
      <div class="col-6"><label class="form-label small">结束</label><input v-model="sessionForm.endsAt" type="datetime-local" class="form-control" /></div>
    </div>
  </AppModal>

  <AppModal v-model="showQuestion" title="增题" size="modal-lg" :busy="busy" @confirm="addQuestion">
    <div class="row g-3">
      <div class="col-md-4">
        <label class="form-label small">题型</label>
        <select v-model="questionForm.section" class="form-select">
          <option v-for="(label, key) in sectionLabel" :key="key" :value="key">{{ label }}</option>
        </select>
      </div>
      <div class="col-md-4"><label class="form-label small">题号</label><input v-model="questionForm.number" type="number" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">分值</label><input v-model="questionForm.score" type="number" step="0.5" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">题干</label><textarea v-model="questionForm.stem" class="form-control" rows="3"></textarea></div>
      <div class="col-12">
        <label class="form-label small">选项（每行一项，形如 A.选项文本）</label>
        <textarea v-model="questionForm.options" class="form-control" rows="4"></textarea>
      </div>
      <div class="col-md-6"><label class="form-label small">标准答案</label><input v-model="questionForm.answer" class="form-control" placeholder="C / ABD / √ / 要点" /></div>
      <div class="col-md-6"><label class="form-label small">完形分组</label><input v-model="questionForm.clozeGroup" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">解析</label><textarea v-model="questionForm.explanation" class="form-control" rows="2"></textarea></div>
    </div>
  </AppModal>

  <AppModal v-model="showPaper" title="命题" size="modal-lg" :busy="busy" @confirm="createPaper">
    <div class="row g-3">
      <div class="col-md-8"><label class="form-label small">试卷名称 *</label><input v-model="paperForm.title" class="form-control" /></div>
      <div class="col-md-4">
        <label class="form-label small">考试类别</label>
        <select v-model="paperForm.type" class="form-select">
          <option v-for="(label, key) in paperTypeLabel" :key="key" :value="key">{{ label }}</option>
        </select>
      </div>
      <div class="col-md-3"><label class="form-label small">时长（分钟）</label><input v-model="paperForm.durationMinutes" type="number" class="form-control" /></div>
      <div class="col-md-3"><label class="form-label small">卷面总分</label><input v-model="paperForm.totalScore" type="number" class="form-control" /></div>
      <div class="col-md-3"><label class="form-label small">及格分</label><input v-model="paperForm.passScore" type="number" class="form-control" /></div>
      <div class="col-md-3"><label class="form-label small">关联认证 ID</label><input v-model="paperForm.certificationId" type="number" class="form-control" placeholder="可空" /></div>
      <div class="col-12"><label class="form-label small">命题依据</label><input v-model="paperForm.basis" class="form-control" /></div>
    </div>
  </AppModal>

  <AppModal v-model="showRegs" :title="`报名名单：${currentSession?.title || ''}`" size="modal-lg">
    <table class="table table-sm align-middle">
      <thead><tr><th>考生</th><th>级别</th><th>准考证</th><th>状态</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="reg in sessionRegs" :key="reg.id">
          <td class="small">{{ reg.member }}<span class="muted">（{{ reg.handle }}）</span></td>
          <td>L{{ reg.levelRank }}</td>
          <td class="mono small">{{ reg.ticketNo || '—' }}</td>
          <td><StatusBadge :status="reg.status" :label="statusLabels[reg.status] || reg.status" /></td>
          <td class="text-end">
            <button v-if="reg.status === 'Registered'" class="btn btn-sm btn-link" @click="admit(reg); openRegs(currentSession)">核发准考证</button>
          </td>
        </tr>
        <tr v-if="!sessionRegs.length"><td colspan="5" class="empty">暂无报名</td></tr>
      </tbody>
    </table>
  </AppModal>

  <AppModal v-model="showGrade" :title="`评阅：${gradeTarget?.member || ''}`" :busy="busy" @confirm="submitGrade">
    <div class="mb-2 small muted">客观题得分 {{ gradeTarget?.objectiveScore }}，简答题满分 {{ gradeTarget?.essayMax }}。</div>
    <div class="mb-3"><label class="form-label small">简答得分</label><input v-model="gradeForm.subjectiveScore" type="number" step="0.5" class="form-control" /></div>
    <div><label class="form-label small">评语</label><textarea v-model="gradeForm.remark" class="form-control" rows="3"></textarea></div>
  </AppModal>
</template>

