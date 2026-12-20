<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { adminApi } from '@/api'
import { errorMessage } from '@/api/http'
import type { Model, PlaygroundRun, RecognizerDetail, RecognizerSummary } from '@/api/types'
import FileDrop from '@/components/FileDrop.vue'
import ConfidenceView from '@/components/ConfidenceView.vue'
import JsonView from '@/components/JsonView.vue'
import ParamForm from '@/components/ParamForm.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import { formatCost, formatMs } from '@/utils/format'

const route = useRoute()

const recognizers = ref<RecognizerSummary[]>([])
const models = ref<Model[]>([])
const recognizerId = ref<string>('')
const detail = ref<RecognizerDetail | null>(null)
const version = ref<number>(0)
const compare = ref<string[]>([])
const files = ref<File[]>([])
const params = ref<Record<string, string>>({})
const running = ref(false)
const runs = ref<PlaygroundRun[]>([])
const error = ref('')
const elapsed = ref(0)
let ticker: number | undefined

onMounted(async () => {
  try {
    ;[recognizers.value, models.value] = await Promise.all([adminApi.recognizers(), adminApi.models()])
    const q = route.query.recognizer
    recognizerId.value = typeof q === 'string' ? q : (recognizers.value[0]?.id ?? '')
    if (typeof route.query.version === 'string' && route.query.version !== '') version.value = Number(route.query.version)
  } catch (e) {
    error.value = errorMessage(e)
  }
})

watch(recognizerId, async (rid, old) => {
  detail.value = null
  runs.value = []
  if (!rid) return
  try {
    detail.value = await adminApi.recognizer(rid)
    const hasDraft = detail.value.versions.some((v) => v.status === 'Draft')
    if (old !== undefined && old !== '') version.value = hasDraft ? 0 : (detail.value.publishedVersion ?? 0)
    else if (!hasDraft && version.value === 0) version.value = detail.value.publishedVersion ?? 0
  } catch (e) {
    error.value = errorMessage(e)
  }
})

const selectedVersion = computed(() =>
  detail.value?.versions.find((v) => (version.value === 0 ? v.status === 'Draft' : v.version === version.value)) ?? null,
)

watch(selectedVersion, (v) => {
  params.value = Object.fromEntries((v?.parameters ?? []).map((p) => [p.name, '']))
  compare.value = []
})

const versionModels = computed(() =>
  (selectedVersion.value?.modelIds ?? []).map((id) => models.value.find((m) => m.id === id)).filter((m): m is Model => !!m),
)
const otherModels = computed(() => models.value.filter((m) => m.isEnabled && !selectedVersion.value?.modelIds.includes(m.id)))

async function run() {
  if (!recognizerId.value || files.value.length === 0) return
  error.value = ''
  running.value = true
  runs.value = []
  elapsed.value = 0
  const started = Date.now()
  ticker = window.setInterval(() => (elapsed.value = Date.now() - started), 200)
  try {
    const form = new FormData()
    form.append('recognizerId', recognizerId.value)
    form.append('version', String(version.value))
    form.append('modelIds', compare.value.join(','))
    const filled = Object.fromEntries(Object.entries(params.value).filter(([, v]) => v !== ''))
    form.append('params', JSON.stringify(filled))
    files.value.forEach((f) => form.append('files', f, f.name))
    runs.value = await adminApi.playground(form)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    running.value = false
    window.clearInterval(ticker)
  }
}
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>實驗室</h1>
        <div class="sub">上傳一張圖片或一份 PDF 試跑辨識設定（含草稿），可同時比較多個模型。結果會記錄在「辨識紀錄」，檔案不會保存。</div>
      </div>
    </div>

    <div class="layout">
      <div class="card">
        <div class="card-body">
          <div class="field">
            <label>辨識設定</label>
            <select v-model="recognizerId">
              <option v-for="r in recognizers" :key="r.id" :value="r.id">{{ r.name }}（{{ r.code }}）</option>
            </select>
          </div>
          <div v-if="detail" class="field">
            <label>版本</label>
            <select v-model.number="version">
              <option v-for="v in detail.versions" :key="v.id" :value="v.status === 'Draft' ? 0 : v.version">
                v{{ v.version }}{{ v.status === 'Draft' ? '（草稿）' : v.status === 'Published' ? '（對外）' : '（封存）' }}
              </option>
            </select>
          </div>

          <div class="field">
            <div class="label">檔案</div>
            <FileDrop v-model="files" single />
          </div>

          <template v-if="selectedVersion">
            <h3 style="margin: 4px 0 10px">參數</h3>
            <ParamForm v-model="params" :definitions="selectedVersion.parameters" />

            <h3 style="margin: 4px 0 6px">模型</h3>
            <div class="faint small" style="margin-bottom: 8px">
              不勾選 = 依版本設定（{{ selectedVersion.modelStrategy === 'Fallback' ? '備援順序' : '只用第一個' }}）；勾選多個 = 每個模型各跑一次並排比較。
            </div>
            <div class="models">
              <label v-for="m in versionModels" :key="m.id" class="check">
                <input v-model="compare" type="checkbox" :value="m.id" /> {{ m.name }}
              </label>
              <template v-if="otherModels.length">
                <div class="faint small" style="margin-top: 6px">其他模型（不在此版本清單）</div>
                <label v-for="m in otherModels" :key="m.id" class="check">
                  <input v-model="compare" type="checkbox" :value="m.id" /> {{ m.name }}
                </label>
              </template>
              <div v-if="versionModels.length === 0 && otherModels.length === 0" class="notice warn">還沒有模型可用。</div>
            </div>
          </template>

          <button class="btn primary" style="width: 100%; height: 38px; margin-top: 16px" :disabled="running || files.length === 0 || !recognizerId" @click="run">
            {{ running ? `辨識中… ${formatMs(elapsed)}` : '▶ 開始辨識' }}
          </button>
        </div>
      </div>

      <div>
        <div v-if="error" class="notice error" style="margin-bottom: 12px">{{ error }}</div>
        <div v-if="!running && runs.length === 0 && !error" class="card empty">結果會顯示在這裡。</div>
        <div v-if="running" class="card empty">辨識中，請稍候…</div>
        <div class="results" :style="{ gridTemplateColumns: `repeat(${Math.min(runs.length, 3) || 1}, minmax(0, 1fr))` }">
          <div v-for="r in runs" :key="r.jobId" class="card">
            <div class="card-head">
              <h3>{{ r.label }}</h3>
              <div class="actions"><StatusBadge :status="r.job.status" :valid="r.job.valid" /></div>
            </div>
            <div class="card-body">
              <dl class="kv" style="margin-bottom: 12px; grid-template-columns: 90px 1fr">
                <dt>模型</dt>
                <dd>{{ r.job.model ?? '—' }}</dd>
                <dt>耗時</dt>
                <dd>{{ formatMs(r.job.durationMs) }}</dd>
                <dt>Token</dt>
                <dd>{{ r.job.usage.inputTokens }} → {{ r.job.usage.outputTokens }}<span v-if="r.job.usage.estimatedCost !== null">（成本 {{ formatCost(r.job.usage.estimatedCost) }}）</span></dd>
                <dt>結構驗證</dt>
                <dd>
                  <span v-if="r.job.valid === true" class="badge ok">符合</span>
                  <span v-else-if="r.job.valid === false" class="badge error">不符</span>
                  <span v-else class="faint">—</span>
                </dd>
              </dl>
              <ConfidenceView v-if="r.job.confidence" :report="r.job.confidence" />
              <div v-if="r.job.error" class="notice error" style="margin-bottom: 10px">{{ r.job.error.message }}</div>
              <div v-for="w in r.job.warnings" :key="w" class="notice warn" style="margin-bottom: 10px">{{ w }}</div>
              <ul v-if="r.job.validationErrors?.length" class="errs">
                <li v-for="e in r.job.validationErrors" :key="e">{{ e }}</li>
              </ul>
              <JsonView v-if="r.job.result !== null" :value="r.job.result" max-height="520px" />
              <details v-if="r.attempts.length" style="margin-top: 10px">
                <summary class="small muted">模型嘗試紀錄（{{ r.attempts.length }}）</summary>
                <table class="table" style="margin-top: 6px">
                  <tbody>
                    <tr v-for="(a, i) in r.attempts" :key="i">
                      <td class="small">{{ a.model }}</td>
                      <td><span class="badge" :class="a.ok && a.valid ? 'ok' : 'error'">{{ a.ok ? (a.valid ? '成功' : '結構不符') : '失敗' }}</span></td>
                      <td class="small num">{{ formatMs(a.durationMs) }}</td>
                      <td class="small">修正 {{ a.repairs }} 次</td>
                      <td class="small muted wrap">{{ a.error }}</td>
                    </tr>
                  </tbody>
                </table>
              </details>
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
  grid-template-columns: 360px minmax(0, 1fr);
  gap: 16px;
  align-items: start;
}
.models {
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.results {
  display: grid;
  gap: 16px;
}
.errs {
  margin: 0 0 10px;
  padding-left: 18px;
  color: var(--danger);
  font-size: 12.5px;
}
</style>
