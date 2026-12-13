<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：Pagination.vue
// 说明：分页条组件。接收 page/pageSize/total，计算当前页附近最多五个页码；翻页只向父组件 emit change，不在组件内发请求或改数据。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
const props = defineProps({
  page: { type: Number, default: 1 },
  pageSize: { type: Number, default: 20 },
  total: { type: Number, default: 0 }
})
const emit = defineEmits(['change'])
function pages() {
  const count = Math.ceil(props.total / props.pageSize) || 1
  const list = []
  const start = Math.max(1, props.page - 2)
  const end = Math.min(count, start + 4)
  for (let i = start; i <= end; i++) list.push(i)
  return { list, count }
}
</script>

<template>
  <div v-if="total > pageSize" class="d-flex align-items-center justify-content-between mt-3">
    <span class="small muted">共 {{ total }} 条 · 第 {{ page }} / {{ pages().count }} 页</span>
    <nav>
      <ul class="pagination pagination-sm mb-0">
        <li class="page-item" :class="{ disabled: page <= 1 }">
          <button class="page-link" @click="emit('change', page - 1)">上一页</button>
        </li>
        <li v-for="p in pages().list" :key="p" class="page-item" :class="{ active: p === page }">
          <button class="page-link" @click="emit('change', p)">{{ p }}</button>
        </li>
        <li class="page-item" :class="{ disabled: page >= pages().count }">
          <button class="page-link" @click="emit('change', page + 1)">下一页</button>
        </li>
      </ul>
    </nav>
  </div>
</template>

