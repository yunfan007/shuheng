<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：BookNumbersView.vue
// 说明：书籍号编定页。维护语种/内容代码，按年度分配九位书籍号并记录打印、作废；作废号码保留不可复用，截止日按工作日计算。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 20, q: '', status: '', error: '' })
const codes = ref({ languages: [], contents: [] })
const showForm = ref(false)
const busy = ref(false)
const orgUnits = ref([])
const form = reactive({ languageCode: 9, contentCode: 27, title: '', wordCount: 0, firstPrintYear: new Date().getFullYear(), applicantOrgUnitId: null, note: '' })
const preview = computed(() => {
  const lang = codes.value.languages.find((c) => c.code === Number(form.languageCode))
  const content = codes.value.contents.find((c) => c.code === Number(form.contentCode))
  return `${form.languageCode}｜${String(form.contentCode).padStart(2, '0')}－${String(new Date().getFullYear() % 100).padStart(2, '0')}### ${lang?.label || ''} · ${content?.label || ''}`
})

async function load() {
  try {
    const data = await api.get('/book-numbers', { q: state.q, status: state.status, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

async function submit() {
  if (!form.title.trim()) { state.error = '书名不可为空。'; return }
  if (Number(form.wordCount) <= 0) { state.error = '字数必须大于零。'; return }
  if (!form.applicantOrgUnitId) { state.error = '请选择申请机关。'; return }
  busy.value = true
  try {
    const result = await api.post('/book-numbers', {
      ...form,
      languageCode: Number(form.languageCode),
      contentCode: Number(form.contentCode),
      wordCount: Number(form.wordCount),
      firstPrintYear: Number(form.firstPrintYear),
      applicantOrgUnitId: Number(form.applicantOrgUnitId)
    })
    alert(`已编定：${result.number}（${result.composition}）`)
    showForm.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function markPrinted(item) {
  try { await api.post(`/book-numbers/${item.id}/print`); await load() } catch (e) { state.error = e.message }
}

async function voidNumber(item) {
  const reason = prompt('作废理由')
  if (reason === null) return
  try { await api.post(`/book-numbers/${item.id}/void`, { reason }); await load() } catch (e) { state.error = e.message }
}

onMounted(async () => {
  await load()
  try {
    codes.value = await api.get('/book-numbers/codes')
    orgUnits.value = await api.get('/org-units', { operational: true })
    if (session.user?.orgUnitId) form.applicantOrgUnitId = session.user.orgUnitId
    else if (orgUnits.value.length) form.applicantOrgUnitId = orgUnits.value[0].id
  } catch (e) { state.error = e.message }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <input v-model="state.q" class="form-control form-control-sm" style="max-width: 200px" placeholder="书籍号 / 书名" @keyup.enter="state.page = 1; load()" />
    <select v-model="state.status" class="form-select form-select-sm" style="max-width: 140px" @change="state.page = 1; load()">
      <option value="">全部</option><option value="Allocated">已编定</option>
      <option value="Printed">已编印</option><option value="Voided">已作废</option>
    </select>
    <button class="btn btn-sm btn-primary ms-auto" @click="showForm = true"><i class="bi bi-upc-scan me-1"></i>申请书籍号</button>
  </div>

  <div class="alert alert-light border small">
    书籍号九位：语言类别一位、内容类别二位、连接号、年份二位、流水号三位。语言码 5 英文 / 6 繁体 / 7 葡萄牙文 / 8 文言 / 9 白话；
    内容码 15 技术文档 / 59 短篇 / 17 中长单篇 / 27 综合文集 / 61 专题文集 / 42 丛书。
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>书籍号</th><th>书名</th><th>类别</th><th>申请机关</th><th>编定</th><th>使用期限</th><th>状态</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td class="mono fw-semibold">{{ item.number }}</td>
          <td>{{ item.title }}<div class="small muted">{{ item.language }} · {{ item.category }}</div></td>
          <td class="small">{{ item.wordCount ? item.wordCount.toLocaleString() + ' 字' : '—' }}</td>
          <td class="small">{{ item.orgUnit }}</td>
          <td class="small text-secondary">{{ formatDate(item.allocatedAt, false) }}</td>
          <td class="small" :class="{ 'text-danger': item.overdue }">{{ formatDate(item.deadline, false) }}</td>
          <td><StatusBadge :status="item.status" :label="item.status === 'Allocated' ? '已编定' : item.status === 'Printed' ? '已编印' : '已作废'" /></td>
          <td class="text-end">
            <button v-if="item.status === 'Allocated'" class="btn btn-sm btn-link" @click="markPrinted(item)">登记编印</button>
            <button v-if="item.status === 'Allocated'" class="btn btn-sm btn-link text-danger" @click="voidNumber(item)">作废</button>
          </td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="8" class="empty"><i class="bi bi-upc"></i>暂无记录</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showForm" title="申请书籍号" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
      <div class="col-12"><div class="alert alert-light border small mb-0">预计号段：<span class="mono">{{ preview }}</span>（流水号由秘书处按序编定）</div></div>
      <div class="col-md-6">
        <label class="form-label small">语言类别</label>
        <select v-model="form.languageCode" class="form-select">
          <option v-for="c in codes.languages" :key="c.code" :value="c.code">{{ c.code }} · {{ c.label }}</option>
        </select>
      </div>
      <div class="col-md-6">
        <label class="form-label small">内容类别</label>
        <select v-model="form.contentCode" class="form-select">
          <option v-for="c in codes.contents" :key="c.code" :value="c.code">{{ c.code }} · {{ c.label }}</option>
        </select>
      </div>
      <div class="col-12"><label class="form-label small">书名 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">字数</label><input v-model="form.wordCount" type="number" min="1" class="form-control" /></div>
      <div class="col-md-4"><label class="form-label small">首印年份</label><input v-model="form.firstPrintYear" type="number" class="form-control" /></div>
      <div class="col-md-4">
        <label class="form-label small">申请机关</label>
        <select v-model="form.applicantOrgUnitId" class="form-select">
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-12"><label class="form-label small">备注</label><input v-model="form.note" class="form-control" /></div>
    </div>
  </AppModal>
</template>

