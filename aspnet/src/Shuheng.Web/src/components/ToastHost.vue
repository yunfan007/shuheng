<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ToastHost.vue
// 说明：全局错误浮层。监听 window 上的 shuheng:api-error 事件，把 API 失败和本地校验错误统一显示五秒；不负责成功提示，避免噪音。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, onUnmounted, ref } from 'vue'

const items = ref([])
let seq = 0

function push(event) {
  const message = event.detail?.message
  if (!message) return
  const id = ++seq
  items.value.push({ id, message })
  setTimeout(() => dismiss(id), 5000)
}

function dismiss(id) {
  items.value = items.value.filter((item) => item.id !== id)
}

onMounted(() => window.addEventListener('shuheng:api-error', push))
onUnmounted(() => window.removeEventListener('shuheng:api-error', push))
</script>

<template>
  <div class="sh-toasts" aria-live="polite">
    <div v-for="item in items" :key="item.id" class="toast show align-items-center border-0 shadow">
      <div class="d-flex">
        <div class="toast-body small">
          <i class="bi bi-exclamation-triangle-fill text-danger me-2"></i>{{ item.message }}
        </div>
        <button type="button" class="btn-close me-2 m-auto" aria-label="关闭" @click="dismiss(item.id)"></button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.sh-toasts {
  position: fixed;
  top: 70px;
  right: 18px;
  z-index: 1090;
  display: flex;
  flex-direction: column;
  gap: 8px;
  max-width: min(420px, calc(100vw - 36px));
}
</style>


