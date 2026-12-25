<script setup>
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, formatDate } from '../api'

const router = useRouter()
const route = useRoute()
const catalog = ref([]), queue = ref([]), query = ref(''), chapterId = ref(1)
const page = ref({items: [], total: 0, page: 1}), tab = ref('catalog')
const draft = ref(null), detail = ref(null), note = ref(''), busy = ref(false), error = ref('')
const labels = { catalog: '按条款办理', mine: '我的登记', inbox: '待我经办', handled: '经办台账' }
const statuses = { Closed: '已归档', Withdrawn: '已撤回', Rejected: '已退结' }
const levels = ['', '一般 · 24 小时内', '重大 · 2 小时内', '特别重大 · 即时报告']
// 接口按章下发业务入口、补录字段和各阶段名称。按章号索引，不把数组位置当作章号。
const chapters = computed(() => new Map(catalog.value.map(c => [c.id, c])))
const chapter = computed(() => chapters.value.get(chapterId.value))
const articleCount = computed(() => catalog.value.reduce((sum, c) => sum + c.articles.length, 0))
const stamp = seconds => formatDate(seconds * 1000)
const overdue = row => row.due && row.due * 1000 < Date.now()
const matches = computed(() => {
  const text = query.value.trim()
  const byChapter = text.match(/^第?\s*(\d+)\s*章$/)
  const q = byChapter ? '' : text.replace(/^第?\s*(\d+)\s*条$/, '$1')
  const all = byChapter ? catalog.value.filter(c => c.id === Number(byChapter[1])) : q ? catalog.value : [chapter.value]
  return all.flatMap(c => c.articles.map((title, i) => ({ title, c, n: c.first + i })))
    .filter(x => !q || String(x.n) === q || x.title.includes(q) || x.c.title.includes(q))
})
async function run(work) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try { await work() } catch (e) { error.value = e.message } finally { busy.value = false }
}
function loadCatalog() {
  run(async () => {
    const result = await api.get('/charter', null, { noToast: true })
    if (!result.chapters?.length) throw new Error('暂无纲要目录，请联系管理员核对配置。')
    // 每个入口只解析一次；旧部署缺少对应页面时仍可查阅并登记，不跳转到 404。
    catalog.value = result.chapters.map(c => {
      const target = router.resolve('/' + c.view)
      return { ...c, destination: target.name === 'not-found' ? null : target.meta.title }
    })
    const requested = Number(route.query.chapter)
    chapterId.value = chapters.value.has(requested) ? requested : catalog.value[0].id
    queue.value = result.queue || []
  })
}
async function load(scope, number = 1) {
  if (scope !== 'catalog') page.value = await api.get('/charter/records', { scope, page: number })
  tab.value = scope
  draft.value = detail.value = null
  note.value = ''
}
function register({ c, n, title }) {
  chapterId.value = c.id
  draft.value = { chapter: c.id, article: n, subject: title, fields: c.fields.map(() => ''), severity: 1, time: '' }
}
async function show(id) {
  detail.value = await api.get(`/charter/records/${id}`)
  chapterId.value = detail.value.chapter
  note.value = ''
}
function submit() {
  run(async () => {
    const {time, ...data} = draft.value
    if (time) data.known = Math.floor(new Date(time).getTime() / 1000)
    const { id } = await api.post('/charter/records', data)
    draft.value = null
    tab.value = 'mine'
    page.value.page = 1
    await show(id)
  })
}
function act(action) {
  run(async () => {
    const { id, revision } = detail.value
    try { await api.post(`/charter/records/${id}/actions`, { action, revision, note: note.value }) }
    catch (e) {
      // 并发经办时先显示最新阶段，保留未提交的说明供核对；绝不自动推进下一环。
      if (e.status === 409) {
        const unsent = note.value
        await show(id)
        note.value = unsent
      }
      throw e
    }
    await show(id)
  })
}
onMounted(loadCatalog)
</script>

<template>
  <div class="charter">
    <div v-if="chapter" class="d-flex gap-2 flex-wrap align-items-center mb-3">
      <button v-for="key in (queue.length ? Object.keys(labels) : ['catalog', 'mine'])" :key="key" class="btn btn-sm"
        :class="tab === key ? 'btn-primary' : 'btn-outline-secondary'" :disabled="busy" @click="run(() => load(key))">{{ labels[key] }}</button>
      <small class="ms-auto text-muted">正文索引 · {{ catalog.length }} 章 / {{ articleCount.toLocaleString('zh-CN') }} 条</small>
    </div>
    <div v-if="error" class="alert alert-danger" role="alert">{{ error }}
      <button v-if="!chapter" class="btn btn-link btn-sm" :disabled="busy" @click="loadCatalog">重试</button>
    </div>
    <div v-if="!chapter && busy" role="status">正在加载纲要…</div>
    <template v-if="chapter">
      <div v-if="draft || detail" class="card p-3 p-md-4">
        <div class="d-flex align-items-center flex-wrap gap-2 mb-3">
          <button class="btn btn-sm btn-light" :disabled="busy" @click="run(() => load(tab, page.page))">← 返回</button>
          <strong>第 {{ chapter.id }} 章　{{ chapter.title }} · 第 {{ (draft || detail).article }} 条</strong>
          <RouterLink v-if="chapter.destination" class="ms-auto" :to="'/' + chapter.view">前往{{ chapter.destination }} ↗</RouterLink>
        </div>
        <p class="small text-muted">此处记录履办凭证，不代替正式审批、表决、裁判或划款。只填写必要摘要和业务编号，敏感原件请在相应模块受控保存。</p>
        <ol class="stages d-flex flex-wrap gap-2 list-unstyled">
          <li v-for="(s, i) in chapter.stages" :key="s" :class="{done: detail && i < detail.stage, current: detail?.state === 'Open' && i === detail.stage}">{{ i + 1 }}. {{ s }}</li>
        </ol>
        <form v-if="draft" @submit.prevent="submit">
          <label class="mb-3 w-100">主题<input required maxlength="120" class="form-control mt-1" v-model.trim="draft.subject"></label>
          <div v-if="chapter.id === 71" class="row g-2 mb-3">
            <label class="col-sm-6">事故等级<select class="form-select" v-model="draft.severity"><option v-for="i in 3" :value="i" :key="i">{{ levels[i] }}</option></select></label>
            <label class="col-sm-6">知悉时间（本地）<input type="datetime-local" class="form-control" v-model="draft.time" required></label>
            <small>请立即同步报告所属机关与工委会，不等调查结束再报。迟报仍予登记。</small>
          </div>
          <label v-for="(field, i) in chapter.fields" :key="field" class="d-block mb-3">{{ field }}<textarea class="form-control mt-1" v-model.trim="draft.fields[i]" rows="2" maxlength="1000" required></textarea></label>
          <button class="btn btn-primary" :disabled="busy">提交登记</button>
        </form>
        <template v-else>
          <h5>#{{ detail.id }} · {{ detail.subject }}</h5>
          <p class="text-muted small">登记人 #{{ detail.applicantId }} · {{ stamp(detail.created) }} · {{ statuses[detail.state] || '在办' }}</p>
          <p v-if="detail.severity">{{ levels[detail.severity] }} · 知悉于 {{ stamp(detail.known) }}</p>
          <p v-if="detail.due" :class="{'text-danger': overdue(detail)}">{{ detail.stage < 2 ? '调查报告' : '整改计划' }}参考期限：{{ stamp(detail.due) }}（工作日按周一至周五）</p>
          <dl v-for="(value, i) in detail.fields" :key="i"><dt>{{ chapter.fields[i] }}</dt><dd>{{ value }}</dd></dl>
          <div v-for="event in detail.events" :key="event.id" class="border-top py-2">
            <strong>{{ event.label }}</strong> <small class="text-muted">· #{{ event.actorId }} · {{ stamp(event.at) }}</small><div class="memo">{{ event.note }}</div>
          </div>
          <div v-if="detail.state === 'Open'" class="mt-3">
            <textarea class="form-control mb-2" v-model.trim="note" maxlength="2000" aria-label="凭证或说明" placeholder="填写凭证编号、核查结果或操作理由"></textarea>
            <fieldset class="d-flex gap-2 flex-wrap" :disabled="busy || !note">
              <button v-if="!detail.mine" class="btn btn-primary" @click="act('advance')">确认：{{ chapter.stages[detail.stage] }}</button>
              <button class="btn btn-outline-primary" @click="act('supplement')">补充材料</button>
              <button v-if="detail.mine && !detail.stage && chapter.id !== 71" class="btn btn-outline-danger" @click="act('withdraw')">撤回</button>
              <button v-if="!detail.mine && chapter.id !== 71" class="btn btn-outline-danger" @click="act('reject')">退结</button>
              <button v-if="!detail.mine && chapter.id === 71 && detail.stage < 2 && !detail.extended && !overdue(detail)" class="btn btn-outline-secondary" @click="act('extend')">调查延期十日（仅一次）</button>
            </fieldset>
          </div>
        </template>
      </div>
      <div v-else-if="tab === 'catalog'" class="card p-3">
        <div class="row g-2 mb-3">
          <div class="col-lg-6"><select class="form-select" aria-label="选择章节" v-model="chapterId" @change="query = ''">
            <option v-for="c in catalog" :key="c.id" :value="c.id">第 {{ c.id }} 章　{{ c.title }}</option>
          </select></div>
          <div class="col-lg-6"><input type="search" v-model="query" class="form-control" placeholder="输入条号、章号或名称，如 1292、第42章、回避" aria-label="检索条款"></div>
        </div>
        <small class="text-muted mb-2">{{ matches.length }} 条 · 点击业务入口办理原业务，选择“登记”跟踪各环节凭证。条名供定位，条文以制度库正式版本为准。</small>
        <p v-if="!matches.length" class="text-center py-3">未找到相关条款。<button class="btn btn-link btn-sm" @click="query = ''">清空搜索</button></p>
        <div v-for="item in matches" :key="item.n" class="line">
          <span class="text-muted">第 {{ item.n }} 条</span><span class="flex-grow-1">{{ item.title }} <small v-if="query" class="text-muted">· {{ item.c.title }}</small></span>
          <RouterLink v-if="item.c.destination" :to="'/' + item.c.view">{{ item.c.destination }} ↗</RouterLink>
          <small v-else class="text-muted">业务入口暂不可用</small>
          <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="register(item)">登记</button>
        </div>
      </div>
      <div v-else class="card p-3">
        <p class="text-muted small">{{ labels[tab] }} · 共 {{ page.total }} 项</p>
        <div v-if="!page.items.length" class="py-4 text-center">暂无记录</div>
        <div class="line" v-for="row in page.items" :key="row.id">
          <span class="text-muted">#{{ row.id }}</span><button class="btn btn-link p-0 text-start flex-grow-1" :disabled="busy" @click="run(() => show(row.id))">{{ row.subject }}</button>
          <small v-if="row.due" :class="{'text-danger': overdue(row)}">{{ stamp(row.due) }} 到期</small>
          <span>{{ statuses[row.state] || chapters.get(row.chapter)?.stages[row.stage] || '在办' }}</span>
        </div>
        <div class="mt-3 d-flex gap-2" v-if="page.pages > 1 || page.page > 1">
          <button v-for="d in [-1, 1]" :key="d" class="btn btn-sm btn-outline-secondary" :disabled="busy || page.page + d < 1 || (d > 0 && page.page >= page.pages)" @click="run(() => load(tab, page.page + d))">{{ d === 1 ? '下一页' : '上一页' }}</button>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.charter { overflow-wrap: anywhere; }
.line { display: flex; align-items: center; flex-wrap: wrap; gap: .8rem; border-top: 1px solid var(--bs-border-color); padding: .72rem 0; }
.line > :first-child { min-width: 6rem; }
.stages li { padding: .34rem .6rem; font-size: .86rem; border-radius: .35rem; background: var(--bs-tertiary-bg); }
.stages .done { background: var(--bs-success-bg-subtle); color: var(--bs-success-text-emphasis); }
.stages .current { background: var(--bs-primary-bg-subtle); color: var(--bs-primary-text-emphasis); }
.memo, dd { white-space: pre-wrap; }
</style>
