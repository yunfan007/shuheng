<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：NotificationsView.vue
// 说明：通知中心。分页查看站内通知并标记已读/全部已读；通知由业务动作生成，不允许手工伪造。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { refreshSession } from '../store'
import Pagination from '../components/Pagination.vue'

const state = reactive({ items: [], total: 0, unread: 0, page: 1, pageSize: 20, unreadOnly: false, error: '' })

async function load() {
  try {
    const data = await api.get('/notifications', { unreadOnly: state.unreadOnly, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
    state.unread = data.unread
  } catch (e) { state.error = e.message }
}

async function read(item) {
  if (item.isRead) return
  try {
    // 先本地扣减未读数再刷新会话，保证顶栏红点立即消失；若接口失败会走 catch，页面下次加载会纠正。
    await api.post(`/notifications/${item.id}/read`)
    item.isRead = true
    state.unread = Math.max(0, state.unread - 1)
    await refreshSession()
  } catch (e) { state.error = e.message }
}

async function readAll() {
  try {
    await api.post('/notifications/read-all')
    await load()
    await refreshSession()
  } catch (e) { state.error = e.message }
}

const hasUnread = computed(() => state.unread > 0)
onMounted(load)
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <div class="btn-group btn-group-sm">
      <button class="btn" :class="!state.unreadOnly ? 'btn-primary' : 'btn-outline-secondary'" @click="state.unreadOnly = false; state.page = 1; load()">全部</button>
      <button class="btn" :class="state.unreadOnly ? 'btn-primary' : 'btn-outline-secondary'" @click="state.unreadOnly = true; state.page = 1; load()">未读（{{ state.unread }}）</button>
    </div>
    <button class="btn btn-sm btn-outline-primary ms-auto" :disabled="!hasUnread" @click="readAll">全部标为已读</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <ul class="list-group list-group-flush">
      <li v-for="item in state.items" :key="item.id" class="list-group-item" :class="{ 'bg-light': !item.isRead }">
        <div class="d-flex justify-content-between align-items-start gap-3">
          <div>
            <div class="fw-semibold">
              <span v-if="!item.isRead" class="badge text-bg-danger me-1">新</span>
              {{ item.title }}
            </div>
            <div class="small muted mt-1">{{ item.content }}</div>
            <div class="small text-secondary mt-1">{{ formatDate(item.createdAt) }} · {{ item.type }}</div>
          </div>
          <button v-if="!item.isRead" class="btn btn-sm btn-link" @click="read(item)">标为已读</button>
        </div>
      </li>
      <li v-if="!state.items.length" class="list-group-item empty"><i class="bi bi-inbox"></i>暂无通知</li>
    </ul>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />
</template>

