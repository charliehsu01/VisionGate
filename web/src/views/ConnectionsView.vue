<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { adminApi } from '@/api'
import { ApiError, errorMessage } from '@/api/http'
import type { Connection, ConnectionInput, ConnectionKind, ConnectionTestResult } from '@/api/types'
import Modal from '@/components/Modal.vue'
import { useAppStore } from '@/stores/app'
import { formatDate, formatMs, kindLabels, protocolLabels } from '@/utils/format'

const app = useAppStore()
const list = ref<Connection[]>([])
const loading = ref(true)
const editing = ref<{ id: string | null; form: ConnectionInput; hasKey: boolean; masked: string | null } | null>(null)
// 新增 Claude 連線時，順便建立預設模型（Claude 的模型 ID 是固定的，不像 Azure 要自己取部署名稱）
const claudeModels = [
  { id: 'claude-sonnet-5-5', label: 'Claude Sonnet 5.5（建議：準確度與速度平衡）', short: 'sonnet' },
  { id: 'claude-haiku-5-5', label: 'Claude Haiku 5.5（最快、最便宜）', short: 'haiku' },
  { id: 'claude-opus-5-5', label: 'Claude Opus 5.5（最強，較慢、較貴）', short: 'opus' },
]
const autoModels = ref<string[]>(['claude-sonnet-5-5'])
const errors = ref<Record<string, string[]>>({})
const saving = ref(false)
const testing = ref<string | null>(null)
const testResult = ref<{ title: string; result: ConnectionTestResult } | null>(null)
const formTest = ref<ConnectionTestResult | null>(null)

const templates: Record<ConnectionKind, { endpoint: string; hint: string }> = {
  AzureOpenAi: {
    endpoint: 'https://<資源名稱>.openai.azure.com',
    hint: 'Azure 入口網站 → Azure OpenAI 資源 →「金鑰與端點」。模型的「部署名稱 / 模型 ID」填 Azure 上的部署名稱。',
  },
  Foundry: {
    endpoint: 'https://<資源名稱>.services.ai.azure.com',
    hint: 'Foundry 入口網站 → 專案 → 總覽。OpenAI 系列與開源模型（GPT、Llama、DeepSeek…）選「OpenAI 相容」；Claude 選「Anthropic Messages」。',
  },
  Anthropic: {
    endpoint: 'https://api.anthropic.com',
    hint: '金鑰在 platform.claude.com → Settings → API keys（帳號需先購買 API 額度）。建立時可一併建立模型，不用再到「② 模型」頁設定。',
  },
}

async function load() {
  loading.value = true
  try {
    list.value = await adminApi.connections()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    loading.value = false
  }
}
onMounted(load)

function create(kind: ConnectionKind = 'AzureOpenAi') {
  errors.value = {}
  formTest.value = null
  autoModels.value = ['claude-sonnet-5-5']
  editing.value = {
    id: null,
    hasKey: false,
    masked: null,
    form: {
      name: '',
      kind,
      foundryProtocol: 'OpenAiChatCompletions',
      endpoint: kind === 'Anthropic' ? templates.Anthropic.endpoint : '',
      authMode: 'ApiKey',
      apiKey: '',
      apiVersion: null,
      tokenScope: null,
      timeoutSeconds: 180,
      isEnabled: true,
      notes: null,
    },
  }
}

function edit(c: Connection) {
  errors.value = {}
  formTest.value = null
  editing.value = {
    id: c.id,
    hasKey: c.hasApiKey,
    masked: c.apiKeyMasked,
    form: {
      name: c.name,
      kind: c.kind,
      foundryProtocol: c.foundryProtocol,
      endpoint: c.endpoint,
      authMode: c.authMode,
      apiKey: null,
      apiVersion: c.apiVersion,
      tokenScope: c.tokenScope,
      timeoutSeconds: c.timeoutSeconds,
      isEnabled: c.isEnabled,
      notes: c.notes,
    },
  }
}

const kind = computed(() => editing.value?.form.kind ?? 'AzureOpenAi')

async function save() {
  if (!editing.value) return
  saving.value = true
  errors.value = {}
  try {
    const form = { ...editing.value.form }
    // 編輯時金鑰欄位留空 = 不變更
    if (editing.value.id && !form.apiKey) form.apiKey = null
    const isNew = !editing.value.id
    const saved = await adminApi.saveConnection(editing.value.id, form)
    editing.value = null
    if (isNew && saved.kind === 'Anthropic' && autoModels.value.length) {
      const created = await createClaudeModels(saved.id, saved.name)
      app.toast(created.length ? `已儲存連線，並建立模型：${created.join('、')}` : '已儲存連線')
    } else {
      app.toast('已儲存連線')
    }
    await load()
  } catch (e) {
    if (e instanceof ApiError) errors.value = e.errors
    app.toast(errorMessage(e), 'error')
  } finally {
    saving.value = false
  }
}

async function createClaudeModels(connectionId: string, connectionName: string): Promise<string[]> {
  const existing = new Set((await adminApi.models()).map((m) => m.name))
  const created: string[] = []
  for (const id of autoModels.value) {
    const short = claudeModels.find((m) => m.id === id)?.short ?? id
    // 名稱要唯一：先用 claude-sonnet，已被使用就加上連線名稱
    let name = `claude-${short}`
    if (existing.has(name)) name = `${connectionName}-${short}`
    try {
      await adminApi.saveModel(null, {
        name,
        connectionId,
        modelName: id,
        temperature: null,
        maxOutputTokens: 8192,
        reasoningEffort: null,
        imageDetail: 'auto',
        pdfMode: 'Native',
        pdfDpi: 150,
        maxPdfPages: 20,
        maxImageEdge: 2048,
        maxConcurrency: 4,
        inputCostPerMillion: null,
        outputCostPerMillion: null,
        isEnabled: true,
        notes: '建立連線時自動建立',
      })
      existing.add(name)
      created.push(name)
    } catch (e) {
      app.toast(`建立模型 ${name} 失敗：${errorMessage(e)}`, 'error')
    }
  }
  return created
}

async function test(c: Connection) {
  testing.value = c.id
  try {
    testResult.value = { title: `測試連線：${c.name}`, result: await adminApi.testConnection(c.id) }
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    testing.value = null
  }
}

// 編輯視窗內：用表單上尚未儲存的內容測試
async function testForm() {
  if (!editing.value) return
  testing.value = 'form'
  formTest.value = null
  try {
    const form = { ...editing.value.form }
    if (!form.apiKey) form.apiKey = null
    formTest.value = await adminApi.testConnectionInput(editing.value.id, form)
  } catch (e) {
    if (e instanceof ApiError) errors.value = e.errors
    app.toast(errorMessage(e), 'error')
  } finally {
    testing.value = null
  }
}

async function remove(c: Connection) {
  if (!confirm(`確定刪除連線「${c.name}」？`)) return
  try {
    await adminApi.deleteConnection(c.id)
    app.toast('已刪除')
    await load()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>連線</h1>
        <div class="sub">模型服務的端點與認證。金鑰加密保存，畫面上只顯示末四碼。</div>
      </div>
      <div class="actions">
        <button class="btn" @click="create('AzureOpenAi')">＋ Azure OpenAI</button>
        <button class="btn" @click="create('Foundry')">＋ Foundry</button>
        <button class="btn" @click="create('Anthropic')">＋ Claude</button>
      </div>
    </div>

    <div class="card">
      <table class="table">
        <thead>
          <tr><th>名稱</th><th>種類</th><th>協定</th><th>端點</th><th>認證</th><th class="num">模型</th><th>狀態</th><th>更新</th><th></th></tr>
        </thead>
        <tbody>
          <tr v-for="c in list" :key="c.id" class="clickable" @click="edit(c)">
            <td><strong>{{ c.name }}</strong></td>
            <td>{{ kindLabels[c.kind] }}</td>
            <td><span class="badge">{{ protocolLabels[c.protocol] }}</span></td>
            <td class="small mono">{{ c.endpoint }}</td>
            <td class="small">
              <template v-if="c.authMode === 'EntraId'">Entra ID</template>
              <template v-else-if="c.hasApiKey && c.apiKeyMasked">{{ c.apiKeyMasked }}</template>
              <span v-else-if="c.hasApiKey" class="badge error" title="金鑰無法解密，請重新輸入">金鑰失效</span>
              <span v-else class="badge warn">未設定金鑰</span>
            </td>
            <td class="num">{{ c.modelCount }}</td>
            <td><span class="badge" :class="c.isEnabled ? 'ok' : ''">{{ c.isEnabled ? '啟用' : '停用' }}</span></td>
            <td class="small muted">{{ formatDate(c.updatedAt) }}</td>
            <td class="row" @click.stop>
              <button class="btn sm" :disabled="testing === c.id" @click="test(c)">{{ testing === c.id ? '測試中…' : '測試連線' }}</button>
              <button class="btn ghost sm danger" @click="remove(c)">刪除</button>
            </td>
          </tr>
          <tr v-if="!loading && list.length === 0">
            <td colspan="9" class="empty">還沒有連線。先新增 Azure OpenAI、Foundry 或 Claude 的連線，再到「模型」設定要使用的模型。</td>
          </tr>
        </tbody>
      </table>
    </div>

    <Modal v-if="editing" :title="editing.id ? '編輯連線' : `新增 ${kindLabels[kind]} 連線`" width="620px" @close="editing = null">
      <div class="notice" style="margin-bottom: 16px">{{ templates[kind].hint }}</div>
      <div class="grid grid-2" style="gap: 0 14px">
        <div class="field">
          <label>名稱</label>
          <input v-model="editing.form.name" placeholder="例如 azure-eastus" />
          <span v-if="errors.name" class="error">{{ errors.name[0] }}</span>
        </div>
        <div class="field">
          <label>種類</label>
          <select v-model="editing.form.kind">
            <option value="AzureOpenAi">Azure OpenAI</option>
            <option value="Foundry">Microsoft Foundry</option>
            <option value="Anthropic">Anthropic Claude</option>
          </select>
        </div>
      </div>
      <div class="field">
        <label>端點網址</label>
        <input v-model="editing.form.endpoint" :placeholder="templates[kind].endpoint" />
        <span class="hint">填資源根網址即可；貼上含 /openai/v1、/anthropic 的完整網址也會自動整理。</span>
        <span v-if="errors.endpoint" class="error">{{ errors.endpoint[0] }}</span>
      </div>
      <div v-if="kind === 'Foundry'" class="field">
        <label>協定</label>
        <select v-model="editing.form.foundryProtocol">
          <option value="OpenAiChatCompletions">OpenAI 相容（/openai/v1）：GPT、Llama、DeepSeek、Mistral…</option>
          <option value="AnthropicMessages">Anthropic Messages（/anthropic/v1）：Claude</option>
        </select>
        <span class="hint">同一個 Foundry 資源若同時有 GPT 和 Claude，請建立兩個連線。</span>
      </div>
      <div class="grid grid-2" style="gap: 0 14px">
        <div class="field">
          <label>認證方式</label>
          <select v-model="editing.form.authMode" :disabled="kind === 'Anthropic'">
            <option value="ApiKey">API 金鑰</option>
            <option value="EntraId">Microsoft Entra ID</option>
          </select>
          <span v-if="errors.authMode" class="error">{{ errors.authMode[0] }}</span>
        </div>
        <div class="field">
          <label>逾時（秒）</label>
          <input v-model.number="editing.form.timeoutSeconds" type="number" min="10" max="1800" />
        </div>
      </div>
      <div v-if="editing.form.authMode === 'ApiKey'" class="field">
        <label>API 金鑰</label>
        <input
          v-model="editing.form.apiKey"
          type="password"
          autocomplete="off"
          :placeholder="editing.hasKey ? `已設定（${editing.masked ?? '無法解密，請重新輸入'}），留空表示不變更` : ''"
        />
        <span v-if="errors.apiKey" class="error">{{ errors.apiKey[0] }}</span>
      </div>
      <div v-else class="field">
        <label>權杖範圍（Token scope）</label>
        <input v-model="editing.form.tokenScope" :placeholder="kind === 'Foundry' ? 'https://ai.azure.com/.default' : 'https://cognitiveservices.azure.com/.default'" />
        <span class="hint">使用 DefaultAzureCredential：受控識別、環境變數 AZURE_CLIENT_ID / AZURE_TENANT_ID / AZURE_CLIENT_SECRET，或 az login。</span>
      </div>
      <div v-if="kind === 'AzureOpenAi'" class="field">
        <label>API 版本（選填）</label>
        <input v-model="editing.form.apiVersion" placeholder="留空使用 v1 路由（建議）；或填 2024-10-21 使用傳統 deployments 路由" />
      </div>
      <div class="field">
        <label>備註</label>
        <input v-model="editing.form.notes" />
      </div>
      <div v-if="!editing.id && kind === 'Anthropic'" class="field auto-models">
        <div class="label">同時建立模型（之後可在「② 模型」頁增減）</div>
        <label v-for="m in claudeModels" :key="m.id" class="check">
          <input v-model="autoModels" type="checkbox" :value="m.id" /> {{ m.label }}
        </label>
        <span class="hint">勾選的模型會在儲存連線時一起建立（PDF 原生處理），就不用再到「② 模型」頁設定。</span>
      </div>
      <label class="check"><input v-model="editing.form.isEnabled" type="checkbox" /> 啟用</label>
      <div v-if="formTest" style="margin-top: 14px">
        <div class="notice" :class="formTest.ok ? 'ok' : 'error'">{{ formTest.message }}（{{ formatMs(formTest.latencyMs) }}）</div>
        <div v-if="formTest.models.length" class="models">
          <span v-for="m in formTest.models" :key="m" class="badge mono">{{ m }}</span>
        </div>
      </div>
      <template #footer>
        <button class="btn" :disabled="testing === 'form'" @click="testForm">{{ testing === 'form' ? '測試中…' : '測試連線' }}</button>
        <span class="spacer" />
        <button class="btn" @click="editing = null">取消</button>
        <button class="btn primary" :disabled="saving" @click="save">儲存</button>
      </template>
    </Modal>

    <Modal v-if="testResult" :title="testResult.title" @close="testResult = null">
      <div class="notice" :class="testResult.result.ok ? 'ok' : 'error'" style="margin-bottom: 12px">{{ testResult.result.message }}</div>
      <dl class="kv" style="margin-bottom: 12px">
        <dt>耗時</dt><dd>{{ formatMs(testResult.result.latencyMs) }}</dd>
        <dt>HTTP 狀態</dt><dd>{{ testResult.result.statusCode ?? '—' }}</dd>
      </dl>
      <template v-if="testResult.result.models.length">
        <h3 style="margin-bottom: 6px">可用的模型 / 部署</h3>
        <div class="faint small" style="margin-bottom: 8px">建立模型時，「部署名稱 / 模型 ID」可以填這裡列出的名稱。</div>
        <div class="models">
          <span v-for="m in testResult.result.models" :key="m" class="badge mono">{{ m }}</span>
        </div>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.auto-models {
  padding: 10px 12px;
  border: 1px solid var(--border);
  border-radius: 6px;
  background: var(--panel-2);
}
.models {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 8px;
  max-height: 220px;
  overflow-y: auto;
}
</style>
