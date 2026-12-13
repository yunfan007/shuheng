<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：LegalDetailView.vue
// 说明：制度详情页。按章条展示制度正文，支持条文检索、公布、暂停施行、恢复、废止和追加条文；草稿只对管理员可见，已公布内容不能直接改写。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const route = useRoute()
const doc = ref(null)
const error = ref('')
const filter = ref('')
const chapter = ref('')
const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
const showArticle = ref(false)
const busy = ref(false)
const articleForm = reactive({ chapter: '', chapterOrder: 0, articleNumber: 1, heading: '', text: '' })

const statusLabels = { Draft: '草拟', Published: '已公布', Suspended: '暂停施行', Repealed: '已废止' }

const kindLabels = {
  Charter: '基本纲要', Statute: '章程', Order: '行政命令', Plan: '发展计划',
  Rule: '规程', Notice: '公告', Treaty: '协议'
}

const orderOf = computed(() => {
  const map = new Map()
  for (const item of doc.value?.chapters || []) map.set(item.title || '正文', item.order || 0)
  return map
})

const grouped = computed(() => {
  if (!doc.value?.articles) return []
  const keyword = filter.value.trim()
  const map = new Map()
  for (const article of doc.value.articles) {
    if (chapter.value && (article.chapter || '正文') !== chapter.value) continue
    if (keyword && !(`${article.heading || ''}${article.text || ''}`.includes(keyword))) continue
    const key = article.chapter || '正文'
    if (!map.has(key)) map.set(key, { title: key, order: orderOf.value.get(key) ?? 0, items: [] })
    map.get(key).items.push(article)
  }
  return [...map.values()].sort((a, b) => a.order - b.order)
})

async function load() {
  try {
    doc.value = await api.get(`/legal/documents/${route.params.id}`, { withArticles: true })
  } catch (e) {
    error.value = e.message
  }
}

async function publish() {
  if (!confirm('公布后正文不可直接改写，只能经废止另拟程序修正。确认公布？')) return
  busy.value = true
  try {
    await api.post(`/legal/documents/${doc.value.id}/publish`, {})
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function repeal() {
  const reason = prompt('请填写废止理由：')
  if (reason === null) return
  busy.value = true
  try {
    await api.post(`/legal/documents/${doc.value.id}/repeal`, { reason })
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function suspend() {
  const reason = prompt('请填写暂停施行理由：')
  if (reason === null) return
  busy.value = true
  try {
    await api.post(`/legal/documents/${doc.value.id}/suspend`, { reason })
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function resume() {
  busy.value = true
  try {
    await api.post(`/legal/documents/${doc.value.id}/resume`)
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function addArticle() {
  const number = Number(articleForm.articleNumber)
  const nextOrder = Math.max(0, ...(doc.value?.articles || []).map((a) => a.orderIndex || 0)) + 1
  busy.value = true
  try {
    await api.post(`/legal/documents/${doc.value.id}/articles`, {
      articles: [{
        chapter: articleForm.chapter,
        chapterOrder: Number(articleForm.chapterOrder) || 0,
        articleNumber: number,
        heading: articleForm.heading,
        text: articleForm.text
      }]
    })
    showArticle.value = false
    Object.assign(articleForm, { chapter: '', chapterOrder: 0, articleNumber: number + 1, heading: '', text: '' })
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function removeArticle(article) {
  if (!confirm(`删除第${article.articleNumber}条？`)) return
  try {
    await api.del(`/legal/documents/${doc.value.id}/articles/${article.id}`)
    await load()
  } catch (e) { error.value = e.message }
}

onMounted(load)

function printDoc() { window.print() }
</script>

<template>
  <div v-if="error" class="alert alert-danger">{{ error }}</div>

  <div v-if="doc">
    <div class="d-flex flex-wrap justify-content-between align-items-start mb-3 no-print">
      <div>
        <div class="mono small text-secondary">{{ doc.docNumber }}</div>
        <h4 class="mb-1">{{ doc.title }}</h4>
        <div class="small muted">
          {{ kindLabels[doc.kind] || doc.kind }} · 公布 {{ formatDate(doc.publishedAt, false) }} · 施行 {{ formatDate(doc.effectiveAt, false) }}
          <span v-if="doc.repealedAt"> · 废止 {{ formatDate(doc.repealedAt, false) }}</span>
        </div>
      </div>
      <div class="d-flex gap-2 align-items-center">
        <StatusBadge :status="doc.status" :label="statusLabels[doc.status] || doc.status" />
        <button v-if="isAdmin && doc.status === 'Draft'" class="btn btn-sm btn-primary" :disabled="busy" @click="publish">公布</button>
        <button v-if="isAdmin && doc.status === 'Draft'" class="btn btn-sm btn-outline-primary" @click="showArticle = true">录入条文</button>
        <button v-if="isAdmin && doc.status === 'Published'" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="suspend">暂停施行</button>
        <button v-if="isAdmin && doc.status === 'Suspended'" class="btn btn-sm btn-outline-primary" :disabled="busy" @click="resume">恢复施行</button>
        <button v-if="isAdmin && ['Published','Suspended'].includes(doc.status)" class="btn btn-sm btn-outline-danger" :disabled="busy" @click="repeal">废止</button>
        <button class="btn btn-sm btn-outline-secondary" @click="printDoc"><i class="bi bi-printer me-1"></i>打印</button>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-3 no-print">
        <div class="card">
          <div class="card-header">目录</div>
          <div class="card-body p-2">
            <div class="small px-2 py-1 text-secondary">共 {{ doc.articleCount }} 条</div>
            <button class="btn btn-sm w-100 text-start" :class="chapter === '' ? 'btn-primary' : 'btn-link'"
              @click="chapter = ''">全部</button>
            <button v-for="item in doc.chapters" :key="item.order" class="btn btn-sm w-100 text-start"
              :class="chapter === (item.title || '正文') ? 'btn-primary' : 'btn-link'"
              @click="chapter = item.title || '正文'">
              {{ item.title || '正文' }} <span class="small opacity-75">({{ item.count }})</span>
            </button>
          </div>
        </div>
      </div>

      <div class="col-lg-9">
        <div class="card">
          <div class="card-body">
            <div class="mb-3 no-print">
              <input v-model="filter" class="form-control form-control-sm" placeholder="在本制度内检索文义…" />
            </div>
            <div v-if="doc.summary" class="alert alert-light border small">{{ doc.summary }}</div>

            <section v-for="group in grouped" :key="group.title" class="mb-4">
              <h6 class="border-bottom pb-2 mb-3">{{ group.title }}</h6>
              <div v-for="article in group.items" :key="article.id" class="legal-article">
                <p class="mb-1">
                  <span class="article-no">第{{ article.articleNumber }}条</span>{{ article.heading }}
                  <button v-if="isAdmin && doc.status === 'Draft'" class="btn btn-sm btn-link text-danger p-0 ms-2 no-print"
                    @click="removeArticle(article)">删除</button>
                </p>
                <p v-if="article.text" class="mb-1 legal-body">{{ article.text }}</p>
              </div>
            </section>

            <div v-if="!grouped.length" class="empty"><i class="bi bi-search"></i>未匹配到条文</div>
          </div>
        </div>
      </div>
    </div>
  </div>

  <AppModal v-model="showArticle" title="录入条文" size="modal-lg" :busy="busy" @confirm="addArticle">
    <div class="row g-3">
      <div class="col-md-4"><label class="form-label small">章名</label><input v-model="articleForm.chapter" class="form-control" placeholder="如 第一章 总则" /></div>
      <div class="col-md-4"><label class="form-label small">章序</label><input v-model="articleForm.chapterOrder" type="number" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">条号 *</label><input v-model="articleForm.articleNumber" type="number" min="1" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">条标</label><input v-model="articleForm.heading" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">条文正文</label><textarea v-model="articleForm.text" class="form-control" rows="6"></textarea></div>
    </div>
    <div class="small muted mt-2">仅草拟中的文书可录入或删改条文；公布后条文冻结。</div>
  </AppModal>
</template>

