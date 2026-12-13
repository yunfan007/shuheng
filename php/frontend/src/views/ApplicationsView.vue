<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ApplicationsView.vue
// 说明：入会申请与审批页。管理员默认看待审箱，普通会员看自己的申请；详情展示多级审批链，只有当前待审环节的管辖机关可操作。普通会员/护航人员不选择机关。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const admin = !!(session.user?.isAdmin || session.user?.isFounder)
const state = reactive({ scope: admin ? 'inbox' : 'mine', status: admin ? 'Pending' : '', items: [], total: 0, page: 1, pageSize: 20, error: '' })
const detail = ref(null)
const showDetail = ref(false)
const remark = ref('')
const busy = ref(false)

const decisionLabels = { Pending: '待审', Approved: '通过', Rejected: '驳回', Skipped: '跳过' }

async function load() {
  try {
    const data = await api.get('/applications', {
      scope: state.scope, status: state.status, page: state.page, pageSize: state.pageSize
    })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

function switchScope(scope) {
  state.scope = scope
  state.page = 1
  load()
}

async function open(item) {
  try {
    detail.value = await api.get(`/applications/${item.id}`)
    remark.value = ''
    showDetail.value = true
  } catch (e) { state.error = e.message }
}

async function decide(approve) {
  busy.value = true
  try {
    await api.post(`/applications/${detail.value.id}/decide`, {
      stepId: detail.value.myStepId, approve, remark: remark.value
    })
    detail.value = await api.get(`/applications/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function cancel(item) {
  if (!confirm('确认撤回申请？')) return
  try {
    await api.post(`/applications/${item.id}/cancel`)
    await load()
  } catch (e) { state.error = e.message }
}

onMounted(load)
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <div class="btn-group btn-group-sm">
      <button v-if="admin" class="btn" :class="state.scope === 'inbox' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('inbox')">待我审批</button>
      <button class="btn" :class="state.scope === 'mine' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('mine')">我的申请</button>
      <button v-if="session.user?.isAdmin" class="btn" :class="state.scope === 'all' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('all')">全部</button>
    </div>
    <select v-model="state.status" class="form-select form-select-sm" style="max-width: 150px" @change="state.page = 1; load()">
      <option value="">全部状态</option>
      <option value="Pending">审批中</option>
      <option value="Approved">已通过</option>
      <option value="Rejected">已驳回</option>
      <option value="Cancelled">已撤回</option>
    </select>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>申请人</th><th>类别</th><th>意向机关</th><th>审批进度</th><th>状态</th><th>提交</th><th class="text-end">操作</th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td>
            <div class="fw-semibold">{{ item.applicant }}</div>
            <div class="small muted mono">{{ item.handle }}</div>
          </td>
          <td class="small">{{ item.categoryLabel || item.category || '—' }}</td>
          <td class="small">{{ item.targetOrgUnit || '不加入机关' }}</td>
          <td class="small">{{ item.steps - item.pendingSteps }} / {{ item.steps }} 已审<span v-if="item.pendingSteps" class="muted">（待 {{ item.pendingSteps }}）</span></td>
          <td><StatusBadge :status="item.status" :label="item.statusLabel || item.status" /></td>
          <td class="small text-secondary">{{ formatDate(item.createdAt, false) }}</td>
          <td class="text-end">
            <button class="btn btn-sm btn-link" @click="open(item)">查看</button>
            <button v-if="state.scope === 'mine' && item.status === 'Pending'" class="btn btn-sm btn-link text-danger" @click="cancel(item)">撤回</button>
          </td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="7" class="empty"><i class="bi bi-person-check"></i>暂无申请</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showDetail" title="入会申请" size="modal-lg">
    <div v-if="detail">
      <div class="row small g-2 mb-3">
        <div class="col-md-6"><span class="muted">申请人：</span>{{ detail.applicant?.displayName }}（{{ detail.applicant?.handle }}）</div>
        <div class="col-md-6"><span class="muted">邮箱：</span>{{ detail.applicant?.email || '—' }}</div>
        <div class="col-md-6"><span class="muted">类别：</span>{{ detail.categoryLabel || detail.category }}</div>
        <div class="col-md-6"><span class="muted">意向机关：</span>{{ detail.targetOrgUnit?.name || '不加入机关' }}</div>
        <div class="col-md-6"><span class="muted">介绍人：</span>{{ detail.referrer || '—' }}</div>
        <div class="col-md-6"><span class="muted">来源：</span>{{ detail.source || '—' }}</div>
        <div class="col-md-6"><span class="muted">曾被开除：</span>{{ detail.hasBeenExpelled ? '是' : '否' }}</div>
        <div class="col-12"><span class="muted">入会意向：</span>{{ detail.motto || '—' }}</div>
      </div>

      <div class="section-title">审批链</div>
      <ul class="list-group mb-3">
        <li v-for="step in detail.steps || []" :key="step.id" class="list-group-item">
          <div class="d-flex justify-content-between align-items-center">
            <div>
              <span class="badge badge-soft me-2">{{ step.order }}</span>
              {{ step.orgUnit }}
              <span class="small muted ms-2">{{ step.remark }}</span>
            </div>
            <StatusBadge :status="step.decision" :label="decisionLabels[step.decision] || step.decision" />
          </div>
          <div class="small muted" v-if="step.decidedBy">审批人 {{ step.decidedBy }} · {{ formatDate(step.decidedAt, false) }}</div>
        </li>
      </ul>

      <div v-if="detail.canDecide" class="border-top pt-3">
        <label class="form-label small">审批意见</label>
        <input v-model="remark" class="form-control form-control-sm mb-2" />
        <div class="d-flex gap-2">
          <button class="btn btn-sm btn-primary" :disabled="busy" @click="decide(true)">批准</button>
          <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="decide(false)">驳回</button>
        </div>
      </div>
    </div>
  </AppModal>
</template>

