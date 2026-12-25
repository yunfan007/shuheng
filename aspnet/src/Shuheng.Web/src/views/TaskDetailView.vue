<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：TaskDetailView.vue
// 说明：护航任务详情。展示任务要求、报酬、过程事件和争议；小单可直接接单，中单/大单需先报名并由委员会或派单人确认，接单时再次核对资质。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, formatDate, money } from '../api'
import { session } from '../store'
import StatusBadge from '../components/StatusBadge.vue'

const route = useRoute()
const task = ref(null)
const error = ref('')
const note = ref('')
const rating = ref(5)
const busy = ref(false)
const members = ref([])
const assignTo = ref(null)
const showAssign = ref(false)

const statusLabels = { Open: '待接单', Assigned: '已派单', InProgress: '进行中', Submitted: '待验收', Accepted: '已验收', Disputed: '争议中', Cancelled: '已中止', Expired: '已过期' }
const levelLabels = { None: '无', Small: '小单', Medium: '中单', Large: '大单' }
const isTaker = computed(() => task.value?.takerId === session.user?.id)

async function load() {
  try {
    task.value = await api.get(`/tasks/${route.params.id}`)
  } catch (e) { error.value = e.message }
}

async function act(path, body) {
  busy.value = true
  try {
    // 所有动作共用同一入口，path 对应后端状态机端点；按钮只按 canTake/canApply/canManage 显隐，资格与归属仍由后端复核。
    await api.post(`/tasks/${task.value.id}/${path}`, body)
    note.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function openAssign() {
  // 会员名单较重且只有派单时需要，首次打开弹窗再拉，避免每次进详情都请求全量名录。
  if (!members.value.length) members.value = (await api.get('/members', { pageSize: 200 })).items
  showAssign.value = true
}

async function assign() {
  await act('assign', { memberId: Number(assignTo.value), note: note.value })
  showAssign.value = false
}

onMounted(load)
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div v-if="task">
    <div class="d-flex flex-wrap justify-content-between align-items-start mb-3">
      <div>
        <div class="mono small text-secondary">{{ task.code }}</div>
        <h4 class="mb-1">{{ task.title }}</h4>
        <div class="small muted">
          {{ task.game }} · {{ task.category || '未分类' }} · 需{{ levelLabels[task.requiredLevel] || task.requiredLevel }}资质 ·
          委托 {{ task.clientName || '—' }}
        </div>
      </div>
      <div class="d-flex gap-2 align-items-center">
        <StatusBadge :status="task.status" :label="statusLabels[task.status] || task.status" />
        <button v-if="task.canManage && task.status === 'Open'" class="btn btn-sm btn-outline-primary" @click="openAssign">派单</button>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-8">
        <div class="card mb-3">
          <div class="card-header">任务说明</div>
          <div class="card-body"><p class="mb-0" style="white-space: pre-wrap">{{ task.description || '—' }}</p></div>
        </div>

        <div class="card">
          <div class="card-header">过程留痕</div>
          <div class="card-body">
            <ul class="timeline">
              <li v-for="event in task.events" :key="event.id">
                <div class="d-flex justify-content-between">
                  <strong class="small">{{ event.action }}</strong>
                  <span class="small text-secondary">{{ formatDate(event.createdAt) }}</span>
                </div>
                <div class="small">{{ event.remark }}</div>
                <div class="small muted">{{ event.by }}</div>
              </li>
            </ul>

            <div class="border-top pt-3">
              <textarea v-model="note" class="form-control form-control-sm mb-2" rows="2" placeholder="备注 / 说明"></textarea>
              <div class="d-flex flex-wrap gap-2 align-items-center">
                <button v-if="task.canTake" class="btn btn-sm btn-primary" :disabled="busy" @click="act('take', {})">接单</button>
                <button v-if="task.canApply" class="btn btn-sm btn-outline-primary" :disabled="busy" @click="act('apply', { note })">报名（待审核）</button>
                <button v-if="isTaker && task.status === 'Assigned'" class="btn btn-sm btn-primary" :disabled="busy" @click="act('start', {})">开工</button>
                <button v-if="(isTaker || task.canManage) && task.status === 'Assigned'" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="act('release', { note })">退回任务池</button>
                <button v-if="isTaker && task.status === 'InProgress'" class="btn btn-sm btn-primary" :disabled="busy" @click="act('submit', { note })">提交验收</button>
                <span v-if="task.canManage && ['Submitted', 'Disputed'].includes(task.status)" class="d-flex gap-2 align-items-center">
                  <input v-model="rating" type="number" min="0" max="5" class="form-control form-control-sm" style="width: 80px" />
                  <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="act('accept', { rating: Number(rating), note })">验收</button>
                </span>
                <button v-if="(isTaker || task.canManage) && ['Assigned', 'InProgress', 'Submitted'].includes(task.status)" class="btn btn-sm btn-outline-danger" :disabled="busy" @click="act('dispute', { note })">提出争议</button>
                <button v-if="task.canManage && !['Accepted', 'Cancelled', 'Expired'].includes(task.status)" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="act('cancel', { note })">中止</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="col-lg-4">
        <div class="card">
          <div class="card-header">任务要素</div>
          <div class="card-body small">
            <div class="d-flex justify-content-between py-1"><span class="muted">酬金</span><strong>{{ money(task.reward) }} 元</strong></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">押金</span><span>{{ money(task.deposit) }} 元</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">发布</span><span>{{ formatDate(task.createdAt) }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">截止</span><span>{{ formatDate(task.deadline) }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">派单人</span><span>{{ task.dispatcher || '—' }}</span></div>
            <div class="d-flex justify-content-between py-1"><span class="muted">承接人</span><span>{{ task.taker || '—' }}</span></div>
            <div v-if="task.acceptanceNote" class="border-top mt-2 pt-2">验收意见：{{ task.acceptanceNote }}</div>
          </div>
        </div>
      </div>
    </div>

    <div v-if="showAssign" class="modal fade show d-block" style="background: rgba(10,18,32,.45)">
      <div class="modal-dialog modal-dialog-centered">
        <div class="modal-content">
          <div class="modal-header"><h5 class="modal-title">派单</h5><button class="btn-close" @click="showAssign = false"></button></div>
          <div class="modal-body">
            <select v-model="assignTo" class="form-select">
              <option :value="null">选择承接人</option>
              <option v-for="m in members" :key="m.id" :value="m.id">{{ m.displayName }}（{{ m.handle }}）</option>
            </select>
          </div>
          <div class="modal-footer">
            <button class="btn btn-sm btn-outline-secondary" @click="showAssign = false">取消</button>
            <button class="btn btn-sm btn-primary" :disabled="!assignTo" @click="assign">派单</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

