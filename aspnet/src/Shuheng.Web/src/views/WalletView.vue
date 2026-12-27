<script setup>
// 钱包只办理本人兑换与查询。能否发卡取自服务端的有效任职判断，不靠前端猜测职务。
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { onBeforeRouteLeave, useRoute } from 'vue-router'
import { api, formatDate, money } from '../api'
import Pagination from '../components/Pagination.vue'

const route = useRoute()
const matterId = computed(() => {
  const id = route.query.matter
  return typeof id === 'string' && /^[1-9]\d*$/.test(id) ? id : null
})
const account = ref(null)
const tab = ref('entries')
const ledger = ref(null)
const code = ref('')
const form = ref({ amount: null, count: 1, validDays: 365 })
const pending = ref(null)
const cardFilter = ref({ batch: '', status: '' })
const issued = ref(null)
const busy = ref(false)
const error = ref('')
const notice = ref('')
const statuses = { Available: '可兑换', Redeemed: '已兑换', Voided: '已作废', Expired: '已过期' }
// 接口中的余额和流水均为整数分。仅在展示时换算，不在浏览器累加余额。
const yuan = cents => `${money(cents / 100)} 元`
const codes = computed(() => issued.value?.cards.map(card => `#${card.id}\t${card.code}`).join('\n'))
const PENDING_KEY = 'shuheng.wallet.pending'

// 断网或误刷新时只在会话存储中保留批次请求信息，用于幂等重试原批次；
// 卡密明文绝不写入浏览器存储、URL 或日志。
function setPending(value) {
  pending.value = value
  try {
    if (value) sessionStorage.setItem(PENDING_KEY, JSON.stringify(value))
    else sessionStorage.removeItem(PENDING_KEY)
  } catch {
    // 浏览器禁用会话存储时退化为仅内存保存，不影响正常发卡。
  }
}

function restorePending() {
  try {
    const raw = sessionStorage.getItem(PENDING_KEY)
    if (!raw) return
    const data = JSON.parse(raw)
    const requestId = typeof data?.requestId === 'string' ? data.requestId.toLowerCase() : ''
    const valid = /^[a-f\d]{32}$/.test(requestId) &&
      Number.isInteger(data?.count) && data.count >= 1 && data.count <= 100 &&
      Number.isInteger(data?.validDays) && data.validDays >= 1 && data.validDays <= 3650 &&
      Number.isFinite(data?.amount) && data.amount >= 0.01 && data.amount <= 1000000
    if (valid) pending.value = { amount: data.amount, count: data.count, validDays: data.validDays, requestId }
    else sessionStorage.removeItem(PENDING_KEY)
  } catch {
    try { sessionStorage.removeItem(PENDING_KEY) } catch { /* 忽略存储异常 */ }
  }
}

async function run(work) {
  if (busy.value) return
  busy.value = true
  error.value = notice.value = ''
  try {
    await work()
  } catch (e) {
    // 写操作成功后，读取流水失败不能提示用户重新提交。
    error.value = notice.value ? `台账刷新失败：${e.message}` : e.message
  } finally {
    busy.value = false
  }
}

async function list(name, page = 1) {
  const params = { page, pageSize: 20 }
  if (name === 'cards') {
    const batch = cardFilter.value.batch.trim().toLowerCase()
    if (batch) params.batch = batch
    if (cardFilter.value.status) params.status = cardFilter.value.status
  }
  const data = await api.get(`/wallet/${name}`, params, { noToast: true })
  tab.value = name
  ledger.value = data
}

function refresh() {
  run(async () => {
    account.value = await api.get('/wallet', null, { noToast: true })
    if (!account.value.canIssue) tab.value = 'entries'
    else if (pending.value) tab.value = 'cards'
    ledger.value = null
    await list(tab.value)
  })
}

function redeem() {
  run(async () => {
    const clean = code.value.trim().replaceAll('-', '')
    if (!/^[a-f\d]{32}$/i.test(clean)) throw new Error('请输入完整的 32 位卡密，可保留分隔横线。')
    const result = await api.post('/wallet/redeem', { code: clean }, { noToast: true })
    code.value = ''
    account.value.balanceCents = result.balanceCents
    notice.value = `已充值 ${yuan(result.amountCents)}。`
    ledger.value = null
    await list('entries')
  })
}

function issue() {
  if (issued.value || busy.value) return
  const data = pending.value || form.value
  if (!confirm(`确认发行 ${data.count} 张面值 ${money(data.amount)} 元的充值卡，有效期 ${data.validDays} 天？`)) return
  run(async () => {
    // 同一批次的重试必须沿用原参数和批次号。网络中断可能发生在服务端已提交之后。
    if (!pending.value) {
      const bytes = crypto.getRandomValues(new Uint8Array(16))
      const requestId = Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('')
      setPending({ ...form.value, requestId })
    }
    const batch = await api.post('/wallet/cards', pending.value, { noToast: true })
    if (batch?.batchId !== pending.value.requestId || !Array.isArray(batch.cards) ||
        batch.cards.length !== pending.value.count || batch.cards.some(card => !card?.code)) {
      throw new Error('发卡回执不完整，请按批次核对台账。')
    }
    issued.value = batch
    setPending(null)
    cardFilter.value = { batch: '', status: '' }
    notice.value = `已发行 ${issued.value.cards.length} 张充值卡。请立即保存本批卡密。`
    ledger.value = null
    await list('cards')
  })
}

function voidCard(card) {
  if (!confirm(`确定作废卡号 #${card.id}（${yuan(card.amountCents)}）？作废后无法恢复。`)) return
  run(async () => {
    await api.post(`/wallet/cards/${card.id}/void`, {}, { noToast: true })
    notice.value = `卡号 #${card.id} 已作废。`
    const page = ledger.value.page
    // 若当前页最后一张卡被筛掉或作废，自动退回上一页，避免停在空页。
    const nextPage = ledger.value.items.length === 1 && page > 1 ? page - 1 : page
    ledger.value = null
    await list('cards', nextPage)
  })
}

// 卡密明文只存在于本次发卡响应和当前组件，不放入 URL、浏览器存储、日志或通知。
function clearBatch() {
  const prompt = issued.value ? '确认卡密已妥善保存？清除后不可重取。' : '已按批次号核对台账？开启新批次可能重复发卡。'
  if (!confirm(prompt)) return
  issued.value = null
  setPending(null)
  error.value = notice.value = ''
}
onBeforeRouteLeave(to => {
  if (to.meta.public) return true
  if (busy.value && pending.value) return false
  if (pending.value) return confirm('本次发卡结果尚未确认，离开前请记下批次号。确定离开？')
  if (issued.value) return confirm('离开后本批卡密无法再次查看，确认已保存？')
})
function beforeUnload(event) {
  if (!issued.value && !pending.value) return
  event.preventDefault()
  event.returnValue = true
}
onMounted(() => {
  window.addEventListener('beforeunload', beforeUnload)
  restorePending()
  refresh()
})
onUnmounted(() => window.removeEventListener('beforeunload', beforeUnload))
</script>

<template>
  <div class="d-flex align-items-center flex-wrap gap-2 mb-3">
    <h5 class="mb-0 me-auto">可用余额　<strong>{{ account ? yuan(account.balanceCents) : '—' }}</strong></h5>
    <RouterLink :to="{ name: 'charter', query: { chapter: 42 } }">收费条款与履办</RouterLink>
    <RouterLink v-if="matterId" :to="{ name: 'matter-detail', params: { id: matterId } }">返回事项 #{{ matterId }} 缴费</RouterLink>
    <RouterLink v-else to="/matters">事项中心</RouterLink>
    <button class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="refresh">{{ busy ? '处理中…' : '刷新' }}</button>
  </div>
  <div v-if="notice" class="alert alert-success" role="status">{{ notice }}</div>
  <div v-if="error" class="alert alert-danger" role="alert">{{ error }}</div>

  <template v-if="account">
    <form class="card p-3 mb-3 no-print" autocomplete="off" @submit.prevent="redeem">
      <label for="card-code" class="fw-semibold mb-2">卡密充值</label>
      <div class="input-group">
        <input id="card-code" v-model="code" type="password" class="form-control mono" placeholder="输入或粘贴充值卡密" maxlength="80" autocomplete="one-time-code" :disabled="busy" required>
        <button class="btn btn-primary" :disabled="busy || !code.trim()">兑换到本人钱包</button>
      </div>
      <small class="muted mt-2">每张卡限用一次。充值后请在事项详情中确认缴费，不会自动扣款。</small>
    </form>

    <div class="d-flex gap-2 mb-3" v-if="account.canIssue">
      <button class="btn btn-sm" :class="tab === 'entries' ? 'btn-primary' : 'btn-outline-secondary'" :disabled="busy" @click="run(() => list('entries'))">个人流水</button>
      <button class="btn btn-sm" :class="tab === 'cards' ? 'btn-primary' : 'btn-outline-secondary'" :disabled="busy" @click="run(() => list('cards'))">发卡与台账</button>
    </div>

    <div v-if="issued" class="card p-3 mb-3 no-print">
      <strong>卡密仅显示本次，请立即通过受控渠道保存和分发</strong>
      <small class="text-break my-2">批次 {{ issued.batchId }} · 每张 {{ yuan(issued.amountCents) }} · 到期 {{ formatDate(issued.expiresAt) }}</small>
      <textarea class="form-control mono" aria-label="本批卡号与卡密" :value="codes" :rows="Math.min(issued.cards.length, 8)" readonly spellcheck="false" autocomplete="off"></textarea>
      <button class="btn btn-sm btn-outline-danger mt-2 align-self-start" :disabled="busy" @click="clearBatch">已保存，清除明文</button>
    </div>
    <form v-else-if="tab === 'cards' && account.canIssue" class="card p-3 mb-3 no-print" @submit.prevent="issue">
      <fieldset class="row g-2 align-items-end" :disabled="busy || !!pending">
        <label class="col-sm-4">面值（元）<input v-model.number="form.amount" type="number" class="form-control mt-1" required min="0.01" max="1000000" step="0.01"></label>
        <label class="col-sm-4">数量（张）<input v-model.number="form.count" type="number" class="form-control mt-1" required min="1" max="100"></label>
        <label class="col-sm-4">有效期（天）<input v-model.number="form.validDays" type="number" class="form-control mt-1" required min="1" max="3650"></label>
      </fieldset>
      <div v-if="pending && !busy" class="alert alert-warning my-2 text-break">
        未收到可用卡密，请先核对台账中的批次 {{ pending.requestId }}。已发行的卡密不可重取，若遗失请先作废。
      </div>
      <div class="d-flex gap-2 mt-2">
        <button class="btn btn-sm btn-primary" :disabled="busy">{{ pending ? '重试原批次' : '发行充值卡' }}</button>
        <button v-if="pending" type="button" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="clearBatch">已核对，开始新批次</button>
      </div>
    </form>

    <section v-if="ledger" class="card p-3">
      <h6 class="d-flex flex-wrap align-items-center gap-2 mb-2">
        <span>{{ tab === 'cards' ? '充值卡台账' : '个人流水' }}</span>
        <small v-if="tab === 'cards' && ledger.counts" class="muted fw-normal">
          全部卡密：可兑换 {{ ledger.counts.available }} · 已兑换 {{ ledger.counts.redeemed }} · 已作废 {{ ledger.counts.voided }} · 已过期 {{ ledger.counts.expired }}
        </small>
      </h6>
      <form v-if="tab === 'cards'" class="row g-2 align-items-end mb-3 no-print" @submit.prevent="run(() => list('cards'))">
        <label class="col-sm-5">批次号（支持前 4 位以上前缀）
          <input v-model.trim="cardFilter.batch" class="form-control form-control-sm mono mt-1" maxlength="32" placeholder="输入完整批次号或前缀" autocomplete="off">
        </label>
        <label class="col-sm-3">状态
          <select v-model="cardFilter.status" class="form-select form-select-sm mt-1">
            <option value="">全部状态</option>
            <option v-for="(label, key) in statuses" :key="key" :value="key">{{ label }}</option>
          </select>
        </label>
        <div class="col-sm-4 d-flex gap-2">
          <button class="btn btn-sm btn-primary" :disabled="busy">筛选</button>
          <button type="button" class="btn btn-sm btn-outline-secondary" :disabled="busy" @click="cardFilter.batch = ''; cardFilter.status = ''; run(() => list('cards'))">重置</button>
        </div>
      </form>
      <div v-if="!ledger.items.length" class="py-4 text-center muted">暂无记录</div>
      <div v-else class="table-responsive">
        <table v-if="tab === 'entries'" class="table table-sm align-middle text-nowrap mb-0">
          <thead><tr><th>时间</th><th>业务</th><th>变动</th><th>余额</th><th>票据号</th></tr></thead>
          <tbody><tr v-for="row in ledger.items" :key="row.id">
            <td>{{ formatDate(row.createdAt) }}</td>
            <td><RouterLink v-if="row.matterId" :to="`/matters/${row.matterId}`">{{ row.amountCents > 0 ? '原路退费' : '事项缴费' }} #{{ row.matterId }}</RouterLink><span v-else>充值卡 #{{ row.cardId }}</span></td>
            <td :class="row.amountCents > 0 ? 'text-success' : 'text-danger'">{{ row.amountCents > 0 ? '+' : '' }}{{ yuan(row.amountCents) }}</td>
            <td>{{ yuan(row.balanceCents) }}</td><td>{{ row.receiptNo || '—' }}</td>
          </tr></tbody>
        </table>
        <table v-else class="table table-sm align-middle text-nowrap mb-0">
          <thead><tr><th>卡号</th><th>面值</th><th>状态</th><th>到期时间</th><th>批次 / 发卡人</th><th>操作记录</th></tr></thead>
          <tbody><tr v-for="card in ledger.items" :key="card.id">
            <td>#{{ card.id }}</td><td>{{ yuan(card.amountCents) }}</td><td>{{ statuses[card.status] || card.status }}</td><td>{{ formatDate(card.expiresAt) }}</td>
            <td><small class="mono">{{ card.batchId }}</small><br>#{{ card.issuedById }} · {{ formatDate(card.createdAt) }}</td>
            <td>
              <button v-if="card.status === 'Available'" class="btn btn-sm btn-outline-danger no-print" :disabled="busy" @click="voidCard(card)">作废</button>
              <span v-else-if="card.redeemedAt">#{{ card.redeemedById }} · {{ formatDate(card.redeemedAt) }}</span>
              <span v-else-if="card.voidedAt">#{{ card.voidedById }} · {{ formatDate(card.voidedAt) }}</span>
              <span v-else>—</span>
            </td>
          </tr></tbody>
        </table>
      </div>
      <Pagination :page="ledger.page" :page-size="ledger.pageSize" :total="ledger.total" @change="page => run(() => list(tab, page))" />
    </section>
  </template>
</template>
