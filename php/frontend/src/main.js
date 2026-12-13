// ─────────────────────────────────────────────────────────────
// 文件：main.js
// 说明：前端入口。创建 Vue 应用、注册路由、挂载全局样式和 ToastHost；不承载业务逻辑。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { createApp } from 'vue'
import 'bootstrap/dist/css/bootstrap.min.css'
import 'bootstrap-icons/font/bootstrap-icons.css'
import './styles.css'
import App from './App.vue'
import router from './router'

createApp(App).use(router).mount('#app')

