<script setup>
import { computed, ref } from 'vue'
import { api, formatDate, money } from '../api'

const props = defineProps({ matter: { type: Object, required: true } })
const emit = defineEmits(['changed'])
const kinds = { Review: '收费复核', Relief: '经济困难减免', Refund: '原路退费' }
const states = { Pending: '待决定', Approved: '已同意', Rejected: '已驳回' }
const kind = ref('Review')
const amount = ref('')
const text = ref('')
const voucher = ref('')
const busy = ref(false)
const error = ref('')
const records = computed(() => props.matter.feeCases || [])
const pending = computed(() => records.value.find(f => f.status === 'Pending'))
const refunded = computed(() => records.value.filter(f => f.kind === 'Refund' && f.status === 'Approved')
  .reduce((sum, f) => sum + f.amountCents, 0))
const manual = computed(() => pending.value?.kind === 'Refund' && props.matter.charge?.method === 'manual')

async function submit(approve) {
  if (busy.value) return
  const matter = props.matter
  const decision = pending.value
  const reason = text.value.trim()
  if (!reason) { error.value = '请填写理由。'; return }
  const url = `/matters/${matter.id}/fee-cases`
  let request
  if (decision) {
    if (!matter.canDecideFee || typeof approve !== 'boolean') return
    if (approve && manual.value && !voucher.value.trim()) { error.value = '请先核对实际线下退款，再填写凭证号。'; return }
    const label = `${kinds[decision.kind]} ${decision.amountCents ? money(decision.amountCents / 100) + ' 元' : ''}`
    if (!confirm(`确认${approve ? '同意' : '驳回'}${label}？决定将留档，不可重复办理。`)) return
    request = { approve, decision: reason, voucher: manual.value && approve ? voucher.value.trim() : null }
  } else {
    if (!matter.canRequestFee) return
    // 逐位解析为分，避免浮点运算产生一分误差，最终以上游原收款及历史退费为准。
    const parts = /^(\d{1,7})(?:\.(\d{1,2}))?$/.exec(amount.value.trim())
    const cents = kind.value !== 'Review' && parts ? Number(parts[1]) * 100 + Number((parts[2] || '').padEnd(2, '0')) : 0
    if (kind.value !== 'Review' && (!cents || cents > matter.charge.amountCents - refunded.value)) {
      error.value = '金额必须大于零、不超过剩余金额，最多两位小数。'; return
    }
    request = { kind: kind.value, amountCents: cents, reason }
  }
  error.value = ''
  busy.value = true
  try {
    await api.post(decision ? `${url}/${decision.id}/decide` : url, request)
    text.value = voucher.value = amount.value = ''
    kind.value = 'Review'
    emit('changed')
  } catch (e) { error.value = e.message } finally { busy.value = false }
}
</script>

<template>
  <section v-if="matter.canRequestFee || records.length" class="card mb-3">
    <div class="card-header">收费复核、减免与退费</div>
    <div class="card-body small">
      <div v-if="refunded" class="mb-2">已退 {{ money(refunded / 100) }} 元 · 实收净额 {{ money((matter.charge.amountCents - refunded) / 100) }} 元</div>
      <article v-for="f in records" :key="f.id" class="mb-2 border-bottom pb-2 text-break">
        <strong>#{{ f.id }} {{ kinds[f.kind] }} {{ f.amountCents ? money(f.amountCents / 100) + ' 元' : '' }}</strong> · {{ states[f.status] }}
        <div>{{ f.reason }}</div>
        <div v-if="f.decision">决定：{{ f.decision }} · {{ formatDate(f.decidedAt) }} <span v-if="f.voucher">凭证 {{ f.voucher }}</span></div>
        <div v-else :class="Date.parse(f.dueAt) < Date.now() ? 'text-danger' : 'muted'">办理期限 {{ formatDate(f.dueAt) }} · 处理期间暂缓缴费和办结</div>
      </article>
      <form v-if="matter.canRequestFee || matter.canDecideFee" class="no-print d-grid gap-2" @submit.prevent="submit()">
        <template v-if="!pending">
          <select v-model="kind" class="form-select form-select-sm" aria-label="申请类别">
            <option value="Review">收费复核</option>
            <option v-if="matter.feeStatus === 'Unpaid'" value="Relief">经济困难减免</option>
            <option v-if="matter.feeStatus === 'Paid' && refunded < matter.charge.amountCents" value="Refund">原路退费</option>
          </select>
          <input v-if="kind !== 'Review'" v-model="amount" class="form-control form-control-sm" inputmode="decimal" aria-label="申请金额（元）" placeholder="申请金额（元），可部分申请" />
        </template>
        <textarea v-model="text" maxlength="500" class="form-control form-control-sm" :placeholder="pending ? '决定理由（必填）' : '申请理由（必填），勿填写卡密'" />
        <input v-if="manual" v-model="voucher" maxlength="56" class="form-control form-control-sm" placeholder="同意时填写线下退款凭证号" />
        <div v-if="error" role="alert" class="text-danger">{{ error }}</div>
        <div v-if="pending" class="d-flex gap-2">
          <button type="button" class="btn btn-sm btn-primary" :disabled="busy" @click="submit(true)">同意并办理</button>
          <button type="button" class="btn btn-sm btn-outline-danger" :disabled="busy" @click="submit(false)">驳回</button>
        </div>
        <button v-else class="btn btn-sm btn-outline-primary" :disabled="busy">提交申请</button>
      </form>
    </div>
  </section>
</template>
