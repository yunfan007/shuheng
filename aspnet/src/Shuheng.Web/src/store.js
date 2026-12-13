// ─────────────────────────────────────────────────────────────
// 文件：store.js
// 说明：全局会话状态。维护 authenticated、user、角色和可管辖机关；refreshSession 在路由守卫和登录后调用，前端显隐只作体验优化，不能替代后端鉴权。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { reactive } from 'vue'
import { api } from './api'

export const session = reactive({
  loaded: false,
  authenticated: false,
  user: null
})

// 会话恢复失败（401/网络错误）一律按未登录处理，并标记 loaded，避免路由守卫无限重试。
export async function refreshSession() {
  try {
    const me = await api.get('/auth/me')
    session.authenticated = !!me?.authenticated
    session.user = me
  } catch (error) {
    session.authenticated = false
    session.user = null
  } finally {
    session.loaded = true
  }
  return session.user
}

export async function login(handle, password, totp) {
  await api.post('/auth/login', { handle, password, totp })
  return refreshSession()
}

export async function logout() {
  try {
    await api.post('/auth/logout')
  } finally {
    // 即使登出接口失败也清空本地会话，避免界面停留在“看似已登录”的状态。
    session.authenticated = false
    session.user = null
  }
}

export function hasRole(code) {
  return (session.user?.roles || []).some((r) => r.role === code)
}

export function canManage(orgUnitId) {
  const managed = session.user?.capabilities?.managedOrgUnitIds || []
  return managed.includes(orgUnitId)
}

