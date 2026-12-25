<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：SettingsView.vue
// 说明：系统设置页。仅管理员可见，维护站点名称、注册开关、表决期限等键值；数字项有范围校验，修改写入审计日志。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, ref } from 'vue'
import { api } from '../api'

const items = ref([])
const error = ref('')
const notice = ref('')
const editing = ref(null)
const value = ref('')

async function load() {
  try { items.value = await api.get('/settings') } catch (e) { error.value = e.message }
}

function edit(item) {
  editing.value = item.key
  value.value = item.value
}

async function save(item) {
  try {
    // 键名可能包含点号，必须整段编码；值的数字范围与枚举合法性由后端按设置定义校验。
    await api.put(`/settings/${encodeURIComponent(item.key)}`, { value: value.value })
    notice.value = `已更新 ${item.key}`
    editing.value = null
    await load()
  } catch (e) { error.value = e.message }
}

onMounted(load)
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <div class="card">
    <div class="card-header"><i class="bi bi-sliders"></i>系统设置</div>
    <table class="table align-middle mb-0">
      <thead><tr><th style="width: 260px">键</th><th>值</th><th class="text-end" style="width: 140px"></th></tr></thead>
      <tbody>
        <tr v-for="item in items" :key="item.key">
          <td class="mono small">{{ item.key }}</td>
          <td>
            <input v-if="editing === item.key" v-model="value" class="form-control form-control-sm" />
            <span v-else class="small">{{ item.value }}</span>
          </td>
          <td class="text-end">
            <button v-if="editing === item.key" class="btn btn-sm btn-primary" @click="save(item)">保存</button>
            <button v-else class="btn btn-sm btn-link" @click="edit(item)">修改</button>
          </td>
        </tr>
        <tr v-if="!items.length"><td colspan="3" class="empty">暂无可配置项</td></tr>
      </tbody>
    </table>
  </div>

  <div class="alert alert-light border small mt-3">
    常见键：<span class="mono">registration.enabled</span>（是否开放入会申请，true/false）、
    <span class="mono">vote.default_hours</span>（一般表决时长）、
    <span class="mono">vote.removal_hours</span>（除名表决时长）、
    <span class="mono">ticket.timeout_days</span>（工单期限）、
    <span class="mono">log.retention_months</span>（日志留存月数）、
    <span class="mono">book.sla_workdays</span>（书籍号编定时限）、
    <span class="mono">exam.retake_gap_days</span>（补考间隔日数）。
  </div>
</template>

