<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：ProposalsView.vue
// 说明：提案页。提出提案、附议、付诸表决并查看结果；提案通过后可触发处分、罢免、预算等后续动作，撤回只允许在表决前。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { api, formatDate, notifyError } from '../api'
import { session } from '../store'
import Pagination from '../components/Pagination.vue'
import AppModal from '../components/AppModal.vue'
import StatusBadge from '../components/StatusBadge.vue'

const state = reactive({ items: [], total: 0, page: 1, pageSize: 20, status: '', error: '' })
const showCreate = ref(false)
const showOpen = ref(false)
const current = ref(null)
const busy = ref(false)
const members = ref([])

const form = reactive({ title: '', body: '', type: 'Amendment', orgUnitId: null, requiresAssent: false, basis: '', targetMemberId: null, targetSanction: 'Suspension' })
const voteForm = reactive({ threshold: 'SimpleMajority', quorumRatio: 0.5, deadline: '', scope: 'AllMembers', orgUnitId: null })

const canCreate = computed(() => !!session.user)
const isAdmin = computed(() => session.user?.isAdmin || session.user?.isFounder)
// 提案人只能发起全员线上表决；机关/职务范围仍由管理员发起。
const allMemberProposalTypes = new Set(['Amendment', 'Initiative', 'Rejection', 'Recall', 'Sanction'])
const canOpenVote = (item) => isAdmin.value || (item.mine && allMemberProposalTypes.has(item.type))

const typeLabels = {
  Amendment: '修正案', Initiative: '创制', Rejection: '驳回', Recall: '罢免',
  Sanction: '处罚', Cooperation: '对外合作', Qualification: '资质', Budget: '预算', Other: '其他'
}

async function load() {
  try {
    const data = await api.get('/proposals', { status: state.status, page: state.page, pageSize: state.pageSize })
    state.items = data.items
    state.total = data.total
  } catch (e) { state.error = e.message }
}

async function submit() {
  if (!form.title.trim()) return notifyError('提案标题不可为空。')
  if (!form.body.trim()) return notifyError('提案正文不可为空。')
  // 处分/罢免必须锁定对象；后端还会校验对象是否在册，防止用空对象绕过。
  if (['Sanction', 'Recall'].includes(form.type) && !form.targetMemberId) return notifyError('请选择所针对之会员。')
  busy.value = true
  try {
    await api.post('/proposals', {
      ...form,
      orgUnitId: form.orgUnitId ? Number(form.orgUnitId) : null,
      targetMemberId: ['Sanction', 'Recall'].includes(form.type) && form.targetMemberId ? Number(form.targetMemberId) : null,
      targetSanction: form.type === 'Sanction' ? form.targetSanction : null
    })
    showCreate.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

function openVoteDialog(proposal) {
  current.value = proposal
  // 默认给 72 小时表决窗口；管理员仍可改，最终以后端收到的截止时间为准。
  voteForm.deadline = new Date(Date.now() + 72 * 3600 * 1000).toISOString().slice(0, 16)
  showOpen.value = true
}

async function openVote() {
  const deadline = new Date(voteForm.deadline)
  if (!voteForm.deadline || Number.isNaN(deadline.getTime())) return notifyError('请选择有效的表决截止时间。')
  busy.value = true
  try {
    await api.post(`/proposals/${current.value.id}/open-vote`, {
      ...voteForm,
      quorumRatio: Number(voteForm.quorumRatio),
      orgUnitId: voteForm.orgUnitId ? Number(voteForm.orgUnitId) : null,
      deadline: deadline.toISOString()
    })
    showOpen.value = false
    await load()
  } catch (e) { state.error = e.message } finally { busy.value = false }
}

async function decide(proposal, adopt) {
  const note = prompt(adopt ? '通过理由（可留空）' : '否决理由（可留空）') ?? ''
  try {
    await api.post(`/proposals/${proposal.id}/${adopt ? 'adopt' : 'reject'}`, { note })
    await load()
  } catch (e) { state.error = e.message }
}

async function withdraw(proposal) {
  if (!confirm('确认撤回该提案？')) return
  try {
    // 只允许草拟/审议阶段撤回；已经付诸表决的提案须走表决或取消程序，不能直接消失。
    await api.post(`/proposals/${proposal.id}/withdraw`)
    await load()
  } catch (e) { state.error = e.message }
}

onMounted(async () => {
  await load()
  try { members.value = (await api.get('/members', { pageSize: 200, status: 'Active' })).items } catch { /* 权限不足时忽略 */ }
})
</script>

<template>
  <div class="d-flex flex-wrap gap-2 align-items-center mb-3">
    <select v-model="state.status" class="form-select form-select-sm" style="max-width: 160px" @change="state.page = 1; load()">
      <option value="">全部提案</option>
      <option value="Draft">草拟</option>
      <option value="Review">审议</option>
      <option value="Voting">表决中</option>
      <option value="Adopted">已通过</option>
      <option value="Rejected">已否决</option>
      <option value="Withdrawn">已撤回</option>
    </select>
    <button class="btn btn-sm btn-primary ms-auto" @click="showCreate = true"><i class="bi bi-plus-lg me-1"></i>提出提案</button>
  </div>

  <div v-if="state.error" class="alert alert-danger py-2 small">{{ state.error }}</div>

  <div class="card">
    <table class="table align-middle mb-0">
      <thead><tr><th>提案</th><th>类型</th><th>提出人</th><th>状态</th><th>时间</th><th class="text-end">操作</th></tr></thead>
      <tbody>
        <tr v-for="item in state.items" :key="item.id">
          <td>
            <div class="fw-semibold">{{ item.title }}</div>
            <div class="small muted">{{ (item.body || '').slice(0, 80) }}{{ (item.body || '').length > 80 ? '…' : '' }}</div>
            <div v-if="item.targetMember" class="small text-danger">对象：{{ item.targetMember }}<span v-if="item.targetSanction"> · {{ item.targetSanction }}</span></div>
          </td>
          <td class="small">{{ typeLabels[item.type] || item.type }}</td>
          <td class="small">{{ item.proposer || item.proposerName || '—' }}</td>
          <td><StatusBadge :status="item.status" :label="item.statusLabel || item.status" /></td>
          <td class="small text-secondary">{{ formatDate(item.createdAt, false) }}</td>
          <td class="text-end">
            <button v-if="canOpenVote(item) && (item.status === 'Draft' || item.status === 'Review')" class="btn btn-sm btn-link" @click="openVoteDialog(item)">付诸表决</button>
            <RouterLink v-if="item.voteId" :to="`/votes/${item.voteId}`" class="btn btn-sm btn-link">查看表决</RouterLink>
            <button v-if="isAdmin && !item.voteId && item.status === 'Review'" class="btn btn-sm btn-link" @click="decide(item, true)">通过</button>
            <button v-if="isAdmin && item.status === 'Review'" class="btn btn-sm btn-link text-danger" @click="decide(item, false)">否决</button>
            <button v-if="(item.status === 'Draft' || item.status === 'Review') && (item.mine || session.user?.isAdmin)" class="btn btn-sm btn-link text-secondary" @click="withdraw(item)">撤回</button>
          </td>
        </tr>
        <tr v-if="!state.items.length"><td colspan="6" class="empty"><i class="bi bi-file-earmark-text"></i>暂无提案</td></tr>
      </tbody>
    </table>
  </div>

  <Pagination :page="state.page" :page-size="state.pageSize" :total="state.total" @change="(p) => { state.page = p; load() }" />

  <AppModal v-model="showCreate" title="提出提案" size="modal-lg" :busy="busy" @confirm="submit">
    <div class="row g-3">
      <div class="col-12"><label class="form-label small">标题 *</label><input v-model="form.title" class="form-control" /></div>
      <div class="col-md-6">
        <label class="form-label small">类型</label>
        <select v-model="form.type" class="form-select">
          <option value="Amendment">修正案</option>
          <option value="Initiative">创制</option>
          <option value="Rejection">驳回</option>
          <option value="Recall">罢免</option>
          <option value="Sanction">处罚</option>
          <option value="Cooperation">对外合作</option>
          <option value="Qualification">资质</option>
          <option value="Budget">预算</option>
          <option value="Other">其他</option>
        </select>
      </div>
      <div class="col-md-6 d-flex align-items-end">
        <div class="form-check"><input v-model="form.requiresAssent" class="form-check-input" type="checkbox" id="assent" /><label class="form-check-label small" for="assent">须经协赞</label></div>
      </div>
      <div v-if="['Sanction','Recall'].includes(form.type)" class="col-md-6">
        <label class="form-label small">所针对之会员 *</label>
        <select v-model="form.targetMemberId" class="form-select">
          <option :value="null">请选择</option>
          <option v-for="m in members" :key="m.id" :value="m.id">{{ m.displayName }}（{{ m.handle }}）</option>
        </select>
      </div>
      <div v-if="form.type === 'Sanction'" class="col-md-6">
        <label class="form-label small">拟施加之处分 *</label>
        <select v-model="form.targetSanction" class="form-select">
          <option value="Suspension">停权</option>
          <option value="Expulsion">除名（须再经全员表决）</option>
        </select>
      </div>
      <div class="col-12"><label class="form-label small">正文 *</label><textarea v-model="form.body" class="form-control" rows="7"></textarea></div>
      <div class="col-12"><label class="form-label small">依据（纲要条号等）</label><input v-model="form.basis" class="form-control" /></div>
    </div>
  </AppModal>

  <AppModal v-model="showOpen" title="付诸表决" :busy="busy" @confirm="openVote">
    <p class="small muted">提案：{{ current?.title }}</p>
    <div class="mb-3">
      <label class="form-label small">门槛</label>
      <select v-model="voteForm.threshold" class="form-select">
        <option value="SimpleMajority">过半</option>
        <option value="TwoThirds">三分之二</option>
        <option value="Unanimous">全体一致</option>
      </select>
    </div>
    <div class="mb-3"><label class="form-label small">法定人数比例</label><input v-model="voteForm.quorumRatio" type="number" step="0.05" class="form-control" /></div>
    <div class="mb-3"><label class="form-label small">截止时间</label><input v-model="voteForm.deadline" type="datetime-local" class="form-control" /></div>
  </AppModal>
</template>

