<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：QualificationsView.vue
// 说明：接单资质页。申请中单/大单资质并查看审核结果；中单要求入会满两个月且无违规，大单要求满三个月且最近两个月无违规，最终以接单时复核为准。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const mine = ref(null)
const list = ref([])
const error = ref('')
const showApply = ref(false)
const busy = ref(false)
const form = reactive({ level: 'Small', experience: '', statement: '' })
const review = reactive({ id: null, level: 'Small', approve: true, note: '', depositAmount: 500 })

const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
const levelLabel = { None: '无', Small: '小单', Medium: '中单', Large: '大单' }
const statusLabel = { Pending: '待审核', Approved: '已通过', Rejected: '已驳回' }

async function load() {
  try {
    mine.value = await api.get('/qualifications/mine')
    // 只有管理员/会长才拉全量待审列表；普通会员只看自己的资质，避免无谓的 403。
    if (isAdmin.value) list.value = (await api.get('/qualifications')).items
  } catch (e) { error.value = e.message }
}

async function apply() {
  busy.value = true
  try {
    await api.post('/qualifications', form)
    showApply.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

function openReview(item) {
  review.id = item.id
  review.level = item.level
  review.approve = true
  review.note = ''
  review.depositAmount = 500
  showReview.value = true
}

const showReview = ref(false)

async function submitReview() {
  busy.value = true
  try {
    // 审核通过才需要确定押金；驳回时押金传 null，避免给未通过申请留下缴费义务。
    await api.post(`/qualifications/${review.id}/review`, {
      approve: review.approve, note: review.note,
      depositAmount: review.approve ? Number(review.depositAmount) : null
    })
    showReview.value = false
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function confirmDeposit(item) {
  try { await api.post(`/qualifications/${item.id}/deposit`); await load() } catch (e) { error.value = e.message }
}

async function withdrawMine() {
  if (!mine.value || !confirm('确认撤回该资质申请？')) return
  try {
    await api.post(`/qualifications/${mine.value.id}/withdraw`)
    mine.value = null
    await load()
  } catch (e) { error.value = e.message }
}

onMounted(load)
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div class="row g-3">
    <div class="col-lg-4">
      <div class="card">
        <div class="card-header">我的接单资质</div>
        <div class="card-body">
          <div v-if="mine">
            <div class="d-flex justify-content-between mb-2">
              <span class="fs-5 fw-semibold">{{ levelLabel[mine.level] }}</span>
              <StatusBadge :status="mine.status" :label="statusLabel[mine.status] || mine.status" />
            </div>
            <div class="small muted">申请于 {{ formatDate(mine.createdAt, false) }}</div>
            <div v-if="mine.reviewNote" class="small mt-2">审核意见：{{ mine.reviewNote }}</div>
            <div v-if="mine.level === 'Large'" class="small mt-2">
              押金 {{ mine.depositAmount }} 元 · {{ mine.depositStatus || '未缴' }}
            </div>
            <button v-if="mine.status === 'Pending'" class="btn btn-sm btn-outline-danger mt-3" @click="withdrawMine">撤回申请</button>
          </div>
          <div v-else class="small muted">尚未申请接单资质。</div>
          <button class="btn btn-sm btn-primary mt-3" @click="showApply = true">申请 / 变更资质</button>
        </div>
      </div>

      <div class="alert alert-light border small mt-3 mb-0">
        小单可承接日常护航；中单须有会龄与经历；大单另缴押金，未缴者不得承接大单。
      </div>
    </div>

    <div v-if="isAdmin" class="col-lg-8">
      <div class="card">
        <div class="card-header">资质审核</div>
        <table class="table mb-0 align-middle">
          <thead><tr><th>会员</th><th>申请级别</th><th>经历</th><th>状态</th><th>时间</th><th class="text-end"></th></tr></thead>
          <tbody>
            <tr v-for="item in list" :key="item.id">
              <td>{{ item.member }}</td>
              <td>{{ levelLabel[item.level] || item.level }}</td>
              <td class="small">{{ (item.experience || '—').slice(0, 40) }}</td>
              <td><StatusBadge :status="item.status" :label="statusLabel[item.status] || item.status" /></td>
              <td class="small text-secondary">{{ formatDate(item.createdAt, false) }}</td>
              <td class="text-end">
                <button v-if="item.status === 'Pending'" class="btn btn-sm btn-link" @click="openReview(item)">审核</button>
                <button v-else-if="item.level === 'Large' && item.depositStatus !== '已缴'" class="btn btn-sm btn-link" @click="confirmDeposit(item)">确认押金</button>
              </td>
            </tr>
            <tr v-if="!list.length"><td colspan="6" class="empty">暂无申请</td></tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>

  <AppModal v-model="showApply" title="申请接单资质" :busy="busy" @confirm="apply">
    <div class="mb-3">
      <label class="form-label small">申请级别</label>
      <select v-model="form.level" class="form-select">
        <option value="Small">小单</option><option value="Medium">中单</option><option value="Large">大单</option>
      </select>
    </div>
    <div class="mb-3"><label class="form-label small">会龄与经历</label><textarea v-model="form.experience" class="form-control" rows="3"></textarea></div>
    <div><label class="form-label small">说明</label><textarea v-model="form.statement" class="form-control" rows="2"></textarea></div>
  </AppModal>

  <AppModal v-model="showReview" title="审核资质" :busy="busy" @confirm="submitReview">
    <div class="mb-3">
      <label class="form-label small">结论</label>
      <select v-model="review.approve" class="form-select">
        <option :value="true">通过</option><option :value="false">驳回</option>
      </select>
    </div>
    <div class="mb-3"><label class="form-label small">意见</label><input v-model="review.note" class="form-control" /></div>
    <div v-if="review.approve && review.level === 'Large'"><label class="form-label small">押金（大单）</label><input v-model="review.depositAmount" type="number" class="form-control" /></div>
  </AppModal>
</template>

