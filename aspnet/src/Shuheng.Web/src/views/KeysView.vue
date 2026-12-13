<script setup>
// ─────────────────────────────────────────────────────────────
// 文件：KeysView.vue
// 说明：OpenPGP 密钥页。上传公钥、寄存加密私钥、发起挑战签名并验证；公钥与私钥指纹必须一致，删除公钥前必须先删除配套私钥。
// 维护：修改交互或接口契约时，请同步 router.js、api.js 与对应接口测试。
// ─────────────────────────────────────────────────────────────
import { onMounted, reactive, ref } from 'vue'
import { api, formatDate } from '../api'
import { session } from '../store'

const keys = ref([])
const error = ref('')
const notice = ref('')
const publicKey = ref('')
const privateKey = ref('')
const passphrase = ref('')
const challenge = ref(null)
const signature = ref('')
const busy = ref(false)
const orgUnits = ref([])
const orgUnitId = ref(null)
const orgPublicKey = ref('')

async function load() {
  try { keys.value = await api.get('/keys/mine') } catch (e) { error.value = e.message }
}

async function loadOrgUnits() {
  if (!session.user?.isAdmin) return
  try { orgUnits.value = await api.get('/org-units') } catch { /* 非管理员不展示机关公钥 */ }
}

async function uploadOrgPublic() {
  if (!orgUnitId.value || !orgPublicKey.value) return
  busy.value = true
  try {
    const result = await api.post(`/keys/org/${orgUnitId.value}`, { armoredKey: orgPublicKey.value })
    notice.value = `机关公钥已登记：${result.fingerprint}`
    orgPublicKey.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function uploadPublic() {
  busy.value = true
  try {
    const result = await api.post('/keys/public', { armoredKey: publicKey.value })
    notice.value = `公钥已登记：${result.fingerprint}`
    publicKey.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function uploadPrivate() {
  busy.value = true
  try {
    const result = await api.post('/keys/private', { armoredKey: privateKey.value, passphrase: passphrase.value })
    notice.value = `私钥已以 AES-256-GCM 加密寄存（指纹 ${result.fingerprint}）。`
    privateKey.value = ''
    passphrase.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function remove(key) {
  if (!confirm('确认删除该密钥？')) return
  try {
    await api.del(`/keys/${key.id}`)
    await load()
  } catch (e) { error.value = e.message }
}

async function startChallenge() {
  try {
    challenge.value = await api.post('/keys/challenge')
    notice.value = '质询已生成，请以私钥对随机数作分离签名。'
  } catch (e) { error.value = e.message }
}

async function signChallenge() {
  busy.value = true
  try {
    const result = await api.post('/keys/sign', { payload: challenge.value.value, passphrase: passphrase.value })
    signature.value = result.signature
    notice.value = '已用寄存私钥生成签名，请点击“验签”完成质询。'
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

async function verify() {
  busy.value = true
  try {
    await api.post('/keys/challenge/verify', { challengeId: challenge.value.id, signature })
    notice.value = '签名校验通过，公钥归属已确认。'
    challenge.value = null
    signature.value = ''
    await load()
  } catch (e) { error.value = e.message } finally { busy.value = false }
}

onMounted(async () => { await load(); await loadOrgUnits() })
</script>

<template>
  <div v-if="error" class="alert alert-danger py-2 small">{{ error }}</div>
  <div v-if="notice" class="alert alert-success py-2 small">{{ notice }}</div>

  <div class="row g-3">
    <div class="col-lg-7">
      <div class="card mb-3">
        <div class="card-header"><i class="bi bi-key"></i>我的密钥</div>
        <div class="table-responsive">
          <table class="table mb-0 align-middle">
            <thead><tr><th>类型</th><th>指纹</th><th>KeyId</th><th>登记</th><th class="text-end"></th></tr></thead>
            <tbody>
              <tr v-for="key in keys" :key="key.id">
                <td><span class="badge badge-soft">{{ key.keyType === 'Public' ? '公钥' : '私钥' }}</span></td>
                <td class="mono small">{{ key.fingerprint }}</td>
                <td class="mono small">{{ key.keyId || '—' }}</td>
                <td class="small text-secondary">{{ formatDate(key.createdAt, false) }}</td>
                <td class="text-end"><button class="btn btn-sm btn-link text-danger" @click="remove(key)">删除</button></td>
              </tr>
              <tr v-if="!keys.length"><td colspan="5" class="empty"><i class="bi bi-key"></i>尚未登记密钥</td></tr>
            </tbody>
          </table>
        </div>
      </div>

      <div class="card mb-3">
        <div class="card-header">登记公钥</div>
        <div class="card-body">
          <textarea v-model="publicKey" class="form-control mono" rows="5" placeholder="-----BEGIN PGP PUBLIC KEY BLOCK-----"></textarea>
          <button class="btn btn-sm btn-primary mt-2" :disabled="busy || !publicKey" @click="uploadPublic">登记</button>
        </div>
      </div>

      <div v-if="session.user?.isAdmin" class="card mb-3">
        <div class="card-header">登记机关公钥</div>
        <div class="card-body">
          <select v-model="orgUnitId" class="form-select form-select-sm mb-2">
            <option :value="null">选择机关</option>
            <option v-for="u in orgUnits" :key="u.id" :value="u.id">{{ u.name }}（{{ u.code }}）</option>
          </select>
          <textarea v-model="orgPublicKey" class="form-control mono" rows="4" placeholder="-----BEGIN PGP PUBLIC KEY BLOCK-----"></textarea>
          <button class="btn btn-sm btn-primary mt-2" :disabled="busy || !orgUnitId || !orgPublicKey" @click="uploadOrgPublic">登记机关公钥</button>
        </div>
      </div>

      <div class="card">
        <div class="card-header">加密寄存私钥</div>
        <div class="card-body">
          <textarea v-model="privateKey" class="form-control mono" rows="5" placeholder="-----BEGIN PGP PRIVATE KEY BLOCK-----"></textarea>
          <input v-model="passphrase" class="form-control form-control-sm mt-2" placeholder="私钥口令（如有）" />
          <button class="btn btn-sm btn-primary mt-2" :disabled="busy || !privateKey" @click="uploadPrivate">寄存</button>
          <div class="small muted mt-2">私钥以 AES-256-GCM 加密后入库，仅用于本人签名；管理员亦不可见明文。</div>
        </div>
      </div>
    </div>

    <div class="col-lg-5">
      <div class="card">
        <div class="card-header"><i class="bi bi-fingerprint"></i>公钥质询</div>
        <div class="card-body">
          <p class="small muted">
            质询为一次性随机数。以私钥对其作分离签名（detached signature）并回传，平台以所登记公钥验签，即可证明密钥归属。
          </p>
          <button class="btn btn-sm btn-outline-primary" @click="startChallenge">发起质询</button>

          <div v-if="challenge" class="mt-3">
            <div class="alert alert-light border small">
              待签名内容：<span class="mono">{{ challenge.value }}</span><br />
              有效至 {{ formatDate(challenge.expiresAt) }}
            </div>
            <textarea v-model="signature" class="form-control mono" rows="5" placeholder="-----BEGIN PGP SIGNATURE-----"></textarea>
            <input v-model="passphrase" class="form-control form-control-sm mt-2" placeholder="私钥口令（如已随私钥寄存可留空）" />
            <div class="d-flex gap-2 mt-2">
              <button class="btn btn-sm btn-outline-primary" :disabled="busy" @click="signChallenge">用寄存私钥签名</button>
              <button class="btn btn-sm btn-primary" :disabled="busy || !signature" @click="verify">验签</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

