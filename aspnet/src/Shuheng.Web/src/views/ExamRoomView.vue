<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ExamRoomView.vue
// 说明：在线考场。按准考证入场，倒计时答题、暂存和交卷；开考后超过入场时限不能进入，交卷后答案冻结，页面离开前提示未交卷。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, onUnmounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api } from '../api'

const route = useRoute()
const router = useRouter()
const attempt = ref(null)
const answers = reactive({})
const error = ref('')
const notice = ref('')
const busy = ref(false)
const remaining = ref(0)
const result = ref(null)
const saveState = ref('idle')
const lastSavedAt = ref(null)
let ticker = null
let saver = null
let saveTimer = null
let saving = false
let hydrated = false

const saveText = computed(() => ({
  idle: '尚未保存',
  dirty: '待保存…',
  saving: '保存中…',
  saved: lastSavedAt.value ? `已保存 ${lastSavedAt.value.toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' })}` : '已保存',
  failed: '保存失败'
}[saveState.value]))

const inProgress = computed(() => attempt.value?.status === 'InProgress')
const sections = computed(() => {
  const groups = {}
  for (const q of attempt.value?.questions || []) {
    const key = q.section
    if (!groups[key]) groups[key] = { label: sectionLabel[key], items: [] }
    groups[key].items.push(q)
  }
  return groups
})
const sectionLabel = { SingleChoice: '一、单项选择', MultipleChoice: '二、多项选择', TrueFalse: '三、判断', Cloze: '四、完形填空', Essay: '五、简答' }

function parseOptions(json) {
  if (!json) return []
  try {
    const list = JSON.parse(json)
    // 历史题目以 PascalCase 存储，新题以 camelCase 存储，这里统一。
    return Array.isArray(list) ? list.map((o) => ({ key: o.key ?? o.Key, text: o.text ?? o.Text })) : []
  } catch { return [] }
}

function toggleMulti(question, key) {
  const current = new Set((answers[question.id] || '').split(''))
  if (current.has(key)) current.delete(key)
  else current.add(key)
  answers[question.id] = [...current].sort().join('')
}

function isChecked(question, key) {
  return (answers[question.id] || '').includes(key)
}

function answeredCount() {
  return Object.values(answers).filter((v) => (v || '').trim().length > 0).length
}

async function load() {
  try {
    const data = await api.get(`/exams/attempts/${route.params.id}`)
    attempt.value = data
    // 用 hydrated 包住“把服务器答案灌入响应式对象”的过程，否则 watch 会把这次初始化误判为考生修改并触发自动保存。
    hydrated = false
    for (const q of data.questions || []) answers[q.id] = q.myAnswer || ''
    hydrated = true
    remaining.value = data.remainingSeconds || 0
    if (inProgress.value) startTimers()
  } catch (e) { error.value = e.message }
}

function startTimers() {
  clearInterval(ticker)
  // 每秒只递减本地显示；归零时自动交卷，最终是否超时仍由后端按服务器时间判定。
  ticker = setInterval(() => {
    if (remaining.value > 0) remaining.value -= 1
    else if (inProgress.value) submit(true)
  }, 1000)

  clearInterval(saver)
  saver = setInterval(save, 20000)
}

async function save() {
  if (!inProgress.value || saving) return
  saving = true
  saveState.value = 'saving'
  try {
    await api.put(`/exams/attempts/${attempt.value.id}/answers`, {
      answers: Object.entries(answers).map(([questionId, answer]) => ({ questionId: Number(questionId), answer }))
    }, { noToast: true })
    saveState.value = 'saved'
    lastSavedAt.value = new Date()
  } catch (e) {
    // 自动保存不打断作答，但必须把失败状态显示出来并提供重试。
    saveState.value = 'failed'
  } finally {
    saving = false
  }
}

watch(answers, () => {
  if (!hydrated || !inProgress.value) return
  // 连续输入时只保留最后一次 1.5 秒后的保存，避免每敲一个字都打一次接口。
  saveState.value = 'dirty'
  clearTimeout(saveTimer)
  saveTimer = setTimeout(save, 1500)
}, { deep: true })

function retrySave() {
  error.value = ''
  save()
}

function beforeUnload(event) {
  if (!inProgress.value) return
  event.preventDefault()
  event.returnValue = ''
}

async function submit(auto = false) {
  if (!inProgress.value) return
  if (!auto && !confirm(`已作答 ${answeredCount()} 题，确认交卷？交卷后不可再改。`)) return
  busy.value = true
  try {
    const payload = { answers: Object.entries(answers).map(([questionId, answer]) => ({ questionId: Number(questionId), answer })) }
    result.value = await api.post(`/exams/attempts/${attempt.value.id}/submit`, payload)
    notice.value = auto ? '考试时间届满，已自动交卷。' : '已交卷。'
    clearInterval(ticker)
    clearInterval(saver)
    clearTimeout(saveTimer)
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

function timeText(seconds) {
  const m = Math.floor(seconds / 60)
  const s = seconds % 60
  return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
}

onMounted(() => { load(); window.addEventListener('beforeunload', beforeUnload) })
onUnmounted(() => {
  clearInterval(ticker)
  clearInterval(saver)
  clearTimeout(saveTimer)
  window.removeEventListener('beforeunload', beforeUnload)
})
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <div v-if="attempt">
    <div class="d-flex flex-wrap justify-content-between align-items-center mb-3">
      <div>
        <h4 class="mb-1">{{ attempt.paper }}</h4>
        <div class="small muted">
          及格 {{ attempt.passScore }} / 总分 {{ attempt.totalScore }} · 已答 {{ answeredCount() }} / {{ attempt.questions.length }}
        </div>
      </div>
      <div class="text-end">
        <div v-if="inProgress" class="fs-4 mono" :class="{ 'text-danger': remaining < 300 }">{{ timeText(remaining) }}</div>
        <div v-if="inProgress" class="small" :class="saveState === 'failed' ? 'text-danger' : 'text-secondary'">
          {{ saveText }}
          <button v-if="saveState === 'failed'" class="btn btn-link btn-sm p-0 ms-1" @click="retrySave">重试</button>
        </div>
        <button v-if="inProgress" class="btn btn-sm btn-primary" :disabled="busy" @click="submit(false)">交卷</button>
      </div>
    </div>

    <div v-if="attempt.status !== 'InProgress'" class="card mb-3">
      <div class="card-body">
        <div class="d-flex justify-content-between align-items-center">
          <div>
            <span class="badge" :class="attempt.passed ? 'text-bg-success' : 'text-bg-danger'">
              {{ attempt.passed ? '通过' : '未通过' }}
            </span>
            <span class="ms-2">客观 {{ attempt.objectiveScore }} · 主观 {{ attempt.subjectiveScore }} · 总分 {{ attempt.totalScore }}</span>
          </div>
          <span class="small muted">{{ attempt.status === 'Graded' ? '已评阅' : '待人工评阅简答题' }}</span>
        </div>
        <div v-if="result" class="small muted mt-2">本次客观题得分 {{ result.objectiveScore }}，待评 {{ result.pending }} 题。</div>
      </div>
    </div>

    <div v-for="(group, key) in sections" :key="key" class="mb-4">
      <h6 class="border-bottom pb-2">{{ group.label }}</h6>

      <div v-for="q in group.items" :key="q.id" class="exam-question">
        <div class="stem">{{ q.number }}. {{ q.stem }} <span class="small text-secondary">（{{ q.score }} 分）</span></div>

        <template v-if="q.section === 'SingleChoice' || q.section === 'Cloze'">
          <label v-for="opt in parseOptions(q.optionsJson)" :key="opt.key" class="option">
            <input type="radio" :name="`q${q.id}`" :value="opt.key" v-model="answers[q.id]" :disabled="!inProgress" />
            <span><strong>{{ opt.key }}.</strong> {{ opt.text }}</span>
          </label>
          <input v-if="!parseOptions(q.optionsJson).length" v-model="answers[q.id]" class="form-control form-control-sm mt-2" :disabled="!inProgress" placeholder="填写答案" />
        </template>

        <template v-else-if="q.section === 'MultipleChoice'">
          <label v-for="opt in parseOptions(q.optionsJson)" :key="opt.key" class="option">
            <input type="checkbox" :checked="isChecked(q, opt.key)" :disabled="!inProgress" @change="toggleMulti(q, opt.key)" />
            <span><strong>{{ opt.key }}.</strong> {{ opt.text }}</span>
          </label>
          <div class="small muted mt-1">错选不得分；漏选按比例给分。</div>
        </template>

        <template v-else-if="q.section === 'TrueFalse'">
          <label class="option"><input type="radio" :name="`q${q.id}`" value="√" v-model="answers[q.id]" :disabled="!inProgress" /><span>正确</span></label>
          <label class="option"><input type="radio" :name="`q${q.id}`" value="×" v-model="answers[q.id]" :disabled="!inProgress" /><span>错误</span></label>
        </template>

        <template v-else>
          <textarea v-model="answers[q.id]" class="form-control" rows="4" :disabled="!inProgress" placeholder="请依要点作答"></textarea>
        </template>

        <div v-if="attempt.status !== 'InProgress' && q.answer" class="small mt-2">
          <span class="text-success">标准答案：{{ q.answer }}</span>
          <span v-if="q.explanation" class="muted"> · {{ q.explanation }}</span>
        </div>
      </div>
    </div>

    <div v-if="inProgress" class="d-flex justify-content-between align-items-center border-top pt-3">
      <span class="small muted">
        改动后约 1.5 秒自动保存，另每二十秒兜底保存一次；时间届满自动交卷。
        <span :class="saveState === 'failed' ? 'text-danger fw-semibold' : ''">当前：{{ saveText }}</span>
      </span>
      <div class="d-flex gap-2">
        <button v-if="saveState === 'failed'" class="btn btn-outline-danger" @click="retrySave">重试保存</button>
        <button class="btn btn-primary" :disabled="busy" @click="submit(false)">交卷</button>
      </div>
    </div>
  </div>
</template>

