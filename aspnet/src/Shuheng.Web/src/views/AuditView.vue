<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：AuditView.vue
// 说明：审计日志页。审计员、常委会委员与管理员可读，支持按分类、关键字和时间筛选；日志是只读事实记录，不提供修改或删除入口，清理仍只允许管理员。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 50, category: '', q: '', categories: [], error: '' })
// 审计员/常委会委员可读，清理仍只允许日常管理员；按钮显隐仅是体验，后端会再次校验。
const canPrune = computed(() => !!(session.user?.isAdmin || session.user?.isFounder))

async function load() {
  try {
    const data = await api.get('/audit', { category: state.category, q: state.q, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
    if (!state.categories.length) state.categories = await api.get('/audit/categories')
  } catch (e) { state.error = e.message }
}

async function prune() {
  if (!confirm('将按系统设置的留存月数删除更早的审计日志，是否继续？')) return
  try {
    const result = await api.post('/audit/prune')
    state.error = ''
    alert(`已清理 ${result.removed} 条过期日志（保留 ${result.months} 个月）。`)
    await load()
  } catch (e) { state.error = e.message }
}

onMounted(load)
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <select v-model="state.category" class="form-select form-select-sm" style="max-width: 160px" @change="state.page = 1; load()">
      <option value="">全部类别</option>
      <option v-for="c in state.categories" :key="c" :value="c">{{ c }}</option>
    </select>
    <input v-model="state.q" class="form-control form-control-sm" style="max-width: 240px" placeholder="动作或详情关键词" @keyup.enter="state.page = 1; load()" />
    <button class="btn btn-sm btn-outline-secondary" @click="state.page = 1; load()"><i class="bi bi-search"></i></button>
    <span class="small muted ms-auto">日志不可修改，按设置留存。</span>
    <button v-if="canPrune" class="btn btn-sm btn-outline-danger" @click="prune">清理过期日志</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table table-sm align-middle mb-0">
      <thead><tr><th>时间</th><th>经办</th><th>动作</th><th>类别</th><th>详情</th><th>来源</th></tr></thead>
      <tbody>
        <tr v-for="log in state.items" :key="log.id">
          <td class="small text-secondary text-nowrap">{{ formatDate(log.createdAt) }}</td>
          <td class="small">{{ log.member }}</td>
          <td class="small">{{ log.action }}</td>
          <td class="small"><span class="badge badge-soft">{{ log.category }}</span></td>
          <td class="small">{{ (log.detail || '').slice(0, 80) }}</td>
          <td class="small mono text-secondary">{{ log.ipAddress }}</td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="6" class="empty">暂无日志</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />
</template>

