<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { adminApi } from '@/api'
import { ApiError, errorMessage } from '@/api/http'
import type { Connection, Model, ModelInput, ModelTestResult } from '@/api/types'
import JsonView from '@/components/JsonView.vue'
import Modal from '@/components/Modal.vue'
import { useAppStore } from '@/stores/app'
import { formatMs, kindLabels } from '@/utils/format'

const app = useAppStore()
const list = ref<Model[]>([])
const connections = ref<Connection[]>([])
const loading = ref(true)
const editing = ref<{ id: string | null; form: ModelInput } | null>(null)
const errors = ref<Record<string, string[]>>({})
const saving = ref(false)
const testing = ref<string | null>(null)
const testResult = ref<{ model: Model; result: ModelTestResult } | null>(null)
// 從連線取得的模型 / 部署清單，給「部署名稱 / 模型 ID」欄位當建議
const suggestions = ref<string[]>([])
const loadingSuggestions = ref(false)

async function loadSuggestions() {
  const id = editing.value?.form.connectionId
  if (!id) return
  loadingSuggestions.value = true
  try {
    const r = await adminApi.testConnection(id)
    suggestions.value = r.models
    if (!r.ok) app.toast(r.message, 'error')
    else if (r.models.length === 0) app.toast('這個連線沒有提供模型清單，請直接輸入部署名稱 / 模型 ID。', 'info')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    loadingSuggestions.value = false
  }
}

async function load() {
  loading.value = true
  try {
    ;[list.value, connections.value] = await Promise.all([adminApi.models(), adminApi.connections()])
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    loading.value = false
  }
}
onMounted(load)

const connection = computed(() => connections.value.find((c) => c.id === editing.value?.form.connectionId))
const isOpenAi = computed(() => connection.value?.protocol === 'OpenAiChatCompletions')

function create() {
  errors.value = {}
  const first = connections.value[0]
  editing.value = {
    id: null,
    form: {
      name: '',
      connectionId: first?.id ?? '',
      modelName: '',
      temperature: null,
      maxOutputTokens: 4096,
      reasoningEffort: null,
      imageDetail: 'auto',
      pdfMode: first?.protocol === 'AnthropicMessages' ? 'Native' : 'Images',
      pdfDpi: 150,
      maxPdfPages: 20,
      maxImageEdge: 2048,
      maxConcurrency: 4,
      inputCostPerMillion: null,
      outputCostPerMillion: null,
      isEnabled: true,
      notes: null,
    },
  }
}

function edit(m: Model) {
  errors.value = {}
  const { id, connectionName: _cn, connectionKind: _ck, protocol: _p, updatedAt: _u, ...form } = m
  editing.value = { id, form }
}

function onConnectionChange() {
  suggestions.value = []
  if (!editing.value || editing.value.id) return
  editing.value.form.pdfMode = connection.value?.protocol === 'AnthropicMessages' ? 'Native' : 'Images'
}

async function save(thenTest = false) {
  if (!editing.value) return
  saving.value = true
  errors.value = {}
  try {
    const f = editing.value.form
    const body: ModelInput = {
      ...f,
      temperature: (f.temperature as unknown) === '' ? null : f.temperature,
      inputCostPerMillion: (f.inputCostPerMillion as unknown) === '' ? null : f.inputCostPerMillion,
      outputCostPerMillion: (f.outputCostPerMillion as unknown) === '' ? null : f.outputCostPerMillion,
      reasoningEffort: f.reasoningEffort || null,
    }
    const saved = await adminApi.saveModel(editing.value.id, body)
    app.toast('已儲存模型')
    editing.value = null
    await load()
    if (thenTest) await test(saved)
  } catch (e) {
    if (e instanceof ApiError) errors.value = e.errors
    app.toast(errorMessage(e), 'error')
  } finally {
    saving.value = false
  }
}

async function remove(m: Model) {
  const ok = await app.ask({
    title: '確認刪除模型？',
    message: `將刪除模型「${m.name}」，刪除後無法復原。\n如果還有辨識設定在使用這個模型，系統會阻止刪除；不想用了也可以先把它停用。`,
    confirmText: '刪除',
    danger: true,
  })
  if (!ok) return
  try {
    await adminApi.deleteModel(m.id)
    app.toast('已刪除')
    await load()
  } catch (e) {
    // 還在使用中（409）：用對話框說明原因，不只是一閃而過的提示
    if (e instanceof ApiError && e.status === 409) await app.ask({ title: '無法刪除模型', message: e.message, blocked: true })
    else app.toast(errorMessage(e), 'error')
  }
}

async function test(m: Model) {
  testing.value = m.id
  try {
    testResult.value = { model: m, result: await adminApi.testModel(m.id) }
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    testing.value = null
  }
}
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>模型</h1>
        <div class="sub">連線上的部署 / 模型與預設參數。辨識設定會依優先順序選用這些模型。</div>
      </div>
      <div class="actions">
        <button class="btn primary" :disabled="connections.length === 0" @click="create">＋ 新增模型</button>
      </div>
    </div>
    <div v-if="!loading && connections.length === 0" class="notice warn" style="margin-bottom: 16px">
      還沒有連線，請先到 <RouterLink to="/connections">① 連線</RouterLink> 新增。
    </div>

    <div class="card">
      <table class="table">
        <thead>
          <tr><th>名稱</th><th>連線</th><th>部署 / 模型 ID</th><th>PDF</th><th class="num">併發上限</th><th class="num">最大輸出</th><th>狀態</th><th></th></tr>
        </thead>
        <tbody>
          <tr v-for="m in list" :key="m.id" class="clickable" @click="edit(m)">
            <td><strong>{{ m.name }}</strong></td>
            <td>{{ m.connectionName }} <span class="faint small">{{ kindLabels[m.connectionKind] }}</span></td>
            <td class="mono small">{{ m.modelName }}</td>
            <td><span class="badge">{{ m.pdfMode === 'Native' ? '原生' : `轉圖 ${m.pdfDpi} DPI` }}</span></td>
            <td class="num">{{ m.maxConcurrency || '不限' }}</td>
            <td class="num">{{ m.maxOutputTokens }}</td>
            <td><span class="badge" :class="m.isEnabled ? 'ok' : ''">{{ m.isEnabled ? '啟用' : '停用' }}</span></td>
            <td @click.stop class="row">
              <button class="btn sm" :disabled="testing === m.id" @click="test(m)">{{ testing === m.id ? '測試中…' : '測試' }}</button>
              <button class="btn ghost sm danger" @click="remove(m)">刪除</button>
            </td>
          </tr>
          <tr v-if="!loading && list.length === 0"><td colspan="8" class="empty">還沒有模型。</td></tr>
        </tbody>
      </table>
    </div>

    <Modal v-if="editing" :title="editing.id ? '編輯模型' : '新增模型'" width="680px" @close="editing = null">
      <div class="grid grid-2" style="gap: 0 14px">
        <div class="field">
          <label>名稱</label>
          <input v-model="editing.form.name" placeholder="例如 gpt-5-vision、claude-sonnet" />
          <span class="hint">呼叫端指定模型時使用此名稱。</span>
          <span v-if="errors.name" class="error">{{ errors.name[0] }}</span>
        </div>
        <div class="field">
          <label>連線</label>
          <select v-model="editing.form.connectionId" @change="onConnectionChange">
            <option v-for="c in connections" :key="c.id" :value="c.id">{{ c.name }}（{{ kindLabels[c.kind] }}）</option>
          </select>
          <span v-if="errors.connectionId" class="error">{{ errors.connectionId[0] }}</span>
        </div>
      </div>
      <div class="field">
        <label>{{ connection?.kind === 'Anthropic' ? '模型 ID' : connection?.kind === 'OpenAiCompatible' ? '模型名稱' : '部署名稱 / 模型 ID' }}</label>
        <div class="row">
          <input
            v-model="editing.form.modelName"
            list="model-suggestions"
            :placeholder="
              connection?.protocol === 'AnthropicMessages'
                ? 'claude-sonnet-5-5'
                : connection?.kind === 'OpenAiCompatible'
                  ? '服務上的模型名稱，例如 gpt-4o、qwen2.5vl'
                  : 'Azure 上的部署名稱'
            "
            class="mono"
          />
          <button class="btn" :disabled="loadingSuggestions || !editing.form.connectionId" @click="loadSuggestions">
            {{ loadingSuggestions ? '讀取中…' : '從連線取得清單' }}
          </button>
        </div>
        <datalist id="model-suggestions">
          <option v-for="m in suggestions" :key="m" :value="m" />
        </datalist>
        <span v-if="suggestions.length" class="hint">已取得 {{ suggestions.length }} 個，點輸入框即可選擇。</span>
        <span v-if="errors.modelName" class="error">{{ errors.modelName[0] }}</span>
      </div>

      <h3 style="margin: 6px 0 10px">生成參數</h3>
      <div class="grid grid-3" style="gap: 0 14px">
        <div class="field">
          <label>Temperature</label>
          <input v-model.number="editing.form.temperature" type="number" step="0.1" min="0" max="2" placeholder="不送出" />
          <span class="hint">推理模型請留空</span>
        </div>
        <div class="field">
          <label>最大輸出 token</label>
          <input v-model.number="editing.form.maxOutputTokens" type="number" min="256" />
        </div>
        <div v-if="isOpenAi" class="field">
          <label>推理強度</label>
          <select v-model="editing.form.reasoningEffort">
            <option :value="null">不送出</option>
            <option value="minimal">minimal</option>
            <option value="low">low</option>
            <option value="medium">medium</option>
            <option value="high">high</option>
          </select>
        </div>
      </div>

      <h3 style="margin: 6px 0 10px">圖片與 PDF</h3>
      <div class="grid grid-3" style="gap: 0 14px">
        <div class="field">
          <label>PDF 處理方式</label>
          <select v-model="editing.form.pdfMode">
            <option value="Native">原生（直接送 PDF）</option>
            <option value="Images">伺服器轉成圖片</option>
          </select>
          <span class="hint">{{ isOpenAi ? 'OpenAI 系列建議轉圖（部分部署不支援 PDF 輸入）' : 'Claude 原生支援 PDF' }}</span>
        </div>
        <div class="field">
          <label>轉圖解析度（DPI）</label>
          <input v-model.number="editing.form.pdfDpi" type="number" min="72" max="400" :disabled="editing.form.pdfMode === 'Native'" />
        </div>
        <div class="field">
          <label>PDF 最多頁數</label>
          <input v-model.number="editing.form.maxPdfPages" type="number" min="1" :disabled="editing.form.pdfMode === 'Native'" />
        </div>
        <div class="field">
          <label>圖片長邊上限（px）</label>
          <input v-model.number="editing.form.maxImageEdge" type="number" min="0" />
          <span class="hint">超過會先縮小；0 = 不縮</span>
        </div>
        <div v-if="isOpenAi" class="field">
          <label>圖片細節</label>
          <select v-model="editing.form.imageDetail">
            <option value="auto">auto</option>
            <option value="high">high</option>
            <option value="low">low</option>
          </select>
        </div>
      </div>

      <h3 style="margin: 6px 0 10px">流量與成本</h3>
      <div class="grid grid-3" style="gap: 0 14px">
        <div class="field">
          <label>同時請求上限</label>
          <input v-model.number="editing.form.maxConcurrency" type="number" min="0" />
          <span class="hint">對應服務端配額；0 = 不限</span>
        </div>
        <div class="field">
          <label>輸入成本 / 百萬 token</label>
          <input v-model.number="editing.form.inputCostPerMillion" type="number" step="0.01" min="0" placeholder="選填" />
        </div>
        <div class="field">
          <label>輸出成本 / 百萬 token</label>
          <input v-model.number="editing.form.outputCostPerMillion" type="number" step="0.01" min="0" placeholder="選填" />
        </div>
      </div>
      <div class="field">
        <label>備註</label>
        <input v-model="editing.form.notes" />
      </div>
      <label class="check"><input v-model="editing.form.isEnabled" type="checkbox" /> 啟用</label>
      <template #footer>
        <button class="btn" @click="editing = null">取消</button>
        <button class="btn" :disabled="saving" @click="save(true)">儲存並測試</button>
        <button class="btn primary" :disabled="saving" @click="save()">儲存</button>
      </template>
    </Modal>

    <Modal v-if="testResult" :title="`測試結果：${testResult.model.name}`" @close="testResult = null">
      <div class="notice" :class="testResult.result.ok ? 'ok' : 'error'" style="margin-bottom: 12px">
        {{ testResult.result.ok ? '連線正常，結構化輸出可用。' : testResult.result.error }}
      </div>
      <dl class="kv" style="margin-bottom: 12px">
        <dt>耗時</dt><dd>{{ formatMs(testResult.result.latencyMs) }}</dd>
        <dt>Token</dt><dd>輸入 {{ testResult.result.inputTokens }}・輸出 {{ testResult.result.outputTokens }}</dd>
      </dl>
      <JsonView v-if="testResult.result.output !== null" :value="testResult.result.output" />
    </Modal>
  </div>
</template>
