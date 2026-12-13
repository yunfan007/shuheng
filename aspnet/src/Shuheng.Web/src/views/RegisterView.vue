<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：RegisterView.vue
// 说明：入会申请页。填写账号、姓名、联系方式、意向机关和入会陈述；普通会员/护航人员不选机关，机构成员选择目标机关后进入多级审批。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, reactive, ref } from 'vue'
import { api } from '../api'

const orgUnits = ref([])
const categories = [
  { value: 0, label: '普通会员（委托人）', hint: '不加入机关，保留完整会员权利。' },
  { value: 1, label: '护航人员（打手）', hint: '不加入机关，凭护航类证件接单。' },
  { value: 2, label: '机构成员', hint: '在机关或工作团任职，须选择拟任职机关。' }
]
const form = reactive({
  handle: '', email: '', password: '', displayName: '', nickname: '',
  category: 0, targetOrgUnitId: null, motto: '', contact: '', referrer: '', source: '',
  hasBeenExpelled: false, expelledDetail: ''
})
const error = ref('')
const done = ref(false)
const busy = ref(false)

onMounted(async () => {
  try {
    orgUnits.value = await api.get('/org-units/public')
  } catch (e) {
    error.value = e.message
  }
})

async function submit() {
  error.value = ''
  busy.value = true
  try {
    // 只有机构成员才带意向机关；普通会员和护航人员即使表单里残留了旧选择，也不能被写成机关归属。
    await api.post('/auth/register', {
      ...form,
      category: Number(form.category),
      targetOrgUnitId: Number(form.category) === 2 && form.targetOrgUnitId ? Number(form.targetOrgUnitId) : null
    })
    done.value = true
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
          <div class="emblem">D</div>
          <div>
            <div class="brand-title fs-5">入会申请</div>
            <div class="brand-sub">依纲要「会员与会籍」章</div>
          </div>
        </div>
        <p class="motto">
          会籍由中央工作委员会依纲要第六章办理，不再按机关逐级审批。
          普通会员与护航人员不加入机关；只有机构成员须选择拟任职机关。
          全体会员大会由全体会员组成，非常设，以线上全员投票行使职权。
        </p>
      </div>
      <div class="creed">志同者聚 · 法度共守</div>
    </section>

    <section class="auth-card-wrap">
      <div class="auth-card" style="max-width: 520px">
        <div v-if="done">
          <h1 class="mb-3">申请已提交</h1>
          <p class="muted">请等待中央工作委员会审批。审批结果将在此账户的通知中告知。</p>
          <RouterLink to="/login" class="btn btn-primary w-100">返回登录</RouterLink>
        </div>

        <form v-else @submit.prevent="submit">
          <h1 class="mb-3">填写入会申请</h1>
          <div class="row g-3">
            <div class="col-md-6">
              <label class="form-label small">会内称谓 *</label>
              <input v-model="form.handle" class="form-control" required />
            </div>
            <div class="col-md-6">
              <label class="form-label small">昵称</label>
              <input v-model="form.nickname" class="form-control" />
            </div>
            <div class="col-md-6">
              <label class="form-label small">姓名 / 显示名</label>
              <input v-model="form.displayName" class="form-control" />
            </div>
            <div class="col-md-6">
              <label class="form-label small">法定邮箱 *</label>
              <input v-model="form.email" type="email" class="form-control" required />
            </div>
            <div class="col-md-6">
              <label class="form-label small">口令 *（至少八位）</label>
              <input v-model="form.password" type="password" class="form-control" minlength="8" required />
            </div>
            <div class="col-12">
              <label class="form-label small">会员类别 *</label>
              <select v-model.number="form.category" class="form-select" required>
                <option v-for="item in categories" :key="item.value" :value="item.value">{{ item.label }}</option>
              </select>
              <div class="form-text">{{ categories.find(c => c.value === form.category)?.hint }}</div>
            </div>
            <div v-if="form.category === 2" class="col-md-6">
              <label class="form-label small">拟任职机关 *</label>
              <select v-model="form.targetOrgUnitId" class="form-select" required>
                <option :value="null" disabled>请选择机关或工作团</option>
                <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">
                  {{ '　'.repeat(unit.level - 1) }}{{ unit.name }}
                </option>
              </select>
              <div class="form-text">全体会员大会非常设，不作为任职机关。</div>
            </div>
            <div class="col-12">
              <label class="form-label small">入会意向</label>
              <textarea v-model="form.motto" class="form-control" rows="2"></textarea>
            </div>
            <div class="col-md-6">
              <label class="form-label small">会内联络方式</label>
              <input v-model="form.contact" class="form-control" />
            </div>
            <div class="col-md-6">
              <label class="form-label small">介绍人</label>
              <input v-model="form.referrer" class="form-control" />
            </div>
            <div class="col-md-6">
              <label class="form-label small">了解渠道</label>
              <input v-model="form.source" class="form-control" />
            </div>
            <div class="col-md-6 d-flex align-items-end">
              <div class="form-check">
                <input v-model="form.hasBeenExpelled" class="form-check-input" type="checkbox" id="expelled" />
                <label class="form-check-label small" for="expelled">曾被本会开除</label>
              </div>
            </div>
            <div v-if="form.hasBeenExpelled" class="col-12">
              <label class="form-label small">说明</label>
              <textarea v-model="form.expelledDetail" class="form-control" rows="2"></textarea>
            </div>
          </div>

          <div v-if="error" class="alert alert-danger py-2 small mt-3">{{ error }}</div>

          <button class="btn btn-primary w-100 mt-4" :disabled="busy">提交申请</button>
          <div class="text-center small mt-3"><RouterLink to="/login">已有账户，返回登录</RouterLink></div>
        </form>
      </div>
    </section>
  </div>
</template>

