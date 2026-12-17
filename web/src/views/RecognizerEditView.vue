<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { adminApi } from '@/api'
import { ApiError, errorMessage, siteUrl } from '@/api/http'
import type { Model, ParameterDefinition, RecognizerDetail, RecognizerInfoInput, RecognizerVersion, VersionInput } from '@/api/types'
import { useAppStore } from '@/stores/app'
import { copyText, formatDate, prettyJson } from '@/utils/format'

const route = useRoute()
const router = useRouter()
const app = useAppStore()
const id = route.params.id as string

const detail = ref<RecognizerDetail | null>(null)
const models = ref<Model[]>([])
const info = ref<RecognizerInfoInput>({ code: '', name: '', description: null, isEnabled: true })
const form = ref<VersionInput | null>(null)
const schemaText = ref('')
const schemaError = ref('')
const optionsText = ref<string[]>([])
const errors = ref<Record<string, string[]>>({})
const tab = ref<'info' | 'prompt' | 'params' | 'schema' | 'models'>('info')
const saving = ref(false)
let snapshot = ''

const draft = computed(() => detail.value?.versions.find((v) => v.status === 'Draft') ?? null)
const published = computed(() => detail.value?.versions.find((v) => v.status === 'Published') ?? null)
const viewing = computed<RecognizerVersion | null>(() => draft.value ?? published.value ?? detail.value?.versions[0] ?? null)
const readOnly = computed(() => !draft.value)
const dirty = computed(() => form.value !== null && serialize() !== snapshot)

function serialize() {
  return JSON.stringify([form.value, schemaText.value, optionsText.value])
}

function fill(d: RecognizerDetail) {
  detail.value = d
  info.value = { code: d.code, name: d.name, description: d.description, isEnabled: d.isEnabled }
  const v = d.versions.find((x) => x.status === 'Draft') ?? d.versions.find((x) => x.status === 'Published') ?? d.versions[0]
  if (!v) return
  form.value = {
    systemPrompt: v.systemPrompt,
    userPromptTemplate: v.userPromptTemplate,
    parameters: v.parameters.map((p) => ({ ...p })),
    outputSchema: v.outputSchema,
    strictSchema: v.strictSchema,
    modelStrategy: v.modelStrategy,
    modelIds: [...v.modelIds],
    repairAttempts: v.repairAttempts,
    maxFiles: v.maxFiles,
    confidenceEnabled: v.confidenceEnabled,
    reviewThreshold: v.reviewThreshold,
    notes: v.notes,
  }
  schemaText.value = prettyJson(v.outputSchema)
  optionsText.value = v.parameters.map((p) => (p.options ?? []).join(', '))
  schemaError.value = ''
  snapshot = serialize()
}

async function load() {
  try {
    const [d, m] = await Promise.all([adminApi.recognizer(id), adminApi.models()])
    models.value = m
    fill(d)
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}
onMounted(load)

// ---------- 輸出結構 ----------
function parseSchema(): unknown | undefined {
  try {
    const parsed = JSON.parse(schemaText.value)
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed) || parsed.type !== 'object') {
      schemaError.value = '根節點必須是 { "type": "object", … }'
      return undefined
    }
    schemaError.value = ''
    return parsed
  } catch (e) {
    schemaError.value = `JSON 格式錯誤：${(e as Error).message}`
    return undefined
  }
}

function formatSchema() {
  const s = parseSchema()
  if (s !== undefined) schemaText.value = prettyJson(s)
}

const schemaFields = computed(() => {
  try {
    const s = JSON.parse(schemaText.value) as { properties?: Record<string, { type?: unknown; description?: string }>; required?: string[] }
    return Object.entries(s.properties ?? {}).map(([name, p]) => ({
      name,
      type: Array.isArray(p.type) ? p.type.join(' | ') : String(p.type ?? '—'),
      description: p.description ?? '',
      required: (s.required ?? []).includes(name),
    }))
  } catch {
    return []
  }
})

// ---------- 參數 ----------
function addParam() {
  form.value?.parameters.push({ name: '', label: '', type: 'string', required: false, default: null, options: null, description: null })
  optionsText.value.push('')
}
function removeParam(i: number) {
  form.value?.parameters.splice(i, 1)
  optionsText.value.splice(i, 1)
}

// ---------- 模型 ----------
const selectedModels = computed(() => (form.value?.modelIds ?? []).map((mid) => models.value.find((m) => m.id === mid)).filter((m): m is Model => !!m))
const availableModels = computed(() => models.value.filter((m) => !form.value?.modelIds.includes(m.id)))
function addModel(mid: string) {
  if (mid) form.value?.modelIds.push(mid)
}
function moveModel(i: number, delta: number) {
  const ids = form.value?.modelIds
  if (!ids) return
  const j = i + delta
  if (j < 0 || j >= ids.length) return
  ;[ids[i], ids[j]] = [ids[j]!, ids[i]!]
}
function removeModel(i: number) {
  form.value?.modelIds.splice(i, 1)
}

// ---------- 動作 ----------
async function saveDraft(silent = false): Promise<boolean> {
  if (!form.value) return false
  const schema = parseSchema()
  if (schema === undefined) {
    tab.value = 'schema'
    app.toast('輸出結構有誤', 'error')
    return false
  }
  const parameters: ParameterDefinition[] = form.value.parameters.map((p, i) => ({
    ...p,
    label: p.label || null,
    default: p.default || null,
    description: p.description || null,
    options: p.type === 'enum' ? (optionsText.value[i] ?? '').split(',').map((s) => s.trim()).filter(Boolean) : null,
  }))
  saving.value = true
  errors.value = {}
  try {
    fill(await adminApi.saveDraft(id, { ...form.value, parameters, outputSchema: schema }))
    if (!silent) app.toast('草稿已儲存')
    return true
  } catch (e) {
    if (e instanceof ApiError) {
      errors.value = e.errors
      if (e.errors.outputSchema) tab.value = 'schema'
      else if (e.errors.parameters) tab.value = 'params'
      else if (e.errors.modelIds) tab.value = 'models'
    }
    app.toast(errorMessage(e), 'error')
    return false
  } finally {
    saving.value = false
  }
}

async function createDraft() {
  try {
    fill(await adminApi.createDraft(id))
    app.toast(`已建立 v${draft.value?.version} 草稿`)
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function publish() {
  if (dirty.value && !(await saveDraft(true))) return
  if (!confirm(`發佈 v${draft.value?.version}？呼叫端會立即改用此版本（仍可用 ${info.value.code}@版本號 呼叫舊版）。`)) return
  try {
    fill(await adminApi.publish(id))
    app.toast('已發佈')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function discard() {
  if (!confirm('捨棄草稿？未發佈的修改都會遺失。')) return
  try {
    fill(await adminApi.discardDraft(id))
    app.toast('已捨棄草稿')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function activate(v: RecognizerVersion) {
  if (!confirm(`把對外版本切換為 v${v.version}？`)) return
  try {
    fill(await adminApi.activate(id, v.version))
    app.toast(`對外版本已切換為 v${v.version}`)
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function saveInfo() {
  try {
    fill(await adminApi.updateRecognizer(id, info.value))
    app.toast('已更新基本資料')
  } catch (e) {
    if (e instanceof ApiError) errors.value = e.errors
    app.toast(errorMessage(e), 'error')
  }
}

async function remove() {
  if (!confirm(`確定刪除辨識設定「${detail.value?.name}」與所有版本？已記錄的辨識紀錄會保留。`)) return
  try {
    await adminApi.deleteRecognizer(id)
    router.push('/recognizers')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function testInPlayground() {
  if (dirty.value && !(await saveDraft(true))) return
  router.push({ path: '/playground', query: { recognizer: id, version: draft.value ? '0' : String(published.value?.version ?? '') } })
}

const curl = computed(() => {
  const url = siteUrl(`api/v1/recognize/${info.value.code}`)
  const params = (form.value?.parameters ?? []).filter((p) => p.name)
  const paramJson = params.length ? `\n  -F 'params=${JSON.stringify(Object.fromEntries(params.map((p) => [p.name, p.default ?? ''])))}' \\` : ''
  return `curl -X POST '${url}' \\\n  -H 'X-Api-Key: <你的金鑰>' \\${paramJson}\n  -F 'files=@document.pdf'`
})

async function copyCurl() {
  app.toast((await copyText(curl.value)) ? '已複製' : '無法複製', 'info')
}

const statusText: Record<string, string> = { Draft: '草稿', Published: '對外版本', Archived: '封存' }
</script>

<template>
  <div v-if="detail && form" class="page">
    <div class="page-head">
      <div>
        <div class="row">
          <RouterLink to="/recognizers" class="muted small">辨識設定</RouterLink>
          <span class="faint">/</span>
          <code>{{ detail.code }}</code>
        </div>
        <h1 style="margin-top: 2px">
          {{ detail.name }}
          <span v-if="detail.publishedVersion" class="badge ok">對外 v{{ detail.publishedVersion }}</span>
          <span v-else class="badge warn">尚未發佈</span>
          <span v-if="draft" class="badge info">編輯中：v{{ draft.version }} 草稿</span>
          <span v-if="!detail.isEnabled" class="badge">已停用</span>
        </h1>
      </div>
      <div class="actions">
        <button class="btn" @click="testInPlayground">▶ 在測試台試用</button>
        <template v-if="draft">
          <button class="btn" :disabled="!dirty || saving" @click="saveDraft()">儲存草稿</button>
          <button class="btn primary" :disabled="saving" @click="publish">發佈 v{{ draft.version }}</button>
        </template>
        <button v-else class="btn primary" @click="createDraft">建立新草稿</button>
      </div>
    </div>

    <div v-if="readOnly" class="notice" style="margin-bottom: 14px">
      目前顯示的是對外版本 v{{ viewing?.version }}（唯讀）。要修改請按「建立新草稿」。
    </div>

    <div class="layout">
      <div class="card">
        <div class="tabs">
          <button :class="{ active: tab === 'info' }" @click="tab = 'info'">基本資料</button>
          <button :class="{ active: tab === 'prompt' }" @click="tab = 'prompt'">提示詞</button>
          <button :class="{ active: tab === 'params' }" @click="tab = 'params'">參數（{{ form.parameters.length }}）</button>
          <button :class="{ active: tab === 'schema' }" @click="tab = 'schema'">輸出結構</button>
          <button :class="{ active: tab === 'models' }" @click="tab = 'models'">模型（{{ form.modelIds.length }}）</button>
        </div>
        <fieldset class="card-body" :disabled="readOnly && tab !== 'info'">
          <!-- 提示詞 -->
          <template v-if="tab === 'prompt'">
            <div class="field">
              <label>系統提示詞（System prompt）</label>
              <textarea v-model="form.systemPrompt" rows="8" placeholder="描述模型的角色、辨識規則、欄位格式要求…"></textarea>
              <span class="hint">系統會自動附加規則：只依文件內容作答、輸出必須符合結構、看不清楚的欄位填 null。</span>
            </div>
            <div class="field">
              <label>使用者訊息範本</label>
              <textarea v-model="form.userPromptTemplate" rows="5"></textarea>
              <span class="hint">
                可用 <code v-pre>{{參數名稱}}</code> 代入呼叫端參數；內建：<code v-pre>{{today}}</code>、<code v-pre>{{fileCount}}</code>、<code v-pre>{{fileNames}}</code>。
                檔案（圖片 / PDF）會放在這段文字之前。
              </span>
            </div>
            <div class="field">
              <label>版本備註</label>
              <input v-model="form.notes" placeholder="這個版本改了什麼" />
            </div>
          </template>

          <!-- 參數 -->
          <template v-else-if="tab === 'params'">
            <p class="muted small" style="margin-top: 0">
              呼叫端以 <code>params</code>（JSON）或表單欄位傳入。未定義的參數會被拒絕，必填參數缺少也會回 400。
            </p>
            <div v-if="errors.parameters" class="notice error" style="margin-bottom: 12px">{{ errors.parameters.join('、') }}</div>
            <table class="table params">
              <thead>
                <tr><th>名稱</th><th>顯示名稱</th><th>型別</th><th>必填</th><th>預設值</th><th>選項（逗號分隔）</th><th>說明</th><th></th></tr>
              </thead>
              <tbody>
                <tr v-for="(p, i) in form.parameters" :key="i">
                  <td><input v-model="p.name" class="mono" placeholder="language" /></td>
                  <td><input v-model="p.label" /></td>
                  <td>
                    <select v-model="p.type">
                      <option value="string">文字</option>
                      <option value="number">數字</option>
                      <option value="boolean">是 / 否</option>
                      <option value="enum">選項</option>
                    </select>
                  </td>
                  <td><input v-model="p.required" type="checkbox" /></td>
                  <td><input v-model="p.default" /></td>
                  <td><input v-model="optionsText[i]" :disabled="p.type !== 'enum'" /></td>
                  <td><input v-model="p.description" /></td>
                  <td><button class="btn ghost sm danger" @click="removeParam(i)">✕</button></td>
                </tr>
                <tr v-if="form.parameters.length === 0"><td colspan="8" class="empty">沒有參數</td></tr>
              </tbody>
            </table>
            <button class="btn sm" style="margin-top: 10px" @click="addParam">＋ 新增參數</button>
          </template>

          <!-- 輸出結構 -->
          <template v-else-if="tab === 'schema'">
            <div class="schema">
              <div>
                <div class="row" style="margin-bottom: 6px">
                  <strong class="small">JSON Schema</strong>
                  <span class="spacer" />
                  <button class="btn sm" @click="formatSchema">格式化 / 檢查</button>
                </div>
                <textarea v-model="schemaText" class="code" rows="24" spellcheck="false" @blur="parseSchema"></textarea>
                <div v-if="schemaError || errors.outputSchema" class="notice error" style="margin-top: 8px">
                  {{ schemaError || errors.outputSchema?.[0] }}
                </div>
              </div>
              <div>
                <strong class="small">欄位預覽</strong>
                <table class="table" style="margin-top: 6px">
                  <thead><tr><th>欄位</th><th>型別</th><th>說明</th></tr></thead>
                  <tbody>
                    <tr v-for="f in schemaFields" :key="f.name">
                      <td><code>{{ f.name }}</code><span v-if="f.required" style="color: var(--danger)">*</span></td>
                      <td class="small">{{ f.type }}</td>
                      <td class="small muted">{{ f.description }}</td>
                    </tr>
                    <tr v-if="schemaFields.length === 0"><td colspan="3" class="empty">—</td></tr>
                  </tbody>
                </table>
                <div class="faint small" style="margin-top: 10px; line-height: 1.7">
                  • 欄位的 <code>description</code> 會傳給模型，寫清楚格式要求效果最好。<br />
                  • 允許空值請用 <code>"type": ["string", "null"]</code>。<br />
                  • 兩家都用 JSON Schema 結構化輸出（Claude 會自動調整不支援的限制）。<br />
                  • 回傳後系統會再驗證一次，不符合時把錯誤回饋給模型修正。
                </div>
                <label class="check" style="margin-top: 12px">
                  <input v-model="form.strictSchema" type="checkbox" /> OpenAI strict 模式
                </label>
                <div class="faint small">開啟時所有欄位都必須列在 required，且物件要有 "additionalProperties": false。</div>
              </div>
            </div>
          </template>

          <!-- 模型 -->
          <template v-else-if="tab === 'models'">
            <div class="grid grid-3" style="gap: 0 14px">
              <div class="field">
                <label>模型策略</label>
                <select v-model="form.modelStrategy">
                  <option value="Fallback">備援：依序嘗試，失敗才換下一個</option>
                  <option value="Single">單一：只用第一個</option>
                </select>
              </div>
              <div class="field">
                <label>結構不符時要求修正次數</label>
                <input v-model.number="form.repairAttempts" type="number" min="0" max="3" />
              </div>
              <div class="field">
                <label>單次最多檔案數</label>
                <input v-model.number="form.maxFiles" type="number" min="1" />
              </div>
            </div>
            <div class="conf-box">
              <label class="check"><input v-model="form.confidenceEnabled" type="checkbox" /> 回報信心分數</label>
              <div class="row" style="gap: 8px">
                <span class="small muted">低於</span>
                <input v-model.number="form.reviewThreshold" type="number" min="0" max="1" step="0.05" style="width: 80px" :disabled="!form.confidenceEnabled" />
                <span class="small muted">標記為「待複核」</span>
              </div>
              <div class="faint small">
                模型輸出結果時一併回報整體信心與沒把握的欄位；回傳時放在 <code>confidence</code>，與 <code>result</code> 分開，不影響輸出結構。
                修正過、結構不符或有欄位低於門檻時也會標記待複核。
              </div>
            </div>
            <div v-if="errors.modelIds" class="notice error" style="margin-bottom: 12px">{{ errors.modelIds[0] }}</div>
            <table class="table">
              <thead><tr><th style="width: 50px">順序</th><th>模型</th><th>連線</th><th>PDF</th><th></th></tr></thead>
              <tbody>
                <tr v-for="(m, i) in selectedModels" :key="m.id">
                  <td><span class="badge accent">{{ i + 1 }}</span></td>
                  <td>
                    <strong>{{ m.name }}</strong> <span class="mono faint small">{{ m.modelName }}</span>
                    <span v-if="!m.isEnabled" class="badge warn">停用</span>
                  </td>
                  <td class="small">{{ m.connectionName }}</td>
                  <td class="small">{{ m.pdfMode === 'Native' ? '原生' : '轉圖' }}</td>
                  <td class="row">
                    <button class="btn ghost sm" :disabled="i === 0" @click="moveModel(i, -1)">↑</button>
                    <button class="btn ghost sm" :disabled="i === selectedModels.length - 1" @click="moveModel(i, 1)">↓</button>
                    <button class="btn ghost sm danger" @click="removeModel(i)">移除</button>
                  </td>
                </tr>
                <tr v-if="selectedModels.length === 0"><td colspan="5" class="empty">尚未選擇模型（發佈前至少要一個）</td></tr>
              </tbody>
            </table>
            <div class="row" style="margin-top: 10px">
              <select style="max-width: 360px" @change="addModel(($event.target as HTMLSelectElement).value); ($event.target as HTMLSelectElement).value = ''">
                <option value="">＋ 加入模型…</option>
                <option v-for="m in availableModels" :key="m.id" :value="m.id">{{ m.name }}（{{ m.connectionName }}）</option>
              </select>
              <RouterLink to="/models" class="small">管理模型</RouterLink>
            </div>
          </template>

          <!-- 基本資料 -->
          <template v-else>
            <div class="grid grid-2" style="gap: 0 14px">
              <div class="field">
                <label>呼叫代碼</label>
                <input v-model="info.code" class="mono" />
                <span class="hint">修改代碼後，呼叫端也必須跟著改。</span>
                <span v-if="errors.code" class="error">{{ errors.code[0] }}</span>
              </div>
              <div class="field">
                <label>名稱</label>
                <input v-model="info.name" />
                <span v-if="errors.name" class="error">{{ errors.name[0] }}</span>
              </div>
            </div>
            <div class="field">
              <label>說明</label>
              <textarea v-model="info.description" rows="3"></textarea>
            </div>
            <label class="check"><input v-model="info.isEnabled" type="checkbox" /> 啟用（停用後呼叫端會收到 404）</label>
            <div class="row" style="margin-top: 16px">
              <button class="btn primary" @click="saveInfo">儲存基本資料</button>
              <span class="spacer" />
              <button class="btn danger" @click="remove">刪除辨識設定</button>
            </div>
          </template>
        </fieldset>
      </div>

      <div class="side-col">
        <div class="card">
          <div class="card-head"><h3>版本</h3></div>
          <ul class="versions">
            <li v-for="v in detail.versions" :key="v.id">
              <div class="row">
                <strong>v{{ v.version }}</strong>
                <span class="badge" :class="{ ok: v.status === 'Published', info: v.status === 'Draft' }">{{ statusText[v.status] }}</span>
                <span class="spacer" />
                <button v-if="v.status === 'Archived'" class="btn ghost sm" @click="activate(v)">設為對外版本</button>
                <button v-if="v.status === 'Draft' && detail.versions.length > 1" class="btn ghost sm danger" @click="discard">捨棄</button>
              </div>
              <div class="faint small">{{ v.publishedAt ? `發佈於 ${formatDate(v.publishedAt)}` : `更新於 ${formatDate(v.updatedAt)}` }}</div>
              <div v-if="v.notes" class="small muted">{{ v.notes }}</div>
            </li>
          </ul>
        </div>
        <div class="card">
          <div class="card-head">
            <h3>呼叫範例</h3>
            <div class="actions"><button class="btn sm" @click="copyCurl">複製</button></div>
          </div>
          <div class="card-body">
            <pre class="block" style="font-size: 11.5px; white-space: pre-wrap; overflow-wrap: anywhere">{{ curl }}</pre>
            <div class="faint small" style="margin-top: 8px">
              同步等候結果。大量處理請改用 <code>POST /api/v1/jobs/{{ info.code }}</code>（非同步）。
              指定版本：<code>{{ info.code }}@{{ detail.publishedVersion ?? 1 }}</code>。
              <RouterLink to="/docs">完整說明</RouterLink>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.layout {
  display: grid;
  grid-template-columns: minmax(0, 1fr) 320px;
  gap: 16px;
  align-items: start;
}
@media (max-width: 1200px) {
  .layout {
    grid-template-columns: 1fr;
  }
}
fieldset {
  border: none;
  margin: 0;
  min-width: 0;
}
.conf-box {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 12px 14px;
  margin-bottom: 14px;
  border: 1px solid var(--border);
  border-radius: 6px;
  background: var(--panel-2);
}
.side-col {
  display: flex;
  flex-direction: column;
  gap: 16px;
}
.versions {
  list-style: none;
  margin: 0;
  padding: 0;
}
.versions li {
  padding: 10px 16px;
  border-bottom: 1px solid var(--border);
}
.versions li:last-child {
  border-bottom: none;
}
.schema {
  display: grid;
  grid-template-columns: minmax(0, 1.3fr) minmax(0, 1fr);
  gap: 16px;
}
.params td {
  padding: 6px 6px;
}
.params input,
.params select {
  min-height: 30px;
  padding: 4px 6px;
  font-size: 13px;
}
.params input[type='checkbox'] {
  width: 16px;
  min-height: 16px;
  accent-color: var(--accent);
}
</style>
