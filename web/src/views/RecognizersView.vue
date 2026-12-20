<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { adminApi } from '@/api'
import { ApiError, errorMessage } from '@/api/http'
import type { RecognizerInfoInput, RecognizerSummary } from '@/api/types'
import Modal from '@/components/Modal.vue'
import { useAppStore } from '@/stores/app'
import { formatDate } from '@/utils/format'

const app = useAppStore()
const router = useRouter()
const list = ref<RecognizerSummary[]>([])
const loading = ref(true)
const creating = ref<RecognizerInfoInput | null>(null)
const errors = ref<Record<string, string[]>>({})

async function load() {
  loading.value = true
  try {
    list.value = await adminApi.recognizers()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    loading.value = false
  }
}
onMounted(load)

function openCreate() {
  errors.value = {}
  creating.value = { code: '', name: '', description: null, isEnabled: true }
}

async function create() {
  if (!creating.value) return
  try {
    const r = await adminApi.createRecognizer(creating.value)
    creating.value = null
    router.push(`/recognizers/${r.id}`)
  } catch (e) {
    if (e instanceof ApiError) errors.value = e.errors
    app.toast(errorMessage(e), 'error')
  }
}
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>辨識設定</h1>
        <div class="sub">每個辨識設定有一個呼叫代碼、提示詞、參數、輸出結構與模型清單。編輯在草稿上進行，發佈後才對呼叫端生效。</div>
      </div>
      <div class="actions">
        <button class="btn primary" @click="openCreate">＋ 新增辨識設定</button>
      </div>
    </div>

    <div class="card">
      <table class="table">
        <thead><tr><th>呼叫代碼</th><th>名稱</th><th>對外版本</th><th>草稿</th><th>狀態</th><th>更新</th></tr></thead>
        <tbody>
          <tr v-for="r in list" :key="r.id" class="clickable" @click="router.push(`/recognizers/${r.id}`)">
            <td><code>{{ r.code }}</code></td>
            <td>
              <strong>{{ r.name }}</strong>
              <div v-if="r.description" class="faint small sub-text">{{ r.description }}</div>
            </td>
            <td>
              <span v-if="r.publishedVersion" class="badge ok">v{{ r.publishedVersion }}</span>
              <span v-else class="badge warn">尚未發佈</span>
            </td>
            <td><span v-if="r.hasDraft" class="badge info">v{{ r.latestVersion }} 草稿</span></td>
            <td><span class="badge" :class="r.isEnabled ? 'ok' : ''">{{ r.isEnabled ? '啟用' : '停用' }}</span></td>
            <td class="small muted">{{ formatDate(r.updatedAt) }}</td>
          </tr>
          <tr v-if="!loading && list.length === 0"><td colspan="6" class="empty">還沒有辨識設定。</td></tr>
        </tbody>
      </table>
    </div>

    <Modal v-if="creating" title="新增辨識設定" @close="creating = null">
      <div class="field">
        <label>呼叫代碼</label>
        <input v-model="creating.code" class="mono" placeholder="例如 invoice、id-card" />
        <span class="hint">呼叫端以 POST /api/v1/recognize/{代碼} 呼叫。小寫英數、- 與 _。</span>
        <span v-if="errors.code" class="error">{{ errors.code[0] }}</span>
      </div>
      <div class="field">
        <label>名稱</label>
        <input v-model="creating.name" placeholder="例如 發票辨識" />
        <span v-if="errors.name" class="error">{{ errors.name[0] }}</span>
      </div>
      <div class="field">
        <label>說明</label>
        <textarea v-model="creating.description" rows="2"></textarea>
      </div>
      <template #footer>
        <button class="btn" @click="creating = null">取消</button>
        <button class="btn primary" @click="create">建立並編輯</button>
      </template>
    </Modal>
  </div>
</template>
