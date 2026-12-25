<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：App.vue
// 说明：应用外壳。负责登录态下的侧栏导航、顶栏用户菜单、通知入口和全局 Toast 挂载；导航项按角色和管理范围显隐，但最终权限仍以后端为准。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, onUnmounted, reactive, watch } from 'vue'
import { RouterLink, RouterView, useRoute, useRouter } from 'vue-router'
// 仅加载下拉菜单行为，否则 Bootstrap 样式不会响应顶栏的账户和退出入口。
import 'bootstrap/js/dist/dropdown'
import { notifyError } from './api'
import { logout, session } from './store'
import ToastHost from './components/ToastHost.vue'

const route = useRoute()
const router = useRouter()
const ui = reactive({ navOpen: false })

const groups = [
  {
    title: '会务',
    items: [
      { to: '/', icon: 'bi-grid-1x2', label: '总览' },
      { to: '/charter', icon: 'bi-journal-check', label: '纲要与履办', activeOnly: true },
      { to: '/wallet', icon: 'bi-wallet2', label: '卡密与钱包', activeOnly: true },
      { to: '/members', icon: 'bi-people', label: '会员名录' },
      { to: '/org-units', icon: 'bi-diagram-3', label: '机关' },
      { to: '/meetings', icon: 'bi-camera-video', label: '会议' },
      { to: '/notifications', icon: 'bi-bell', label: '通知' }
    ]
  },
  {
    title: '议事',
    items: [
      { to: '/votes', icon: 'bi-check2-square', label: '表决' },
      { to: '/proposals', icon: 'bi-file-earmark-text', label: '提案' },
      { to: '/elections', icon: 'bi-award', label: '选举' },
      { to: '/applications', icon: 'bi-person-check', label: '入会审批' }
    ]
  },
  {
    title: '制度与文书',
    items: [
      { to: '/legal', icon: 'bi-journal-bookmark', label: '制度库' },
      { to: '/documents', icon: 'bi-file-earmark-lock', label: '文书与印章' },
      { to: '/book-numbers', icon: 'bi-upc-scan', label: '书籍号' },
      { to: '/certifications', icon: 'bi-patch-check', label: '认证' }
    ]
  },
  {
    title: '事务',
    items: [
      { to: '/matters', icon: 'bi-inboxes', label: '事项中心' },
      { to: '/tickets', icon: 'bi-life-preserver', label: '工单' },
      { to: '/tasks', icon: 'bi-shield-shaded', label: '护航任务' },
      { to: '/exams', icon: 'bi-pencil-square', label: '考试' },
      { to: '/qualifications', icon: 'bi-person-badge', label: '接单资质' },
      { to: '/funding', icon: 'bi-cash-coin', label: '资金' },
      { to: '/judicial', icon: 'bi-bank', label: '司法' }
    ]
  },
  {
    title: '系统',
    items: [
      { to: '/audit', icon: 'bi-clipboard-data', label: '审计日志', oversightOnly: true },
      { to: '/matter-types', icon: 'bi-ui-checks-grid', label: '事项类型', adminOnly: true },
      { to: '/settings', icon: 'bi-sliders', label: '系统设置', adminOnly: true }
    ]
  }
]

const user = computed(() => session.user)
// 审计日志对审计员/常委会委员开放；其余系统项仍只对管理员开放。
const visibleGroups = computed(() => {
  // 会话限制与路由守卫同步，避免导航到不允许访问的页面后又被送回原地。
  if (user.value?.forcePasswordChange) return []
  const pending = user.value?.status === 'Pending'
  const admin = !!(user.value?.isAdmin || user.value?.isFounder)
  const oversight = admin || !!user.value?.isOversight
  return groups
    .map((group) => ({
      ...group,
      items: group.items.filter((item) =>
        (!pending || item.to === '/applications') &&
        (!item.activeOnly || user.value?.status === 'Active') &&
        (!item.adminOnly || admin) && (!item.oversightOnly || oversight))
    }))
    .filter((group) => group.items.length > 0)
})
const unread = computed(() => user.value?.unread || 0)
const initial = computed(() => (user.value?.displayName || '会').slice(0, 1))

watch(() => route.fullPath, () => { ui.navOpen = false })

function expireSession() {
  if (!session.authenticated || route.meta.public) return
  session.authenticated = false
  session.user = null
  notifyError('登录已过期，请重新登录。')
  router.replace({ name: 'login', query: { redirect: route.fullPath } })
}
onMounted(() => window.addEventListener('shuheng:session-expired', expireSession))
onUnmounted(() => window.removeEventListener('shuheng:session-expired', expireSession))

async function signOut() {
  try {
    await logout()
  } catch (e) {
    // 请求失败也已清除本地会话；不要继续展示钱包卡密等上个账号的内容。
    if (e.status !== 401) notifyError('未能确认服务器已退出，请勿将当前浏览器交给他人。')
  }
  await router.replace({ name: 'login' })
}
</script>

<template>
  <div v-if="route.meta.public" class="public-shell">
    <RouterView />
  </div>

  <div v-else class="app-shell">
    <aside class="sidebar" :class="{ open: ui.navOpen }">
      <div class="brand">
        <div class="emblem">枢</div>
        <div>
          <div class="brand-title">枢衡</div>
          <div class="brand-sub">组织治理与协同平台</div>
        </div>
      </div>

      <nav class="nav-groups">
        <div v-for="group in visibleGroups" :key="group.title" class="nav-group">
          <div class="nav-group-title">{{ group.title }}</div>
          <RouterLink
            v-for="item in group.items"
            :key="item.to"
            :to="item.to"
            class="nav-link-item"
            active-class="active"
            :class="{ 'router-link-active': item.to === '/' && route.path === '/' }"
          >
            <i :class="['bi', item.icon]"></i>
            <span>{{ item.label }}</span>
            <span v-if="item.to === '/notifications' && unread" class="badge-dot">{{ unread }}</span>
          </RouterLink>
        </div>
      </nav>

      <div class="sidebar-foot">
        <span class="text-muted small">事项可配 · 流程可审 · 决定留痕</span>
      </div>
    </aside>

    <div class="main-area">
      <header class="topbar">
        <button v-if="visibleGroups.length" class="btn btn-sm btn-outline-secondary d-lg-none" aria-label="切换导航" :aria-expanded="ui.navOpen" @click="ui.navOpen = !ui.navOpen">
          <i class="bi bi-list"></i>
        </button>
        <div class="page-title">{{ route.meta.title || '枢衡' }}</div>
        <div class="topbar-right">
          <RouterLink v-if="!user?.forcePasswordChange && user?.status !== 'Pending'" to="/notifications" class="icon-btn" title="通知">
            <i class="bi bi-bell"></i>
            <span v-if="unread" class="badge-dot floating">{{ unread }}</span>
          </RouterLink>
          <div class="dropdown">
            <button class="user-chip" data-bs-toggle="dropdown" aria-expanded="false">
              <span class="avatar">{{ initial }}</span>
              <span class="d-none d-sm-inline">{{ user?.displayName }}</span>
              <i class="bi bi-chevron-down small"></i>
            </button>
            <ul class="dropdown-menu dropdown-menu-end shadow-sm">
              <li class="dropdown-header">
                {{ user?.handle }} · {{ user?.orgUnit || user?.categoryLabel || '普通会员' }}
              </li>
              <li><RouterLink class="dropdown-item" to="/profile"><i class="bi bi-person me-2"></i>我的账户</RouterLink></li>
              <li><hr class="dropdown-divider" /></li>
              <li><button class="dropdown-item text-danger" @click="signOut"><i class="bi bi-box-arrow-right me-2"></i>退出登录</button></li>
            </ul>
          </div>
        </div>
      </header>

      <main class="content">
        <div v-if="user?.forcePasswordChange" class="alert alert-warning d-flex justify-content-between align-items-center">
          <span><i class="bi bi-shield-exclamation me-2"></i>当前仍为初始口令，请立即修改。</span>
          <RouterLink to="/profile" class="btn btn-sm btn-warning">前往修改</RouterLink>
        </div>
        <RouterView />
      </main>
    </div>
  </div>

  <ToastHost />
</template>
