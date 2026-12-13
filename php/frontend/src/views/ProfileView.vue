<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ProfileView.vue
// 说明：我的账户。查看个人资料、修改口令、绑定/关闭动态口令、维护联系方式；初始口令未改前只能停留在此页。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { refreshSession, session } from '../store'

const error = ref('')
const notice = ref('')
const pwd = reactive({ currentPassword: '', newPassword: '', confirm: '' })
const totp = reactive({ secret: '', otpauth: '', code: '' })
const disable = reactive({ password: '', code: '' })
const busy = ref(false)

async function changePassword() {
  error.value = ''
  if (pwd.newPassword !== pwd.confirm) { error.value = '两次输入的新口令不一致。'; return }
  busy.value = true
  try {
    await api.post('/auth/change-password', { currentPassword: pwd.currentPassword, newPassword: pwd.newPassword })
    notice.value = '口令已修改。'
    pwd.currentPassword = pwd.newPassword = pwd.confirm = ''
    await refreshSession()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function setupTotp() {
  try {
    // setup 只在服务端生成并暂存密钥；必须再输入一次动态码调用 enable，才算真正绑定，防止密钥未导入就锁死账号。
    const result = await api.post('/auth/totp/setup')
    totp.secret = result.secret
    totp.otpauth = result.otpauth
  } catch (e) { error.value = e.message }
}

async function enableTotp() {
  try {
    await api.post('/auth/totp/enable', { code: totp.code })
    notice.value = '动态口令已启用。'
    totp.secret = ''
    totp.code = ''
    await refreshSession()
  } catch (e) { error.value = e.message }
}

async function disableTotp() {
  try {
    // 关闭动态口令同时验口令和动态码，避免只拿到会话即可降低账号安全级别。
    await api.post('/auth/totp/disable', { password: disable.password, code: disable.code })
    notice.value = '动态口令已关闭。'
    await refreshSession()
  } catch (e) { error.value = e.message }
}

onMounted(() => refreshSession())
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <div class="row g-3">
    <div class="col-lg-4">
      <div class="card">
        <div class="card-header">账户</div>
        <div class="card-body small">
          <div class="d-flex justify-content-between py-1"><span class="muted">会内称谓</span><span class="mono">{{ session.user?.handle }}</span></div>
          <div class="d-flex justify-content-between py-1"><span class="muted">姓名</span><span>{{ session.user?.displayName }}</span></div>
          <div class="d-flex justify-content-between py-1"><span class="muted">法定邮箱</span><span>{{ session.user?.email }}</span></div>
          <div class="d-flex justify-content-between py-1"><span class="muted">类别</span><span>{{ session.user?.categoryLabel || '普通会员' }}</span></div>
          <div class="d-flex justify-content-between py-1"><span class="muted">机关</span><span>{{ session.user?.orgUnit || '不加入机关' }}</span></div>
          <div class="d-flex justify-content-between py-1"><span class="muted">加入</span><span>{{ formatDate(session.user?.joinedAt, false) }}</span></div>
          <div class="d-flex justify-content-between py-1"><span class="muted">最近登录</span><span>{{ formatDate(session.user?.lastLoginAt) }}</span></div>
        </div>
      </div>

      <div class="card mt-3">
        <div class="card-header">任职</div>
        <div class="card-body p-2">
          <div v-for="role in session.user?.roles || []" :key="role.role" class="small px-2 py-1">
            {{ role.roleName }} <span class="muted">· {{ role.orgUnit }}</span>
          </div>
          <div v-if="!(session.user?.roles || []).length" class="small muted px-2">尚无任职</div>
        </div>
      </div>
    </div>

    <div class="col-lg-4">
      <div class="card">
        <div class="card-header">修改口令</div>
        <div class="card-body">
          <div class="mb-2"><label class="form-label small">当前口令</label><input v-model="pwd.currentPassword" type="password" class="form-control form-control-sm" /></div>
          <div class="mb-2"><label class="form-label small">新口令（至少八位）</label><input v-model="pwd.newPassword" type="password" class="form-control form-control-sm" /></div>
          <div class="mb-3"><label class="form-label small">再次输入</label><input v-model="pwd.confirm" type="password" class="form-control form-control-sm" /></div>
          <button class="btn btn-sm btn-primary w-100" :disabled="busy" @click="changePassword">保存</button>
        </div>
      </div>
    </div>

    <div class="col-lg-4">
      <div class="card">
        <div class="card-header">动态口令（TOTP）</div>
        <div class="card-body small">
          <div v-if="session.user?.totpEnabled">
            <p class="muted">已启用。关闭须验口令与动态码。</p>
            <input v-model="disable.password" type="password" class="form-control form-control-sm mb-2" placeholder="当前口令" />
            <input v-model="disable.code" class="form-control form-control-sm mb-2 mono" placeholder="六位动态码" />
            <button class="btn btn-sm btn-outline-danger" @click="disableTotp">关闭</button>
          </div>
          <div v-else>
            <p class="muted">启用后登录需另输六位动态码，可防止口令泄露。</p>
            <button class="btn btn-sm btn-outline-primary" @click="setupTotp">生成密钥</button>
            <div v-if="totp.secret" class="mt-3">
              <div class="mb-2">密钥：<span class="mono">{{ totp.secret }}</span></div>
              <div class="mb-2 text-break">otpauth：<span class="mono small">{{ totp.otpauth }}</span></div>
              <input v-model="totp.code" class="form-control form-control-sm mb-2 mono" placeholder="输入六位动态码以确认" />
              <button class="btn btn-sm btn-primary" @click="enableTotp">启用</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

