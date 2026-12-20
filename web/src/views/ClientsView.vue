<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { adminApi } from '@/api'
import { ApiError, errorMessage } from '@/api/http'
import type { Client, ClientInput, RecognizerSummary } from '@/api/types'
import Modal from '@/components/Modal.vue'
import { useAppStore } from '@/stores/app'
import { copyText, formatRelative } from '@/utils/format'

const app = useAppStore()
const list = ref<Client[]>([])
const recognizers = ref<RecognizerSummary[]>([])
const loading = ref(true)
const editing = ref<{ id: string | null; form: ClientInput } | null>(null)
const errors = ref<Record<string, string[]>>({})
const secret = ref<{ title: string; apiKey: string | null; callbackSecret: string | null } | null>(null)

async function load() {
  loading.value = true
  try {
    ;[list.value, recognizers.value] = await Promise.all([adminApi.clients(), adminApi.recognizers()])
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    loading.value = false
  }
}
onMounted(load)

function create() {
  errors.value = {}
  editing.value = {
    id: null,
    form: {
      name: '',
      description: null,
      isEnabled: true,
      allowedRecognizers: [],
      allowModelOverride: false,
      maxPendingJobs: 20,
      requestsPerMinute: 120,
      overflowMode: 'Reject',
      callbackUrl: null,
    },
  }
}

function edit(c: Client) {
  errors.value = {}
  editing.value = {
    id: c.id,
    form: {
      name: c.name,
      description: c.description,
      isEnabled: c.isEnabled,
      allowedRecognizers: [...c.allowedRecognizers],
      allowModelOverride: c.allowModelOverride,
      maxPendingJobs: c.maxPendingJobs,
      requestsPerMinute: c.requestsPerMinute,
      overflowMode: c.overflowMode,
      callbackUrl: c.callbackUrl,
    },
  }
}

async function save() {
  if (!editing.value) return
  errors.value = {}
  try {
    if (editing.value.id) {
      await adminApi.updateClient(editing.value.id, editing.value.form)
      app.toast('已儲存')
    } else {
      const r = await adminApi.createClient(editing.value.form)
      secret.value = { title: `已建立呼叫端「${r.client.name}」`, apiKey: r.apiKey, callbackSecret: r.callbackSecret }
    }
    editing.value = null
    await load()
  } catch (e) {
    if (e instanceof ApiError) errors.value = e.errors
    app.toast(errorMessage(e), 'error')
  }
}

async function regenerate(c: Client) {
  const ok = await app.ask({
    title: '重新產生 API 金鑰？',
    message: `「${c.name}」的舊金鑰會立即失效，呼叫端要改用新金鑰才能繼續呼叫。`,
    confirmText: '重新產生',
    danger: true,
  })
  if (!ok) return
  try {
    const r = await adminApi.regenerateKey(c.id)
    secret.value = { title: `「${c.name}」的新金鑰`, apiKey: r.apiKey, callbackSecret: null }
    await load()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function regenerateCallback(c: Client) {
  const ok = await app.ask({
    title: '重新產生通知簽章密鑰？',
    message: `「${c.name}」接收結果通知的系統需要改用新密鑰驗證簽章，否則會驗證失敗。`,
    confirmText: '重新產生',
    danger: true,
  })
  if (!ok) return
  try {
    const r = await adminApi.regenerateCallbackSecret(c.id)
    secret.value = { title: `「${c.name}」的通知簽章密鑰`, apiKey: null, callbackSecret: r.callbackSecret }
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function remove(c: Client) {
  const ok = await app.ask({
    title: '確認刪除呼叫端？',
    message: `將刪除呼叫端「${c.name}」，它的 API 金鑰會立即失效。已記錄的辨識紀錄會保留。`,
    confirmText: '刪除',
    danger: true,
  })
  if (!ok) return
  try {
    await adminApi.deleteClient(c.id)
    app.toast('已刪除')
    await load()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function copy(text: string | null) {
  if (text) app.toast((await copyText(text)) ? '已複製' : '無法複製', 'info')
}

function toggleRecognizer(code: string, on: boolean) {
  if (!editing.value) return
  const set = new Set(editing.value.form.allowedRecognizers)
  if (on) set.add(code)
  else set.delete(code)
  editing.value.form.allowedRecognizers = [...set]
}
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>呼叫端</h1>
        <div class="sub">每個呼叫端一把 API 金鑰，並各自設定可用的辨識、流量上限與超量時的處理方式。</div>
      </div>
      <div class="actions"><button class="btn primary" @click="create">＋ 新增呼叫端</button></div>
    </div>

    <div class="card">
      <table class="table">
        <thead>
          <tr><th>名稱</th><th>金鑰</th><th>可用辨識</th><th class="num">進行中上限</th><th class="num">每分鐘</th><th>超量時</th><th>結果通知</th><th>最後使用</th><th></th></tr>
        </thead>
        <tbody>
          <tr v-for="c in list" :key="c.id" class="clickable" @click="edit(c)">
            <td>
              <strong>{{ c.name }}</strong> <span v-if="!c.isEnabled" class="badge">停用</span>
              <div v-if="c.description" class="faint small sub-text">{{ c.description }}</div>
            </td>
            <td class="mono small">{{ c.keyPrefix }}…</td>
            <td class="small">{{ c.allowedRecognizers.length ? c.allowedRecognizers.join('、') : '全部' }}</td>
            <td class="num">{{ c.maxPendingJobs || '不限' }}</td>
            <td class="num">{{ c.requestsPerMinute || '不限' }}</td>
            <td><span class="badge" :class="c.overflowMode === 'Wait' ? 'info' : 'warn'">{{ c.overflowMode === 'Wait' ? '等候' : '拒絕' }}</span></td>
            <td class="small">{{ c.callbackUrl ? '✓' : '' }}</td>
            <td class="small muted">{{ formatRelative(c.lastUsedAt) }}</td>
            <td class="row" @click.stop>
              <button class="btn sm" @click="regenerate(c)">換金鑰</button>
              <button class="btn ghost sm danger" @click="remove(c)">刪除</button>
            </td>
          </tr>
          <tr v-if="!loading && list.length === 0"><td colspan="9" class="empty">還沒有呼叫端。</td></tr>
        </tbody>
      </table>
    </div>

    <Modal v-if="editing" :title="editing.id ? '編輯呼叫端' : '新增呼叫端'" width="640px" @close="editing = null">
      <div class="field">
        <label>名稱</label>
        <input v-model="editing.form.name" placeholder="例如 ERP、報帳系統" />
        <span v-if="errors.name" class="error">{{ errors.name[0] }}</span>
      </div>
      <div class="field">
        <label>說明</label>
        <input v-model="editing.form.description" />
      </div>

      <div class="field">
        <div class="label">可使用的辨識設定</div>
        <div class="chips">
          <label v-for="r in recognizers" :key="r.id" class="check">
            <input type="checkbox" :checked="editing.form.allowedRecognizers.includes(r.code)" @change="toggleRecognizer(r.code, ($event.target as HTMLInputElement).checked)" />
            <code>{{ r.code }}</code>
          </label>
        </div>
        <span class="hint">都不勾 = 全部允許（包含之後新增的）。</span>
      </div>

      <h3 style="margin: 8px 0 10px">流量控制</h3>
      <div class="grid grid-3" style="gap: 0 14px">
        <div class="field">
          <label>進行中工作上限</label>
          <input v-model.number="editing.form.maxPendingJobs" type="number" min="0" />
          <span class="hint">排隊 + 執行中；0 = 不限</span>
        </div>
        <div class="field">
          <label>每分鐘請求上限</label>
          <input v-model.number="editing.form.requestsPerMinute" type="number" min="0" />
          <span class="hint">0 = 不限</span>
        </div>
        <div class="field">
          <label>超過上限時</label>
          <select v-model="editing.form.overflowMode">
            <option value="Reject">立即拒絕（429）</option>
            <option value="Wait">等候空位</option>
          </select>
        </div>
      </div>
      <div class="notice" style="margin-bottom: 14px">
        <strong>拒絕</strong>：立即回 HTTP 429 與 Retry-After，適合會自己重試的批次程式。<br />
        <strong>等候</strong>：請求會停住，等佇列有空位（最多等「系統設定 → 排隊等候秒數」），適合不方便處理 429 的呼叫端。<br />
        每分鐘請求上限一律直接拒絕。
      </div>

      <div class="field">
        <label>結果通知網址（Webhook，選填）</label>
        <input v-model="editing.form.callbackUrl" placeholder="https://erp.example.com/hooks/visiongate" />
        <span class="hint">你的系統上用來「接收辨識結果」的網址：非同步工作完成後，VisionGate 會主動 POST 結果到這裡（帶 X-VisionGate-Signature 簽章）。這不是限制誰能呼叫 VisionGate；留空表示由呼叫端自行查詢結果。</span>
        <span v-if="errors.callbackUrl" class="error">{{ errors.callbackUrl[0] }}</span>
      </div>
      <label class="check"><input v-model="editing.form.allowModelOverride" type="checkbox" /> 允許呼叫端指定模型（model 欄位）</label><br />
      <label class="check" style="margin-top: 6px"><input v-model="editing.form.isEnabled" type="checkbox" /> 啟用</label>
      <template #footer>
        <button v-if="editing.id && editing.form.callbackUrl" class="btn" @click="regenerateCallback(list.find((c) => c.id === editing!.id)!)">重新產生簽章密鑰</button>
        <span class="spacer" />
        <button class="btn" @click="editing = null">取消</button>
        <button class="btn primary" @click="save">{{ editing.id ? '儲存' : '建立並產生金鑰' }}</button>
      </template>
    </Modal>

    <Modal v-if="secret" :title="secret.title" width="560px" @close="secret = null">
      <div class="notice warn" style="margin-bottom: 14px">請立即複製保存。關閉後無法再次查看，遺失只能重新產生。</div>
      <div v-if="secret.apiKey" class="field">
        <label>API 金鑰</label>
        <div class="row">
          <input :value="secret.apiKey" readonly class="mono" />
          <button class="btn" @click="copy(secret.apiKey)">複製</button>
        </div>
        <span class="hint">呼叫時放在 <code>X-Api-Key</code> 標頭，或 <code>Authorization: Bearer …</code>。</span>
      </div>
      <div v-if="secret.callbackSecret" class="field">
        <label>通知簽章密鑰</label>
        <div class="row">
          <input :value="secret.callbackSecret" readonly class="mono" />
          <button class="btn" @click="copy(secret.callbackSecret)">複製</button>
        </div>
      </div>
      <template #footer>
        <button class="btn primary" @click="secret = null">我已保存</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.chips {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 16px;
  padding: 8px 10px;
  border: 1px solid var(--border);
  border-radius: 6px;
  background: var(--panel-2);
}
</style>
