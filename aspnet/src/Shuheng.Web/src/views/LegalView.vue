<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：LegalView.vue
// 说明：制度库列表。按状态和关键字检索制度，管理员可新建草稿；列表中的状态决定进入详情后能执行的动作。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const kind = ref('')
const q = ref('')
const includeRepealed = ref(false)
const documents = ref([])
const results = ref([])
const searching = ref(false)
const error = ref('')
const showCreate = ref(false)
const busy = ref(false)
const orgUnits = ref([])
const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)

const form = reactive({
  kind: 'Rule', rank: 'Internal', title: '', docNumber: '', summary: '',
  body: '', effectiveAt: '', issuingOrgUnitId: null
})
const rankLabels = { Constitutional: '纲要', Statutory: '章程/法律', Administrative: '行政命令', Plan: '发展计划', Internal: '内部规程' }

const kinds = [
  ['', '全部'], ['Charter', '纲要'], ['Statute', '章程'], ['Order', '行政命令'],
  ['Plan', '发展计划'], ['Rule', '规程'], ['Notice', '公告']
]
const kindLabels = Object.fromEntries(kinds.filter((k) => k[0]))

async function load() {
  error.value = ''
  try {
    documents.value = await api.get('/legal/documents', { kind: kind.value, q: q.value, includeRepealed: includeRepealed.value })
  } catch (e) {
    error.value = e.message
  }
}

async function submitCreate() {
  busy.value = true
  try {
    const result = await api.post('/legal/documents', {
      ...form,
      issuingOrgUnitId: form.issuingOrgUnitId ? Number(form.issuingOrgUnitId) : null,
      effectiveAt: form.effectiveAt || null
    })
    showCreate.value = false
    Object.assign(form, {
      kind: 'Rule', rank: 'Internal', title: '', docNumber: '', summary: '',
      body: '', effectiveAt: '', issuingOrgUnitId: null
    })
    await load()
    if (result?.id) window.location.href = `/legal/${result.id}`
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}

let timer = null
watch(q, () => {
  clearTimeout(timer)
  timer = setTimeout(async () => {
    await load()
    if (q.value.trim().length >= 2) {
      searching.value = true
      try {
        results.value = await api.get('/legal/articles/search', { q: q.value, limit: 20 })
      } catch { results.value = [] }
      finally { searching.value = false }
    } else {
      results.value = []
    }
  }, 300)
})

onMounted(async () => {
  await load()
  if (isAdmin.value) {
    try { orgUnits.value = await api.get('/org-units', { operational: true }) } catch { /* ignore */ }
  }
})
</script>

<template>
  <div class="row g-3">
    <div class="col-lg-8">
      <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
        <div class="btn-group btn-group-sm">
          <button v-for="item in kinds" :key="item[0]" class="btn"
            :class="kind === item[0] ? 'btn-primary' : 'btn-outline-secondary'"
            @click="kind = item[0]; load()">{{ item[1] }}</button>
        </div>
        <input v-model="q" class="form-control form-control-sm ms-auto" style="max-width: 240px" placeholder="检索制度或条文…" />
        <div class="form-check form-check-inline small mb-0">
          <input v-model="includeRepealed" class="form-check-input" type="checkbox" id="repealed" @change="load" />
          <label class="form-check-label" for="repealed">含已废止</label>
        </div>
        <button v-if="isAdmin" class="btn btn-sm btn-primary" @click="showCreate = true">
          <i class="bi bi-plus-lg me-1"></i>起草制度
        </button>
      </div>

      <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

      <div class="row g-2">
        <div v-for="doc in documents" :key="doc.id" class="col-md-6">
          <RouterLink :to="`/legal/${doc.id}`" class="text-decoration-none">
            <div class="card h-100">
              <div class="card-body">
                <div class="d-flex justify-content-between align-items-start">
                  <div class="mono small text-secondary">{{ doc.docNumber }}</div>
                  <StatusBadge :status="doc.status" :label="doc.statusLabel || doc.status" />
                </div>
                <h6 class="mt-2 mb-1">{{ doc.title }}</h6>
                <div class="small muted">{{ doc.summary || '—' }}</div>
                <div class="d-flex justify-content-between mt-3 small text-secondary">
                  <span>{{ kindLabels[doc.kind] || doc.kind }}</span>
                  <span>{{ doc.articleCount || 0 }} 条</span>
                </div>
                <div class="small text-secondary mt-1">施行 {{ formatDate(doc.effectiveAt, false) }}</div>
              </div>
            </div>
          </RouterLink>
        </div>
        <div v-if="!documents.length" class="col-12"><div class="empty"><i class="bi bi-journal"></i>未检索到制度文书</div></div>
      </div>
    </div>

    <div class="col-lg-4">
      <div class="card">
        <div class="card-header"><i class="bi bi-search"></i>条文检索</div>
        <div class="card-body">
          <div v-if="searching" class="small muted">检索中…</div>
          <div v-else-if="!results.length" class="small muted">输入两字以上关键词，可跨全部制度检索条文。</div>
          <ul v-else class="list-unstyled mb-0">
            <li v-for="item in results" :key="item.id" class="mb-3 pb-2 border-bottom">
              <RouterLink :to="`/legal/${item.documentId}`" class="small fw-semibold text-decoration-none">
                {{ item.document }} · 第{{ item.articleNumber }}条
              </RouterLink>
              <div class="small muted">{{ (item.heading || '').slice(0, 80) }}{{ item.heading?.length > 80 ? '…' : '' }}</div>
              <div class="small muted" v-if="item.excerpt">{{ item.excerpt }}</div>
            </li>
          </ul>
        </div>
      </div>
      <div class="card mt-3">
        <div class="card-header"><i class="bi bi-info-circle"></i>效力层级</div>
        <div class="card-body small muted">
          纲要为根本法；章程、法律次之；行政命令、设置令再次；发展计划与内部规程不得与上位法抵触。
        </div>
      </div>
    </div>
  </div>

  <AppModal v-model="showCreate" title="起草制度文书" size="modal-lg" :busy="busy" @confirm="submitCreate">
    <div class="row g-3">
      <div class="col-md-6">
        <label class="form-label small">文书种类 *</label>
        <select v-model="form.kind" class="form-select">
          <option value="Charter">纲要</option><option value="Statute">章程</option>
          <option value="Order">行政命令</option><option value="Plan">发展计划</option>
          <option value="Rule">内部规程</option><option value="Notice">公告</option>
          <option value="Judgment">裁决</option>
        </select>
      </div>
      <div class="col-md-6">
        <label class="form-label small">效力层级 *</label>
        <select v-model="form.rank" class="form-select">
          <option v-for="(label, value) in rankLabels" :key="value" :value="value">{{ label }}</option>
        </select>
      </div>
      <div class="col-12"><label class="form-label small">标题 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-md-6"><label class="form-label small">文号</label><input v-model="form.docNumber" class="form-control" placeholder="如 SHUHENG-RULE-2026-001" /></div>
      <div class="col-md-6">
        <label class="form-label small">发布机关</label>
        <select v-model="form.issuingOrgUnitId" class="form-select">
          <option :value="null">—</option>
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-6"><label class="form-label small">施行日期</label><input v-model="form.effectiveAt" type="datetime-local" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">摘要</label><input v-model="form.summary" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">正文</label><textarea v-model="form.body" class="form-control" rows="6" placeholder="可先写总则与正文，公布后不可直接改写。"></textarea></div>
    </div>
  </AppModal>
</template>

