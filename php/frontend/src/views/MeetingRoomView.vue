<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：MeetingRoomView.vue
// 说明：会议室页。签到、发言、禁言、闭会和纪要；离开会议后不能继续发言，停权/封禁会员不能参会，闭会后普通参会人不能再发消息。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, formatDate } from '../api'
import { session } from '../store'
import StatusBadge from '../components/StatusBadge.vue'

const route = useRoute()
const meeting = ref(null)
const error = ref('')
const message = ref('')
const minutes = ref('')
const listEl = ref(null)
let timer = null
let lastId = 0

async function load(silent = false) {
  try {
    // 首轮取全量；之后只带 afterMessageId 做增量轮询，避免每次把全部发言重复拉回并重复插入。
    const data = await api.get(`/meetings/${route.params.id}`, lastId ? { afterMessageId: lastId } : {})
    if (lastId) {
      if (data.messages?.length) {
        meeting.value.messages.push(...data.messages)
      }
      meeting.value.status = data.status
      meeting.value.participants = data.participants
      meeting.value.canPost = data.canPost
      meeting.value.canHost = data.canHost
      if (data.joined !== undefined) meeting.value.joined = data.joined
      if (data.minutes !== undefined && meeting.value.status === 'Ended') minutes.value = data.minutes || ''
    } else {
      meeting.value = data
      meeting.value.messages = data.messages || []
      minutes.value = data.minutes || ''
      lastId = Math.max(0, ...meeting.value.messages.map((m) => m.id))
    }
    if (meeting.value.messages.length) lastId = Math.max(lastId, ...meeting.value.messages.map((m) => m.id))
    await scrollDown()
  } catch (e) { if (!silent) error.value = e.message }
}

async function scrollDown() {
  await nextTick()
  if (listEl.value) listEl.value.scrollTop = listEl.value.scrollHeight
}

async function join() {
  try { await api.post(`/meetings/${meeting.value.id}/join`); await load(true) } catch (e) { error.value = e.message }
}

async function leave() {
  if (!confirm('确认离开会议？离会后将不能再发言，可再次签到入场。')) return
  try { await api.post(`/meetings/${meeting.value.id}/leave`); await load(true) } catch (e) { error.value = e.message }
}

async function start() {
  try { await api.post(`/meetings/${meeting.value.id}/start`); await load(true) } catch (e) { error.value = e.message }
}

async function end() {
  if (!confirm('宣布闭会？闭会后不可再发言。')) return
  try {
    await api.post(`/meetings/${meeting.value.id}/end`, { minutes: minutes.value })
    await load(true)
  } catch (e) { error.value = e.message }
}

async function cancelMeeting() {
  if (!confirm('取消本次会议？取消后不可再签到或开会。')) return
  try {
    await api.post(`/meetings/${meeting.value.id}/cancel`)
    await load(true)
  } catch (e) { error.value = e.message }
}

async function saveMinutes() {
  try {
    await api.put(`/meetings/${meeting.value.id}/minutes`, { minutes: minutes.value })
    await load(true)
  } catch (e) { error.value = e.message }
}

async function toggleMute(participant) {
  try {
    await api.post(`/meetings/${meeting.value.id}/participants/${participant.memberId}/mute`, { muted: !participant.isMuted })
    await load(true)
  } catch (e) { error.value = e.message }
}

async function send() {
  if (!message.value.trim()) return
  try {
    // 这里只负责提交；是否已签到、是否被禁言、会议是否进行中由后端 canPost 与状态机最终裁决。
    await api.post(`/meetings/${meeting.value.id}/messages`, { content: message.value })
    message.value = ''
    await load(true)
  } catch (e) { error.value = e.message }
}

onMounted(async () => {
  await load()
  // 五秒增量轮询足以支撑会议发言；离开页面立即清理，避免路由切换后仍在后台请求。
  timer = setInterval(() => load(true), 5000)
})
onUnmounted(() => clearInterval(timer))
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>

  <div v-if="meeting">
    <div class="d-flex flex-wrap justify-content-between align-items-start mb-3">
      <div>
        <h4 class="mb-1">{{ meeting.title }}</h4>
        <div class="small muted">
          {{ meeting.orgUnit }} · 召集人 {{ meeting.host }} · {{ formatDate(meeting.scheduledAt) }}
        </div>
      </div>
      <div class="d-flex gap-2 align-items-center">
        <StatusBadge :status="meeting.status" :label="meeting.status === 'Active' ? '进行中' : meeting.status === 'Scheduled' ? '待召开' : meeting.status === 'Ended' ? '已结束' : '已取消'" />
        <button v-if="['Scheduled', 'Active'].includes(meeting.status) && !meeting.joined" class="btn btn-sm btn-outline-primary" @click="join">签到</button>
        <button v-if="['Scheduled', 'Active'].includes(meeting.status) && meeting.joined" class="btn btn-sm btn-outline-secondary" @click="leave">离会</button>
        <button v-if="meeting.canHost && meeting.status === 'Scheduled'" class="btn btn-sm btn-primary" @click="start">宣布开会</button>
        <button v-if="meeting.canHost && meeting.status === 'Scheduled'" class="btn btn-sm btn-outline-danger" @click="cancelMeeting">取消会议</button>
        <button v-if="meeting.canHost && meeting.status === 'Active'" class="btn btn-sm btn-outline-danger" @click="end">宣布闭会</button>
      </div>
    </div>

    <div class="row g-3">
      <div class="col-lg-8">
        <div class="card d-flex flex-column" style="height: 62vh">
          <div class="card-header"><i class="bi bi-chat-dots"></i>会议发言</div>
          <div ref="listEl" class="card-body overflow-auto flex-grow-1">
            <div v-for="item in meeting.messages" :key="item.id" class="mb-3">
              <div class="d-flex justify-content-between">
                <strong class="small">{{ item.by }}</strong>
                <span class="small text-secondary">{{ formatDate(item.createdAt) }}</span>
              </div>
              <div class="small" style="white-space: pre-wrap">{{ item.content }}</div>
            </div>
            <div v-if="!meeting.messages.length" class="empty"><i class="bi bi-mic"></i>尚无发言</div>
          </div>
          <div class="card-footer bg-white">
            <div v-if="meeting.canPost" class="d-flex gap-2">
              <input v-model="message" class="form-control form-control-sm" placeholder="发言…（回车发送）" @keyup.enter="send" />
              <button class="btn btn-sm btn-primary" @click="send">发送</button>
            </div>
            <div v-else-if="meeting.status === 'Active'" class="small muted">您已被禁言或尚未签到，暂不可发言。</div>
            <div v-else class="small muted">会议未在进行中，暂不可发言。</div>
          </div>
        </div>
      </div>

      <div class="col-lg-4">
        <div class="card mb-3">
          <div class="card-header">与会人员（{{ (meeting.participants || []).length }}）</div>
          <div class="card-body p-2" style="max-height: 220px; overflow: auto">
            <div v-for="p in meeting.participants" :key="p.id" class="d-flex justify-content-between align-items-center px-2 py-1 small">
              <span>{{ p.name }} <span v-if="p.isHost" class="badge badge-soft">召集</span><span v-if="p.isMuted" class="badge text-bg-secondary ms-1">禁言</span></span>
              <span class="d-flex align-items-center gap-2">
                <span class="text-secondary">{{ formatDate(p.joinedAt) }}</span>
                <button v-if="meeting.canHost && !p.isHost && ['Scheduled','Active'].includes(meeting.status)" class="btn btn-sm btn-link p-0" @click="toggleMute(p)">{{ p.isMuted ? '解除' : '禁言' }}</button>
              </span>
            </div>
          </div>
        </div>

        <div class="card">
          <div class="card-header">纪要</div>
          <div class="card-body">
            <div v-if="meeting.canHost && meeting.status === 'Ended'">
              <textarea v-model="minutes" class="form-control form-control-sm" rows="5" placeholder="录入会议纪要…"></textarea>
              <button class="btn btn-sm btn-outline-primary mt-2" @click="saveMinutes">保存纪要</button>
            </div>
            <div v-else class="small" style="white-space: pre-wrap">{{ meeting.minutes || (meeting.status === 'Ended' ? '尚无纪要' : '闭会后可录入纪要') }}</div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

