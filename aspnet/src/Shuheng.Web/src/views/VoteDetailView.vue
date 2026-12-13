<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：VoteDetailView.vue
// 说明：表决详情。展示议题、范围、门槛、期限、选项和计票结果；实名表决显示已投/未投，匿名表决不暴露个人选择，过期后自动开票。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import StatusBadge from '../components/StatusBadge.vue'

const route = useRoute()
const vote = ref(null)
const error = ref('')
const selected = ref(null)
const busy = ref(false)

const canClose = computed(() => (session.user?.isAdmin || session.user?.isFounder) && vote.value?.status === 'Active')

const thresholdLabels = { SimpleMajority: '过半数', TwoThirds: '三分之二', Unanimous: '全体一致' }
const typeLabels = {
  Assembly: '全体会员大会表决', OrgUnit: '机关表决', Election: '选举', Recall: '罢免',
  Assent: '协赞', Confidence: '信任表决', Proposal: '提案表决'
}
const scopeLabels = { AllMembers: '全体会员', OrgUnit: '指定机关', OrgUnitTree: '机关及其下级', RoleCode: '指定职务' }

const totalCast = computed(() => (vote.value?.options || []).reduce((sum, o) => sum + (o.count || 0), 0))
const turnout = computed(() => {
  // 分母使用后端计算的应投票人数，包含普通会员与护航人员；不能用页面当前可见选项数或在线人数代替。
  const eligible = vote.value?.eligibleCount || vote.value?.totalEligible || 0
  return eligible ? totalCast.value / eligible : 0
})
const hasVoted = computed(() => vote.value?.myOptionId != null)

async function load() {
  try {
    vote.value = await api.get(`/votes/${route.params.id}`)
    selected.value = vote.value.myOptionId || null
  } catch (e) { error.value = e.message }
}

async function cast() {
  if (!selected.value) return
  busy.value = true
  try {
    await api.post(`/votes/${route.params.id}/ballot`, { optionId: Number(selected.value) })
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function close() {
  if (!confirm('确认结束表决并计票？')) return
  try {
    await api.post(`/votes/${route.params.id}/close`)
    await load()
  } catch (e) { error.value = e.message }
}

onMounted(load)
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div v-if="vote">
    <div class="d-flex flex-wrap justify-content-between align-items-start mb-3">
      <div>
        <h4 class="mb-1">{{ vote.title }}</h4>
        <div class="small muted">
          {{ typeLabels[vote.type] || vote.type }} · {{ thresholdLabels[vote.threshold] || vote.threshold }} ·
          截止 {{ formatDate(vote.deadline) }}
        </div>
      </div>
      <div class="d-flex gap-2 align-items-center">
        <StatusBadge :status="vote.status" :label="vote.statusLabel || vote.status" />
        <button v-if="canClose" class="btn btn-sm btn-outline-primary" @click="close">结束并计票</button>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-8">
        <div class="card">
          <div class="card-header"><i class="bi bi-ui-checks"></i>选项</div>
          <div class="card-body">
            <p v-if="vote.description" class="small muted">{{ vote.description }}</p>

            <div v-for="option in vote.options" :key="option.id" class="border rounded p-3 mb-2">
              <div class="d-flex justify-content-between align-items-center">
                <label class="d-flex align-items-center gap-2 mb-0">
                  <input v-if="vote.canVote" type="radio" :value="option.id" v-model="selected" />
                  <span>{{ option.text }}</span>
                </label>
                <span class="small text-secondary">{{ option.count || 0 }} 票</span>
              </div>
              <div class="progress mt-2" style="height: 6px">
                <div class="progress-bar" :style="{ width: (totalCast ? ((option.count || 0) / totalCast * 100) : 0) + '%' }"></div>
              </div>
            </div>

            <div v-if="vote.canVote" class="mt-3">
              <button class="btn btn-primary" :disabled="!selected || busy" @click="cast">投票</button>
              <span class="small muted ms-2">{{ vote.isAnonymous ? '匿名投票，系统不公开投票人身份。' : '实名记入表决记录，截止前不可改投。' }}</span>
            </div>
            <div v-else-if="hasVoted" class="alert alert-light border small mt-3 mb-0">
              您已投出选票，不可重复投票。
            </div>
            <div v-else-if="vote.status === 'Active'" class="alert alert-light border small mt-3 mb-0">
              您不在本次表决的投票范围之内。
            </div>

            <div v-if="vote.resultSummary" class="alert alert-secondary mt-3 mb-0 small">
              <strong>计票结果：</strong>{{ vote.resultSummary }}
            </div>
          </div>
        </div>
      </div>

      <div class="col-lg-4">
        <div class="card">
          <div class="card-header"><i class="bi bi-bar-chart"></i>计票</div>
          <div class="card-body small">
            <div class="d-flex justify-content-between py-1"><span>应投票人数</span><strong>{{ vote.eligibleCount ?? vote.totalEligible ?? '—' }}</strong></div>
            <div class="d-flex justify-content-between py-1"><span>已投票</span><strong>{{ totalCast }}</strong></div>
            <div class="d-flex justify-content-between py-1"><span>投票率</span><strong>{{ turnout ? (turnout * 100).toFixed(1) + '%' : '—' }}</strong></div>
            <div class="d-flex justify-content-between py-1 border-top mt-2 pt-2"><span>通过所需</span><strong>{{ thresholdLabels[vote.threshold] || vote.threshold }}</strong></div>
            <div class="d-flex justify-content-between py-1"><span>法定人数</span><strong>{{ vote.quorumRatio ? (vote.quorumRatio * 100) + '%' : '—' }}</strong></div>
          </div>
        </div>
        <div class="card mt-3">
          <div class="card-header"><i class="bi bi-clock"></i>流程</div>
          <div class="card-body small muted">
            发起 {{ formatDate(vote.createdAt) }}<br />
            <span v-if="vote.closedAt">结束 {{ formatDate(vote.closedAt) }}</span>
            <span v-else>尚未结束</span>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

