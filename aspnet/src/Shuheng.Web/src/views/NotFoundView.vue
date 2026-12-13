<!--
─────────────────────────────────────────────────────────────
文件：NotFoundView.vue
说明：404 页。路由未匹配时展示返回总览入口，不请求业务接口。
维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
─────────────────────────────────────────────────────────────
-->
<template>
  <div class="text-center py-5">
    <div class="display-1 text-secondary">404</div>
    <p class="muted">未找到该页面。可能已被撤销，或链接有误。</p>
    <RouterLink to="/" class="btn btn-primary btn-sm">返回总览</RouterLink>
  </div>
</template>

