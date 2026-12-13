<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：DashboardView.vue
// 说明：总览页。汇总会员、待办、表决、工单、资金、任务等入口，展示通知、系统健康和近期日志；数据只读，点击卡片进入对应业务页。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import StatusBadge from '../components/StatusBadge.vue'

const data = ref(null)
const error = ref('')

onMounted(async () => {
  try {
    data.value = await api.get('/dashboard')
  } catch (e) {
    error.value = e.message
  }
})
</script>

<template>
  <div v-if="error" class="alert alert-danger">{{ error }}</div>

  <div v-if="data">
    <div class="d-flex flex-wrap justify-content-between align-items-end mb-3">
      <div>
        <h4 class="mb-1">会务总览</h4>
        <div class="muted small">
          {{ session.user?.displayName }} · {{ session.user?.orgUnit || session.user?.categoryLabel || '普通会员' }}
          <span v-if="session.user?.isFounder" class="badge badge-soft ms-2">会长</span>
          <span v-else-if="session.user?.isAdmin" class="badge badge-soft ms-2">管理员</span>
        </div>
      </div>
      <div class="small muted">今日 {{ formatDate(new Date(), false) }}</div>
    </div>

    <div class="stat-grid mb-3">
      <div class="stat">
        <div class="label">在册会员</div>
        <div class="value">{{ data.stats.members }}</div>
        <div class="hint">普通 {{ data.stats.clients }} · 护航 {{ data.stats.escorts }} · 机构 {{ data.stats.institutional }} · 机关 {{ data.stats.orgUnits }}</div>
      </div>
      <div class="stat">
        <div class="label">进行中表决</div>
        <div class="value">{{ data.stats.activeVotes }}</div>
        <div class="hint">待您投票见右栏</div>
      </div>
      <div class="stat">
        <div class="label">未结工单</div>
        <div class="value">{{ data.stats.openTickets }}</div>
        <div class="hint">逾期 {{ data.health.overdueTickets }}</div>
      </div>
      <div class="stat">
        <div class="label">现行文书</div>
        <div class="value">{{ data.stats.documents }}</div>
        <div class="hint">待审申请 {{ data.stats.pendingApplications }}</div>
      </div>
      <div class="stat">
        <div class="label">待接任务</div>
        <div class="value">{{ data.stats.openTasks }}</div>
        <div class="hint">资金待办 {{ data.stats.fundingPending }}</div>
      </div>
      <div class="stat">
        <div class="label">考试场次</div>
        <div class="value">{{ data.stats.activeExams }}</div>
        <div class="hint">书籍号逾限 {{ data.health.overdueBookNumbers }}</div>
      </div>
      <div class="stat">
        <div class="label">待办事项</div>
        <div class="value">{{ data.stats.mattersPending }}</div>
        <div class="hint">逾期 {{ data.stats.mattersOverdue }} · 本月办结 {{ data.stats.mattersCompletedMonth }}</div>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-5">
        <div class="card h-100">
          <div class="card-header"><i class="bi bi-list-check"></i>待办事项</div>
          <div class="card-body p-0">
            <div v-if="!data.todos.length" class="empty">
              <i class="bi bi-check2-circle"></i>暂无待办
            </div>
            <ul v-else class="list-group list-group-flush">
              <li v-for="(todo, index) in data.todos" :key="index" class="list-group-item d-flex justify-content-between align-items-center">
                <RouterLink :to="todo.link" class="text-decoration-none">{{ todo.text }}</RouterLink>
                <span class="badge badge-soft">{{ todo.type }}</span>
              </li>
            </ul>
          </div>
        </div>
      </div>

      <div class="col-lg-4">
        <div class="card h-100">
          <div class="card-header"><i class="bi bi-bell"></i>最新通知</div>
          <div class="card-body">
            <div v-if="!data.notifications.length" class="empty"><i class="bi bi-inbox"></i>暂无通知</div>
            <ul v-else class="timeline">
              <li v-for="item in data.notifications" :key="item.id">
                <div class="d-flex justify-content-between">
                  <strong class="small">{{ item.title }}</strong>
                  <span v-if="!item.isRead" class="badge text-bg-danger">新</span>
                </div>
                <div class="small muted">{{ item.content }}</div>
                <div class="small text-secondary">{{ formatDate(item.createdAt) }}</div>
              </li>
            </ul>
          </div>
        </div>
      </div>

      <div class="col-lg-3">
        <div class="card h-100">
          <div class="card-header"><i class="bi bi-activity"></i>会务健康</div>
          <div class="card-body">
            <div class="d-flex justify-content-between py-2 border-bottom">
              <span class="small">逾期工单</span><strong>{{ data.health.overdueTickets }}</strong>
            </div>
            <div class="d-flex justify-content-between py-2 border-bottom">
              <span class="small">超七日未决申请</span><strong>{{ data.health.staleApplications }}</strong>
            </div>
            <div class="d-flex justify-content-between py-2 border-bottom">
              <span class="small">书籍号逾限</span><strong>{{ data.health.overdueBookNumbers }}</strong>
            </div>
            <div class="d-flex justify-content-between py-2">
              <span class="small">逾期事项</span><strong>{{ data.health.overdueMatters }}</strong>
            </div>
          </div>
        </div>
      </div>

      <div class="col-12">
        <div class="card">
          <div class="card-header"><i class="bi bi-clock-history"></i>近期日志</div>
          <div class="table-responsive">
            <table class="table table-sm mb-0 align-middle">
              <thead><tr><th>时间</th><th>经办</th><th>动作</th><th>类别</th></tr></thead>
              <tbody>
                <tr v-for="log in data.logs" :key="log.id">
                  <td class="small text-secondary">{{ formatDate(log.createdAt) }}</td>
                  <td class="small">{{ log.member }}</td>
                  <td class="small">{{ log.action }}</td>
                  <td><StatusBadge :status="log.category" :label="log.category" /></td>
                </tr>
              </tbody>
            </table>
          </div>
        </div>
      </div>
    </div>
  </div>

  <div v-else class="empty"><i class="bi bi-hourglass-split"></i>载入中…</div>
</template>

