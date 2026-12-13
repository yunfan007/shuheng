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

  const response = await fetch(url, init)
  const isJson = (response.headers.get('content-type') || '').includes('json')
  const payload = isJson ? await response.json().catch(() => null) : null

  if (!response.ok) {
    const message =
      payload?.detail ||
      payload?.message ||
      (payload?.errors ? Object.values(payload.errors).flat().join('；') : '') ||
      payload?.title ||
      `请求失败（${response.status}）`
    // 401 由路由/登录页处理，避免未登录时刷屏；其余错误统一浮出，防止弹窗内失败无反馈。
    if (!noToast && response.status !== 401 && typeof window !== 'undefined') {
      window.dispatchEvent(new CustomEvent('shuheng:api-error', { detail: { message, status: response.status } }))
    }
    throw new ApiError(message, response.status, payload)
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


