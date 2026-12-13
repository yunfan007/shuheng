<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：AppModal.vue
// 说明：通用 Bootstrap 弹窗。通过 v-model 控制显隐，props 提供标题、尺寸、确认文案和忙碌态；有 onConfirm 监听时才渲染确认按钮，避免只读弹窗出现无效按钮。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, getCurrentInstance } from 'vue'
const props = defineProps({
  modelValue: Boolean,
  title: String,
  size: { type: String, default: '' },
  confirmText: { type: String, default: '确认' },
  busy: Boolean
})
const emit = defineEmits(['update:modelValue', 'confirm'])
const instance = getCurrentInstance()
// 只读弹窗没有确认动作时，不再显示一个点了没反应的“确认”按钮。
const hasConfirm = computed(() => Boolean(instance?.vnode.props?.onConfirm))
function close() { emit('update:modelValue', false) }
</script>

<template>
  <div v-if="modelValue" class="modal fade show d-block" tabindex="-1" style="background: rgba(10, 18, 32, .45)">
    <div class="modal-dialog modal-dialog-centered" :class="size">
      <div class="modal-content">
        <div class="modal-header">
          <h5 class="modal-title">{{ title }}</h5>
          <button type="button" class="btn-close" @click="close"></button>
        </div>
        <div class="modal-body"><slot /></div>
        <div class="modal-footer">
          <slot name="footer">
            <button class="btn btn-outline-secondary btn-sm" @click="close">{{ hasConfirm ? '取消' : '关闭' }}</button>
            <button v-if="hasConfirm" class="btn btn-primary btn-sm" :disabled="busy" @click="emit('confirm')">
              <span v-if="busy" class="spinner-border spinner-border-sm me-1"></span>{{ confirmText }}
            </button>
          </slot>
        </div>
      </div>
    </div>
  </div>
</template>

