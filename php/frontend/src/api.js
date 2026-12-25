// ─────────────────────────────────────────────────────────────
// 文件：api.js
// 说明：前端统一请求层。自动补 /api 前缀、序列化查询参数、携带 Cookie 和 X-CSRF 头；把 ProblemDetails 转成可读中文错误并抛 ApiError，401 交给路由处理。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
// 统一请求封装：带 Cookie、自动 CSRF、401 交由调用方处理。
function readCookie(name) {
  const hit = document.cookie.split('; ').find((row) => row.startsWith(name + '='))
  return hit ? decodeURIComponent(hit.split('=').slice(1).join('=')) : ''
}

export class ApiError extends Error {
  constructor(message, status, payload) {
    super(message)
    this.status = status
    this.payload = payload
  }
}

// 本地校验或不经过请求的错误也走同一个浮层，避免弹窗内的失败没有出口。
export function notifyError(message) {
  if (typeof window !== 'undefined') {
    window.dispatchEvent(new CustomEvent('shuheng:api-error', { detail: { message } }))
  }
}

export async function request(path, { method = 'GET', body, query, headers = {}, noToast = false } = {}) {
  let url = path.startsWith('/api') ? path : '/api' + path
  if (query) {
    const params = new URLSearchParams()
    Object.entries(query).forEach(([key, value]) => {
      if (value !== undefined && value !== null && value !== '') params.append(key, value)
    })
    if ([...params].length) url += (url.includes('?') ? '&' : '?') + params.toString()
  }

  const init = { method, credentials: 'include', headers: { ...headers } }
  if (body instanceof FormData) {
    init.body = body
  } else if (body !== undefined) {
    init.headers['Content-Type'] = 'application/json'
    init.body = JSON.stringify(body)
  }

  if (method !== 'GET' && method !== 'HEAD') {
    init.headers['X-CSRF'] = readCookie('shuheng_csrf')
  }

  // 网络中断、反向代理误返首页、损坏的 JSON 都不能当作写入成功，也不自动重发。
  function fail(message, status = 0, payload = null) {
    if (!noToast && status !== 401) notifyError(message)
    throw new ApiError(message, status, payload)
  }
  let response
  try {
    response = await fetch(url, init)
  } catch {
    fail(method === 'GET' || method === 'HEAD'
      ? '无法连接服务器，请检查网络后重试。'
      : '网络中断，操作结果未知，请先刷新并核对记录。')
  }
  if (response.ok && (response.status === 204 || response.status === 205 || method === 'HEAD')) return null
  const type = (response.headers.get('content-type') || '').toLowerCase()
  let payload = null
  if (type.includes('json')) {
    try { payload = await response.json() } catch {
      if (response.ok) fail('服务器返回的数据不完整，请刷新核对结果。', response.status)
    }
  } else if (response.ok) {
    fail('接口未返回 JSON，请检查服务配置并核对操作结果。', response.status)
  } else if (type.startsWith('text/plain') && response.status < 500) {
    // ASP.NET 的 BadRequest(string) 会返回纯文本，不能只显示 HTTP 状态码。
    payload = await response.text().catch(() => '')
  }

  if (!response.ok) {
    const message =
      (typeof payload === 'string' && payload.trim()) ||
      payload?.detail ||
      payload?.message ||
      (payload?.errors ? Object.values(payload.errors).flat().join('；') : '') ||
      payload?.title ||
      (response.status === 401 ? '请重新登录。' : `请求失败（${response.status}）`)
    // 业务请求中途过期不能只隐藏提示；登录凭据错误则交给登录页本地处理。
    if (response.status === 401 && !url.startsWith('/api/auth/') && typeof window !== 'undefined') {
      window.dispatchEvent(new CustomEvent('shuheng:session-expired'))
    }
    fail(message, response.status, payload)
  }

  return payload
}

export const api = {
  get: (path, query, options = {}) => request(path, { ...options, query }),
  post: (path, body, options = {}) => request(path, { ...options, method: 'POST', body }),
  put: (path, body, options = {}) => request(path, { ...options, method: 'PUT', body }),
  del: (path, options = {}) => request(path, { ...options, method: 'DELETE' }),
  upload: (path, formData) => request(path, { method: 'POST', body: formData })
}

export function formatDate(value, withTime = true) {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  const pad = (n) => String(n).padStart(2, '0')
  const day = `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
  return withTime ? `${day} ${pad(date.getHours())}:${pad(date.getMinutes())}` : day
}

export function money(value) {
  return Number(value || 0).toLocaleString('zh-CN', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
}

