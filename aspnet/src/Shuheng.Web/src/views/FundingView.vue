<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：FundingView.vue
// 说明：资金申请页。展示机关初审、工委会审议、工作局核准、付款四级流程和余额；申请人不得自审自付，撤回只允许在付款前。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { api, formatDate, money } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ scope: 'mine', items: [], total: 0, page: 1, pageSize: 20, status: '', error: '' })
const orgUnits = ref([])
const showCreate = ref(false)
const showDetail = ref(false)
const detail = ref(null)
const busy = ref(false)
const opinion = ref('')
const payMethod = ref('银行转账')

const form = reactive({ orgUnitId: null, purpose: '', amount: 0, basis: '', items: [{ item: '', unitPrice: 0, quantity: 1 }] })

const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
// 状态与审批环节一一对应；按钮是否出现以后端返回的 can* 字段为准，前端不自行推断管辖机关。
const statusLabels = {
  Draft: '草拟', Submitted: '待机关初审', OrgApproved: '待委员会审核', CommitteeApproved: '待工作局核准',
  Approved: '已核准', Rejected: '已驳回', Paid: '已拨付', Withdrawn: '已撤回'
}

async function load() {
  try {
    const data = await api.get('/funding', { scope: state.scope, status: state.status, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

function switchScope(scope) {
  state.scope = scope
  state.page = 1
  load()
}

function addItem() { form.items.push({ item: '', unitPrice: 0, quantity: 1 }) }
function removeItem(index) { form.items.splice(index, 1) }

async function submit() {
  busy.value = true
  try {
    // 空明细行不提交；金额统一转数字，避免后端收到字符串后按 0 处理或绑定失败。
    await api.post('/funding', {
      ...form,
      orgUnitId: Number(form.orgUnitId),
      amount: Number(form.amount),
      items: form.items.filter((i) => i.item).map((i) => ({ ...i, unitPrice: Number(i.unitPrice), quantity: Number(i.quantity) }))
    })
    showCreate.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function openDetail(item) {
  try {
    detail.value = await api.get(`/funding/${item.id}`)
    showDetail.value = true
  } catch (e) { state.error = e.message }
}

async function decide(step, approve) {
  busy.value = true
  try {
    // step 直接对应后端三个审批端点：org-approve / committee-approve / bureau-approve；顺序和申请人回避由后端校验。
    await api.post(`/funding/${detail.value.id}/${step}`, { approve, opinion: opinion.value })
    detail.value = await api.get(`/funding/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function pay() {
  busy.value = true
  try {
    await api.post(`/funding/${detail.value.id}/pay`, { method: payMethod.value, paidBy: session.user?.displayName })
    detail.value = await api.get(`/funding/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function withdraw() {
  if (!confirm('确认撤回该资金申请？')) return
  busy.value = true
  try {
    await api.post(`/funding/${detail.value.id}/withdraw`)
    detail.value = await api.get(`/funding/${detail.value.id}`)
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

onMounted(async () => {
  await load()
  try {
    orgUnits.value = await api.get('/org-units', { operational: true })
    form.orgUnitId = session.user?.orgUnitId || orgUnits.value[0]?.id || null
  } catch { /* ignore */ }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <div class="btn-group btn-group-sm">
      <button class="btn" :class="state.scope === 'mine' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('mine')">我的申请</button>
      <button v-if="isAdmin" class="btn" :class="state.scope === 'all' ? 'btn-primary' : 'btn-outline-secondary'" @click="switchScope('all')">全部申请</button>
    </div>
    <button class="btn btn-sm btn-primary ms-auto" @click="showCreate = true"><i class="bi bi-plus-lg me-1"></i>资金申请</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>编号</th><th>事由</th><th>机关</th><th class="text-end">金额</th><th>状态</th><th>提交</th><th class="text-end"></th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td class="mono small">{{ item.code }}</td>
          <td>{{ item.purpose }}<div class="small muted">{{ item.amountInWords }}</div></td>
          <td class="small">{{ item.orgUnit }}</td>
          <td class="text-end">{{ money(item.amount) }}</td>
          <td><StatusBadge :status="item.status" :label="statusLabels[item.status] || item.status" /></td>
          <td class="small text-secondary">{{ formatDate(item.createdAt, false) }}</td>
          <td class="text-end"><button class="btn btn-sm btn-link" @click="openDetail(item)">查看</button></td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="7" class="empty"><i class="bi bi-cash-coin"></i>暂无资金申请</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="资金申请" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
      <div class="col-md-7">
        <label class="form-label small">所属机关</label>
        <select v-model="form.orgUnitId" class="form-select">
          <option v-for="unit in orgUnits" :key="unit.id" :value="unit.id">{{ unit.name }}</option>
        </select>
      </div>
      <div class="col-md-5"><label class="form-label small">金额（元）*</label><input v-model="form.amount" type="number" step="0.01" class="form-control" /></div>
      <div class="col-12"><label class="form-label small">事由 *</label><input v-model="form.purpose" class="form-control" /></div>

      <div class="col-12">
        <label class="form-label small">费用明细</label>
        <div v-for="(item, index) in form.items" :key="index" class="d-flex gap-2 mb-2">
          <input v-model="item.item" class="form-control form-control-sm" placeholder="项目" />
          <input v-model="item.unitPrice" type="number" step="0.01" class="form-control form-control-sm" style="max-width: 110px" placeholder="单价" />
          <input v-model="item.quantity" type="number" class="form-control form-control-sm" style="max-width: 90px" placeholder="数量" />
          <button class="btn btn-sm btn-outline-danger" @click="removeItem(index)"><i class="bi bi-x"></i></button>
        </div>
        <button class="btn btn-sm btn-outline-secondary" @click="addItem"><i class="bi bi-plus"></i> 增一行</button>
      </div>

      <div class="col-12"><label class="form-label small">依据与必要性</label><textarea v-model="form.basis" class="form-control" rows="3"></textarea></div>
    </div>
  </AppModal>

  <AppModal v-model="showDetail" :title="detail ? `${detail.code} · ${detail.purpose}` : '资金申请'" size="modal-lg">
    <div v-if="detail">
      <div class="row small g-2 mb-3">
        <div class="col-md-4"><span class="muted">申请人：</span>{{ detail.applicant }}</div>
        <div class="col-md-4"><span class="muted">机关：</span>{{ detail.orgUnit }}</div>
        <div class="col-md-4"><span class="muted">状态：</span>{{ statusLabels[detail.status] || detail.status }}</div>
        <div class="col-md-8"><span class="muted">金额：</span>{{ money(detail.amount) }} 元（{{ detail.amountInWords }}）</div>
        <div class="col-12"><span class="muted">依据：</span>{{ detail.basis || '—' }}</div>
      </div>

      <table class="table table-sm">
        <thead><tr><th>项目</th><th class="text-end">单价</th><th class="text-end">数量</th><th class="text-end">小计</th></tr></thead>
        <tbody>
          <tr v-for="(item, index) in detail.items" :key="index">
            <td>{{ item.item }}</td>
            <td class="text-end">{{ money(item.unitPrice) }}</td>
            <td class="text-end">{{ item.quantity }}</td>
            <td class="text-end">{{ money(item.subtotal) }}</td>
          </tr>
          <tr v-if="!detail.items.length"><td colspan="4" class="muted small">无明细</td></tr>
        </tbody>
      </table>

      <div class="small">
        <div class="py-1 border-top"><span class="muted">机关初审：</span>{{ detail.orgOpinion || '待审' }}</div>
        <div class="py-1"><span class="muted">委员会审核：</span>{{ detail.committeeOpinion || '待审' }}</div>
        <div class="py-1"><span class="muted">工作局核准：</span>{{ detail.bureauOpinion || '待审' }}</div>
        <div v-if="detail.paidAt" class="py-1"><span class="muted">拨付：</span>{{ formatDate(detail.paidAt) }} · {{ detail.paymentMethod }} · {{ detail.paidBy }}</div>
      </div>

      <div v-if="detail.canWithdraw || detail.canOrgApprove || detail.canCommitteeApprove || detail.canBureauApprove || detail.canPay" class="border-top mt-3 pt-3">
        <label class="form-label small">审批意见</label>
        <input v-model="opinion" class="form-control form-control-sm mb-2" />
        <div class="d-flex flex-wrap gap-2">
          <template v-if="detail.status === 'Submitted' && detail.canOrgApprove">
            <button class="btn btn-sm btn-primary" :disabled="busy" @click="decide('org-approve', true)">机关初审通过</button>
            <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="decide('org-approve', false)">驳回</button>
          </template>
          <template v-else-if="detail.status === 'OrgApproved' && detail.canCommitteeApprove">
            <button class="btn btn-sm btn-primary" :disabled="busy" @click="decide('committee-approve', true)">委员会通过</button>
            <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="decide('committee-approve', false)">驳回</button>
          </template>
          <template v-else-if="detail.status === 'CommitteeApproved' && detail.canBureauApprove">
            <button class="btn btn-sm btn-primary" :disabled="busy" @click="decide('bureau-approve', true)">工作局核准</button>
            <button class="btn btn-sm btn-outline-danger" :disabled="busy" @click="decide('bureau-approve', false)">不核准</button>
          </template>
          <template v-else-if="detail.status === 'Approved' && detail.canPay">
            <select v-model="payMethod" class="form-select form-select-sm" style="max-width: 160px">
              <option>银行转账</option><option>现金</option><option>其他</option>
            </select>
            <button class="btn btn-sm btn-primary" :disabled="busy" @click="pay">确认拨付</button>
          </template>
          <button v-if="detail.canWithdraw" class="btn btn-sm btn-outline-danger" :disabled="busy" @click="withdraw">撤回申请</button>
        </div>
      </div>
    </div>
  </AppModal>
</template>

