<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { adminApi } from '@/api'
import { ApiError, errorMessage, siteUrl } from '@/api/http'
import type { Model, ParameterDefinition, RecognizerDetail, RecognizerInfoInput, RecognizerVersion, VersionInput } from '@/api/types'
import { useAppStore } from '@/stores/app'
import { copyText, formatDate, prettyJson } from '@/utils/format'
import CodeEditor from '@/components/CodeEditor.vue'
import { flattenSchema, type SchemaRow } from '@/utils/schemaTree'
import { composePrompt, paramLine, placeholdersIn, promptExamples, reservedNames } from '@/utils/promptExamples'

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
  return JSON.stringify([form.value, schemaText.value])
}

function fill(d: RecognizerDetail) {
  detail.value = d
  info.value = { code: d.code, name: d.name, description: d.description, isEnabled: d.isEnabled }
  const v = d.versions.find((x) => x.status === 'Draft') ?? d.versions.find((x) => x.status === 'Published') ?? d.versions[0]
  if (!v) return
  form.value = {
    systemPrompt: v.systemPrompt,
    userPromptTemplate: '', // 辨識指示固定為預設句，不再保留自訂內容
    parameters: v.parameters.map((p) => ({ ...p, options: [...(p.options ?? [])], promptTarget: p.promptTarget ?? 'none' })),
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

const schemaOk = ref('')
function formatSchema() {
  const s = parseSchema()
  if (s === undefined) {
    schemaOk.value = ''
    return
  }
  schemaText.value = prettyJson(s)
  const props = Object.keys((s as { properties?: object }).properties ?? {}).length
  const required = ((s as { required?: unknown[] }).required ?? []).length
  // 重新格式化會觸發 watch，等它清除後再顯示結果
  nextTick(() => {
    schemaOk.value = props
      ? `格式正確：${props} 個欄位，其中 ${required} 個必填。`
      : '格式正確，但還沒有定義任何欄位（properties）。'
  })
}
// 內容一改就清掉「格式正確」，避免顯示過期的結果
watch(schemaText, () => {
  schemaOk.value = ''
})

// 欄位預覽（樹狀）：JSON 暫時打錯時保留上一次正確的結果，避免表格一直跳空
let lastRows: SchemaRow[] = []
const schemaRows = computed(() => {
  try {
    lastRows = flattenSchema(JSON.parse(schemaText.value))
  } catch {
    /* 打字中的暫時錯誤 */
  }
  return lastRows
})
const collapsed = ref(new Set<string>())
function toggleRow(path: string) {
  const next = new Set(collapsed.value)
  if (next.has(path)) next.delete(path)
  else next.add(path)
  collapsed.value = next
}
const visibleRows = computed(() => schemaRows.value.filter((r) => !r.ancestors.some((a) => collapsed.value.has(a))))
const hasNested = computed(() => schemaRows.value.some((r) => r.hasChildren))
/** 「string | null」顯示成 string ＋「可空」標籤，比較好讀 */
function typeLabel(t: string) {
  const parts = t.split('|').map((x) => x.trim())
  const nullable = parts.length > 1 && parts.includes('null')
  return { main: (nullable ? parts.filter((x) => x !== 'null') : parts).join(' | '), nullable }
}
function setAllCollapsed(on: boolean) {
  collapsed.value = new Set(on ? schemaRows.value.filter((r) => r.hasChildren).map((r) => r.path) : [])
}

// ---------- 範例 ----------
const exampleKey = ref('')
const exampleWithSchema = ref(true)

async function applyExample() {
  const ex = promptExamples.find((e) => e.key === exampleKey.value)
  if (!ex || !form.value) return
  const hasContent = form.value.systemPrompt.trim()
  const what = exampleWithSchema.value ? '提示詞、參數與輸出結構' : '提示詞'
  if (
    hasContent &&
    !(await app.ask({
      title: '帶入範例？',
      message: `帶入「${ex.name}」會取代目前的${what}。\n儲存草稿前都還可以離開頁面放棄。`,
      confirmText: '帶入',
    }))
  )
    return
  form.value.systemPrompt = ex.systemPrompt
  if (exampleWithSchema.value) {
    form.value.parameters = ex.parameters.map((p) => ({ ...p, options: [...(p.options ?? [])], promptTarget: p.promptTarget ?? 'none' }))
    schemaText.value = prettyJson(ex.outputSchema)
    schemaError.value = ''
  }
  exampleKey.value = ''
  app.toast(`已帶入「${ex.name}」，確認後按「儲存草稿」`, 'info')
}

// ---------- 插入參數與預覽 ----------
/** 參數佔位符的顯示文字（寫在範本裡會被 Vue 當成插值，所以由函式產生） */
const ph = (name: string) => `{${'{'}${name}}${'}'}`
const systemEditor = ref<InstanceType<typeof CodeEditor> | null>(null)

function insertPlaceholder(name: string) {
  systemEditor.value?.insert(`{{${name}}}`)
}
const editorVariables = computed(() => (form.value?.parameters ?? []).map((p) => ({ name: p.name, label: p.label })))

const definedNames = computed(() => (form.value?.parameters ?? []).map((p) => p.name).filter(Boolean))
const usedNames = computed(() =>
  placeholdersIn(form.value?.systemPrompt ?? ''),
)
const appendedNames = computed(() =>
  (form.value?.parameters ?? []).filter((p) => p.promptTarget === 'system' || p.promptTarget === 'user').map((p) => p.name),
)
const unusedParams = computed(() =>
  definedNames.value.filter((n) => !usedNames.value.includes(n) && !appendedNames.value.includes(n)),
)
const unknownPlaceholders = computed(() =>
  usedNames.value.filter((n) => !definedNames.value.includes(n) && !reservedNames.includes(n)),
)

// 預覽：參數用預設值；沒有預設值的顯示 ‹參數名稱›
function sampleValue(p: ParameterDefinition) {
  if (!p.default) return `‹${p.label || p.name || '值'}›`
  return p.type === 'multi' ? p.default.split(',').filter(Boolean).join('、') : p.default
}
const sampleValues = computed(() =>
  Object.fromEntries((form.value?.parameters ?? []).filter((p) => p.name).map((p) => [p.name, sampleValue(p)])),
)
const previewFiles = ['document.pdf']
const previewSystem = computed(() =>
  composePrompt(form.value?.systemPrompt ?? '', 'system', form.value?.parameters ?? [], sampleValues.value, previewFiles),
)
/** 參數分頁：每個參數實際附加的字串（以預設值示範） */
function paramPreview(p: ParameterDefinition) {
  if (!p.promptTarget || p.promptTarget === 'none') return ''
  return paramLine(p, sampleValue(p), sampleValues.value, previewFiles)
}
const isReserved = (name: string) => reservedNames.includes(name)

// ---------- 參數 ----------
function addParam() {
  form.value?.parameters.push({ name: '', label: '', type: 'string', required: false, default: null, options: [], description: null, promptTarget: 'none', promptText: null })
}
function removeParam(i: number) {
  form.value?.parameters.splice(i, 1)
}
// 選項：一個一個加（輸入後按 Enter；貼上逗號分隔的文字也會自動拆開）
const optionDraft = ref<Record<number, string>>({})
function addOptions(p: ParameterDefinition, i: number) {
  const items = (optionDraft.value[i] ?? '').split(/[,，、\n]/).map((x) => x.trim()).filter(Boolean)
  const list = (p.options ??= [])
  for (const x of items) if (!list.includes(x)) list.push(x)
  optionDraft.value[i] = ''
}
function removeOption(p: ParameterDefinition, j: number) {
  const removed = p.options?.splice(j, 1)[0]
  if (removed && p.type === 'multi') p.default = defaultPicked(p).filter((x) => x !== removed).join(',') || null
  else if (removed && p.default === removed) p.default = null
}
// 多選的預設值：以逗號串接儲存
const defaultPicked = (p: ParameterDefinition) => (p.default ?? '').split(',').filter(Boolean)
function toggleDefault(p: ParameterDefinition, option: string, on: boolean) {
  const list = defaultPicked(p).filter((x) => x !== option)
  if (on) list.push(option)
  p.default = (p.options ?? []).filter((o) => list.includes(o)).join(',') || null
}
function onTypeChange(p: ParameterDefinition) {
  p.default = null
}
function setAppend(p: ParameterDefinition, on: boolean) {
  p.promptTarget = on ? 'system' : 'none'
  // 勾選時直接帶入預設字串，使用者只要修改文字
  if (on && !p.promptText?.trim()) p.promptText = `${p.label || p.name || '參數'}：${ph('value')}`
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
  const parameters: ParameterDefinition[] = form.value.parameters.map((p) => ({
    ...p,
    label: p.label || null,
    default: p.default || null,
    description: p.description || null,
    options: p.type === 'enum' ? (p.options ?? []).filter(Boolean) : null,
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
  const ok = await app.ask({
    title: `發佈 v${draft.value?.version}？`,
    message: `呼叫端會立即改用這個版本。\n仍可用 ${info.value.code}@版本號 指定呼叫舊版。`,
    confirmText: '發佈',
  })
  if (!ok) return
  try {
    fill(await adminApi.publish(id))
    app.toast('已發佈')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function discard() {
  const ok = await app.ask({ title: '捨棄草稿？', message: '未發佈的修改都會遺失，無法復原。', confirmText: '捨棄', danger: true })
  if (!ok) return
  try {
    fill(await adminApi.discardDraft(id))
    app.toast('已捨棄草稿')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function activate(v: RecognizerVersion) {
  const ok = await app.ask({
    title: `切換對外版本為 v${v.version}？`,
    message: '呼叫端會立即改用這個版本。',
    confirmText: '切換',
  })
  if (!ok) return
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
  const ok = await app.ask({
    title: '確認刪除辨識設定？',
    message: `將刪除「${detail.value?.name}」與所有版本，呼叫端將無法再呼叫這個代碼，刪除後無法復原。\n已記錄的辨識紀錄會保留。`,
    confirmText: '刪除',
    danger: true,
  })
  if (!ok) return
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
  const paramJson = params.length ? `\n  -F 'params=${JSON.stringify(Object.fromEntries(params.map((p) => [p.name, p.type === 'multi' ? (p.default ?? '').split(',').filter(Boolean) : (p.default ?? '')])))}' \\` : ''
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
        <button class="btn" @click="testInPlayground">▶ 在實驗室試用</button>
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
            <div class="example-bar">
              <span class="small muted">從範例開始：</span>
              <select v-model="exampleKey" style="max-width: 280px">
                <option value="">選擇範例…</option>
                <option v-for="ex in promptExamples" :key="ex.key" :value="ex.key">{{ ex.name }}（{{ ex.description }}）</option>
              </select>
              <label class="check small"><input v-model="exampleWithSchema" type="checkbox" /> 連同參數與輸出結構</label>
              <button class="btn sm primary" :disabled="!exampleKey" @click="applyExample">帶入</button>
            </div>

            <div class="field">
              <CodeEditor
                ref="systemEditor"
                v-model="form.systemPrompt"
                language="prompt"
                title="系統提示詞（System prompt）"
                height="360px"
                placeholder="描述模型的角色、辨識規則、欄位格式要求…"
                :variables="editorVariables"
                @save="saveDraft()"
              />
              <span class="hint">辨識規則都寫在這裡；回傳格式由「輸出結構」決定。系統會自動附加：作答規則（只依文件內容、符合輸出結構、看不清楚填 null）、今天日期、檔案數量與檔名標示，不需要自己寫。</span>
            </div>

            <div class="insert-bar">
              <span class="small muted">插入參數到系統提示詞游標位置：</span>
              <button
                v-for="name in definedNames"
                :key="name"
                class="btn sm"
                :class="{ unused: unusedParams.includes(name) }"
                :title="unusedParams.includes(name) ? '尚未使用：模型看不到這個參數' : '已使用'"
                @click="insertPlaceholder(name)"
              >{{ ph(name) }}</button>
              <span v-if="definedNames.length === 0" class="faint small">（尚未定義參數，可到「參數」分頁新增）</span>
            </div>

            <div v-if="unusedParams.length" class="notice warn" style="margin-bottom: 10px">
              參數 {{ unusedParams.map(ph).join('、') }} 沒有寫在系統提示詞中，也沒有設定「帶入系統提示詞」：呼叫端傳入的值會被檢查與記錄，但<strong>模型看不到</strong>。
            </div>
            <div v-if="unknownPlaceholders.length" class="notice error" style="margin-bottom: 10px">
              {{ unknownPlaceholders.map(ph).join('、') }} 不是已定義的參數，送出時會被代入空字串。請到「參數」分頁新增，或檢查拼字。
            </div>

            <details v-if="definedNames.length" class="preview" open>
              <summary class="small">預覽代入參數後的系統提示詞（以參數預設值示範）</summary>
              <pre class="block" style="margin-top: 8px">{{ previewSystem || '（空白）' }}</pre>
            </details>
            <div class="field">
              <label>版本備註</label>
              <input v-model="form.notes" placeholder="這個版本改了什麼" />
            </div>
          </template>

          <!-- 參數 -->
          <template v-else-if="tab === 'params'">
            <p class="muted small" style="margin-top: 0">
              呼叫端每次呼叫時傳入參數值。要讓模型看到，在系統提示詞寫 <code>{{ ph('名稱') }}</code>，或勾選「附加到系統提示詞」。
            </p>
            <div v-if="errors.parameters" class="notice error" style="margin-bottom: 12px">{{ errors.parameters.join('、') }}</div>

            <div v-for="(p, i) in form.parameters" :key="i" class="param-card">
              <button class="btn ghost sm danger pc-remove" title="刪除參數" @click="removeParam(i)">✕ 刪除</button>
              <div class="pc-form">
                <label class="pc-label">名稱</label>
                <div>
                  <input v-model="p.name" class="mono" placeholder="language（呼叫端用這個名稱傳值）" />
                  <div v-if="isReserved(p.name)" class="small" style="color: var(--danger)">保留字，請換名稱</div>
                </div>
                <label class="pc-label">顯示名稱</label>
                <input v-model="p.label" placeholder="文件語言" />

                <label class="pc-label">型別</label>
                <select v-model="p.type" @change="onTypeChange(p)">
                  <option value="string">文字</option>
                  <option value="number">數字</option>
                  <option value="boolean">是 / 否</option>
                  <option value="enum">從選項挑一個</option>
                  <option value="multi">從選項挑多個</option>
                </select>
                <label class="pc-label">必填</label>
                <label class="check"><input v-model="p.required" type="checkbox" /> 呼叫端一定要傳</label>

                <template v-if="p.type === 'enum' || p.type === 'multi'">
                  <label class="pc-label">選項</label>
                  <div class="chips pc-wide">
                    <span v-for="(o, j) in p.options ?? []" :key="o" class="chip">
                      {{ o }}<button title="移除" @click="removeOption(p, j)">×</button>
                    </span>
                    <input
                      v-model="optionDraft[i]"
                      class="chip-input"
                      placeholder="輸入選項後按 Enter"
                      @keydown.enter.prevent="addOptions(p, i)"
                      @blur="addOptions(p, i)"
                    />
                  </div>
                </template>

                <label class="pc-label">預設值</label>
                <div class="pc-wide">
                  <select v-if="p.type === 'enum'" v-model="p.default">
                    <option :value="null">（無）</option>
                    <option v-for="o in p.options ?? []" :key="o" :value="o">{{ o }}</option>
                  </select>
                  <div v-else-if="p.type === 'multi'" class="multi-default">
                    <label v-for="o in p.options ?? []" :key="o" class="check">
                      <input type="checkbox" :checked="defaultPicked(p).includes(o)" @change="toggleDefault(p, o, ($event.target as HTMLInputElement).checked)" />
                      {{ o }}
                    </label>
                    <span v-if="!(p.options ?? []).length" class="faint small">先新增選項</span>
                  </div>
                  <select v-else-if="p.type === 'boolean'" v-model="p.default">
                    <option :value="null">（無）</option>
                    <option value="true">是</option>
                    <option value="false">否</option>
                  </select>
                  <input v-else v-model="p.default" :type="p.type === 'number' ? 'number' : 'text'" placeholder="呼叫端沒傳時使用" />
                </div>

                <label class="pc-label">系統提示詞</label>
                <div class="pc-wide">
                  <label class="check" style="height: 22px">
                    <input
                      type="checkbox"
                      :checked="!!p.promptTarget && p.promptTarget !== 'none'"
                      @change="setAppend(p, ($event.target as HTMLInputElement).checked)"
                    />
                    附加到系統提示詞最後
                  </label>
                </div>
                <template v-if="p.promptTarget && p.promptTarget !== 'none'">
                  <span />
                  <div class="pc-wide">
                    <input v-model="p.promptText" :placeholder="`${p.label || p.name || '顯示名稱'}：${ph('value')}`" />
                    <div class="faint small" style="margin-top: 4px">{{ ph('value') }} 會換成呼叫端傳入的值，其他文字可自由修改</div>
                    <div v-if="paramPreview(p)" class="inject-preview small">→ {{ paramPreview(p) }}</div>
                  </div>
                </template>

                <label class="pc-label">說明</label>
                <input v-model="p.description" class="pc-wide" placeholder="選填，顯示在實驗室與 API 說明" />
              </div>
            </div>
            <div v-if="form.parameters.length === 0" class="empty" style="padding: 18px 0">沒有參數</div>
            <button class="btn sm" style="margin-top: 10px" @click="addParam">＋ 新增參數</button>
          </template>

          <!-- 輸出結構 -->
          <template v-else-if="tab === 'schema'">
            <div class="schema">
              <div>
                <CodeEditor v-model="schemaText" language="json" title="JSON Schema" height="560px" @blur="parseSchema" @save="saveDraft()">
                  <template #actions>
                    <button class="btn sm" type="button" @click="formatSchema">格式化並檢查</button>
                  </template>
                </CodeEditor>
                <div v-if="schemaOk && !schemaError" class="notice ok" style="margin-top: 8px">✓ {{ schemaOk }}</div>
                <div v-if="schemaError || errors.outputSchema" class="notice error" style="margin-top: 8px">
                  {{ schemaError || errors.outputSchema?.[0] }}
                </div>
              </div>
              <div>
                <div class="row" style="min-height: 28px">
                  <strong class="small">欄位預覽</strong>
                  <span class="spacer" />
                  <template v-if="hasNested">
                    <button class="btn sm ghost" type="button" @click="setAllCollapsed(false)">全部展開</button>
                    <button class="btn sm ghost" type="button" @click="setAllCollapsed(true)">全部收合</button>
                  </template>
                </div>
                <table class="table schema-tree" style="margin-top: 6px">
                  <thead><tr><th>欄位</th><th>型別</th><th>說明</th></tr></thead>
                  <tbody>
                    <tr v-for="f in visibleRows" :key="f.path" :class="{ nested: f.depth > 0 }">
                      <td class="field-name" :style="{ paddingLeft: `${10 + f.depth * 18}px` }">
                        <button v-if="f.hasChildren" class="tree-toggle" type="button" :title="collapsed.has(f.path) ? '展開' : '收合'" @click="toggleRow(f.path)">
                          {{ collapsed.has(f.path) ? '▸' : '▾' }}
                        </button>
                        <span v-else class="tree-spacer" />
                        <code>{{ f.name }}</code><span v-if="f.required" style="color: var(--danger)">*</span>
                      </td>
                      <td class="small type-cell">
                        {{ typeLabel(f.type).main }}<span v-if="typeLabel(f.type).nullable" class="nullable">可空</span>
                      </td>
                      <td class="small muted wrap">{{ f.description }}</td>
                    </tr>
                    <tr v-if="schemaRows.length === 0"><td colspan="3" class="empty">—</td></tr>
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
.example-bar,
.insert-bar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-bottom: 14px;
}
.example-bar {
  padding: 10px 12px;
  border: 1px dashed var(--border-strong);
  border-radius: 6px;
  background: var(--panel-2);
}
.example-bar select {
  width: auto;
}
.insert-bar .btn {
  font-family: var(--mono);
  font-size: 12px;
}
.insert-bar .btn.unused {
  border-color: var(--warn);
  color: var(--warn);
}
.param-card {
  position: relative;
  border: 1px solid var(--border);
  border-radius: 8px;
  padding: 14px 16px;
  margin-bottom: 12px;
  background: var(--panel);
}
.pc-remove {
  position: absolute;
  top: 10px;
  right: 10px;
}
.pc-form {
  display: grid;
  grid-template-columns: 84px minmax(0, 1fr) 84px minmax(0, 1fr);
  gap: 10px 12px;
  align-items: center;
  padding-right: 64px;
}
.pc-wide {
  grid-column: 2 / -1;
}
.pc-label {
  font-size: 13px;
  color: var(--text-2);
  margin: 0;
}
.multi-default {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 14px;
}
.inject-preview {
  margin-top: 4px;
}
.chips {
  flex: 1;
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  align-items: center;
  border: 1px solid var(--border);
  border-radius: 6px;
  padding: 4px 6px;
  min-height: 36px;
  background: var(--input-bg);
}
.chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 4px 2px 8px;
  border-radius: 999px;
  background: var(--accent-soft);
  color: var(--accent-text);
  font-size: 13px;
}
.chip button {
  border: none;
  background: none;
  cursor: pointer;
  color: var(--muted);
  font-size: 14px;
  line-height: 1;
  padding: 0 4px;
}
.chips .chip-input {
  border: none !important;
  box-shadow: none !important;
  flex: 1;
  min-width: 140px;
  padding: 4px;
  background: transparent;
}
.params tr.main td {
  border-bottom: none;
  padding-bottom: 2px;
}
.params tr.sub td {
  padding-top: 2px;
}
.inject {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}
.inject .inject-text {
  flex: 1;
  min-width: 260px;
}
.inject-preview {
  color: var(--accent-text);
  font-family: var(--mono);
  max-width: 100%;
  overflow-wrap: anywhere;
}
.preview {
  margin-bottom: 14px;
}
.preview pre.block {
  white-space: pre-wrap;
  max-height: 240px;
  font-size: 12px;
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
.schema-tree td {
  vertical-align: top;
}
.schema-tree .field-name {
  white-space: nowrap;
}
.schema-tree tr.nested td {
  background: var(--panel-2);
}
.schema-tree .type-cell {
  font-family: var(--mono);
  font-size: 12px;
  white-space: nowrap;
}
.schema-tree .nullable {
  margin-left: 4px;
  padding: 0 5px;
  border-radius: 4px;
  font-family: var(--font);
  font-size: 11px;
  background: var(--badge-bg);
  color: var(--text-2);
}
.schema-tree th,
.schema-tree td {
  padding-left: 8px;
  padding-right: 8px;
}
.tree-toggle {
  border: none;
  background: none;
  cursor: pointer;
  width: 16px;
  padding: 0;
  margin-right: 2px;
  color: var(--text-2);
  font-size: 11px;
}
.tree-spacer {
  display: inline-block;
  width: 18px;
}
.schema {
  display: grid;
  grid-template-columns: minmax(0, 1.15fr) minmax(0, 1fr);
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
