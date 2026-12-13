<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：LoginView.vue
// 说明：登录页。账号口令登录，可选动态口令；失败按账号和 IP 限流，登录后按待审批、强制改密等状态跳转。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { reactive, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { login } from '../store'

const router = useRouter()
const route = useRoute()
const form = reactive({ handle: '', password: '', totp: '' })
const error = ref('')
const busy = ref(false)

async function submit() {
  error.value = ''
  busy.value = true
  try {
    const user = await login(form.handle.trim(), form.password, form.totp || undefined)
    router.replace(user?.status === 'Pending' ? '/applications' : (route.query.redirect || '/'))
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="auth-page">
    <section class="auth-visual">
      <div>
        <div class="d-flex align-items-center gap-3 mb-4">
          <div class="emblem">枢</div>
          <div>
            <div class="brand-title fs-5">枢衡</div>
            <div class="brand-sub">组织治理与协同平台</div>
          </div>
        </div>
        <h2 class="mb-3" style="letter-spacing: .12em">以序立事 · 以衡致远</h2>
        <p class="motto">
          以事项为轴，连接组织、议事、文书、资金、认证与档案。
          发起、审批、表决、出证、归档全程留痕；表单、流程、时限与编号皆可配置。
        </p>
      </div>
      <div class="creed">
        组织有序 · 议事有据 · 办理有痕 · 追溯有源
      </div>
    </section>

    <section class="auth-card-wrap">
      <div class="auth-card">
        <h1 class="mb-1">登录枢衡</h1>
        <p class="muted small mb-4">以账号或邮箱登录。</p>

        <form @submit.prevent="submit">
          <div class="mb-3">
            <label class="form-label small">账号 / 邮箱</label>
            <input v-model="form.handle" class="form-control" autocomplete="username" required />
          </div>
          <div class="mb-3">
            <label class="form-label small">口令</label>
            <input v-model="form.password" type="password" class="form-control" autocomplete="current-password" required />
          </div>
          <div class="mb-3">
            <label class="form-label small">动态口令（如已启用）</label>
            <input v-model="form.totp" class="form-control mono" inputmode="numeric" maxlength="6" placeholder="六位数字" />
          </div>

          <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

          <button class="btn btn-primary w-100" :disabled="busy">
            <span v-if="busy" class="spinner-border spinner-border-sm me-2"></span>登录
          </button>
        </form>

        <hr class="my-4" />
        <div class="d-flex justify-content-between small">
          <RouterLink to="/register">申请入会</RouterLink>
          <span class="muted">忘记口令请联系管理员</span>
        </div>
      </div>
    </section>
  </div>
</template>

