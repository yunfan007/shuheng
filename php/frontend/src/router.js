// ─────────────────────────────────────────────────────────────
// 文件：router.js
// 说明：前端路由与前置守卫。集中声明页面路径和标题；未登录跳登录，待审批会员只进申请页，初始口令未改只进个人页，避免刷新后绕过限制。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { createRouter, createWebHistory } from 'vue-router'
import { refreshSession, session } from './store'

const routes = [
  { path: '/charter', name: 'charter', component: () => import('./views/CharterView.vue'), meta: { title: '纲要与履办' } },
  { path: '/wallet', name: 'wallet', component: () => import('./views/WalletView.vue'), meta: { title: '卡密与钱包' } },
  { path: '/login', name: 'login', component: () => import('./views/LoginView.vue'), meta: { public: true, title: '登录' } },
  { path: '/register', name: 'register', component: () => import('./views/RegisterView.vue'), meta: { public: true, title: '入会申请' } },
  { path: '/', name: 'dashboard', component: () => import('./views/DashboardView.vue'), meta: { title: '总览' } },
  { path: '/members', name: 'members', component: () => import('./views/MembersView.vue'), meta: { title: '会员名录' } },
  { path: '/org-units', name: 'org-units', component: () => import('./views/OrgUnitsView.vue'), meta: { title: '机关' } },
  { path: '/legal', name: 'legal', component: () => import('./views/LegalView.vue'), meta: { title: '制度库' } },
  { path: '/legal/:id', name: 'legal-detail', component: () => import('./views/LegalDetailView.vue'), meta: { title: '制度详情' } },
  { path: '/votes', name: 'votes', component: () => import('./views/VotesView.vue'), meta: { title: '表决' } },
  { path: '/votes/:id', name: 'vote-detail', component: () => import('./views/VoteDetailView.vue'), meta: { title: '表决详情' } },
  { path: '/proposals', name: 'proposals', component: () => import('./views/ProposalsView.vue'), meta: { title: '提案' } },
  { path: '/elections', name: 'elections', component: () => import('./views/ElectionsView.vue'), meta: { title: '选举' } },
  { path: '/applications', name: 'applications', component: () => import('./views/ApplicationsView.vue'), meta: { title: '入会审批' } },
  { path: '/matters', name: 'matters', component: () => import('./views/MattersView.vue'), meta: { title: '事项中心' } },
  { path: '/matters/:id', name: 'matter-detail', component: () => import('./views/MatterDetailView.vue'), meta: { title: '事项详情' } },
  { path: '/matter-types', name: 'matter-types', component: () => import('./views/MatterTypesView.vue'), meta: { title: '事项类型' } },
  { path: '/tickets', name: 'tickets', component: () => import('./views/TicketsView.vue'), meta: { title: '工单' } },
  { path: '/tickets/:id', name: 'ticket-detail', component: () => import('./views/TicketDetailView.vue'), meta: { title: '工单详情' } },
  { path: '/documents', name: 'documents', component: () => import('./views/DocumentsView.vue'), meta: { title: '文书与印章' } },
  { path: '/meetings', name: 'meetings', component: () => import('./views/MeetingsView.vue'), meta: { title: '会议' } },
  { path: '/meetings/:id', name: 'meeting-room', component: () => import('./views/MeetingRoomView.vue'), meta: { title: '会议室' } },
  { path: '/notifications', name: 'notifications', component: () => import('./views/NotificationsView.vue'), meta: { title: '通知' } },
  { path: '/keys', name: 'keys', component: () => import('./views/KeysView.vue'), meta: { title: 'GPG 密钥' } },
  { path: '/certifications', name: 'certifications', component: () => import('./views/CertificationsView.vue'), meta: { title: '认证' } },
  { path: '/exams', name: 'exams', component: () => import('./views/ExamsView.vue'), meta: { title: '考试' } },
  { path: '/exams/room/:id', name: 'exam-room', component: () => import('./views/ExamRoomView.vue'), meta: { title: '考场' } },
  { path: '/book-numbers', name: 'book-numbers', component: () => import('./views/BookNumbersView.vue'), meta: { title: '书籍号' } },
  { path: '/qualifications', name: 'qualifications', component: () => import('./views/QualificationsView.vue'), meta: { title: '接单资质' } },
  { path: '/tasks', name: 'tasks', component: () => import('./views/TasksView.vue'), meta: { title: '护航任务' } },
  { path: '/tasks/:id', name: 'task-detail', component: () => import('./views/TaskDetailView.vue'), meta: { title: '任务详情' } },
  { path: '/funding', name: 'funding', component: () => import('./views/FundingView.vue'), meta: { title: '资金' } },
  { path: '/judicial', name: 'judicial', component: () => import('./views/DisciplineView.vue'), meta: { title: '司法' } },
  { path: '/discipline', redirect: '/judicial' },
  { path: '/audit', name: 'audit', component: () => import('./views/AuditView.vue'), meta: { title: '日志' } },
  { path: '/settings', name: 'settings', component: () => import('./views/SettingsView.vue'), meta: { title: '设置' } },
  { path: '/profile', name: 'profile', component: () => import('./views/ProfileView.vue'), meta: { title: '我的账户' } },
  { path: '/:pathMatch(.*)*', name: 'not-found', component: () => import('./views/NotFoundView.vue'), meta: { title: '未找到' } }
]

const router = createRouter({
  history: createWebHistory(),
  routes,
  scrollBehavior: () => ({ top: 0 })
})

router.beforeEach(async (to) => {
  // 首次进入先恢复会话；已登录用户访问登录/注册页时按状态送回业务页。
  if (!session.loaded) await refreshSession()
  if (!to.meta.public && !session.authenticated) {
    return { name: 'login', query: { redirect: to.fullPath } }
  }
  if (to.meta.public && session.authenticated && (to.name === 'login' || to.name === 'register')) {
    return { name: session.user?.status === 'Pending' ? 'applications' : 'dashboard' }
  }
  // 待审批会员只能看自己的申请与账户，避免提前读取会内资料。
  if (session.authenticated && session.user?.status === 'Pending' &&
      to.name !== 'applications' && to.name !== 'profile') {
    return { name: 'applications' }
  }
  // 初始口令未改时强制停留账户页；后端 ForcePasswordFilter 是同一规则的第二道闸。
  if (session.authenticated && session.user?.forcePasswordChange &&
      to.name !== 'profile' && to.name !== 'login') {
    return { name: 'profile' }
  }
  document.title = to.meta.title ? `${to.meta.title} · 枢衡` : '枢衡'
  return true
})

export default router
