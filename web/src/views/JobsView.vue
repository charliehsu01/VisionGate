<script setup lang="ts">
import { onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { adminApi } from '@/api'
import { errorMessage } from '@/api/http'
import type { Client, JobDetail, JobSource, JobStatus, JobSummary, RecognizerSummary } from '@/api/types'
import ConfidenceView from '@/components/ConfidenceView.vue'
import JsonView from '@/components/JsonView.vue'
import Modal from '@/components/Modal.vue'
import ConfidenceLight from '@/components/ConfidenceLight.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import { useAppStore } from '@/stores/app'
import { formatBytes, formatCost, formatDate, formatMs, statusLabels } from '@/utils/format'

const app = useAppStore()
const route = useRoute()
const router = useRouter()

const items = ref<JobSummary[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = 50
const loading = ref(false)
const recognizers = ref<RecognizerSummary[]>([])
const clients = ref<Client[]>([])
const filter = ref<{ status: JobStatus | ''; source: JobSource | ''; recognizer: string; clientAppId: string; range: string; review: string }>({
  status: (route.query.status as JobStatus) ?? '',
  source: '',
  recognizer: '',
  clientAppId: '',
  range: '24h',
  review: route.query.review === '1' ? 'true' : '',
})
const detail = ref<JobDetail | null>(null)
let timer: number | undefined

function fromDate(range: string): string | undefined {
  const hours: Record<string, number> = { '1h': 1, '24h': 24, '7d': 168, '30d': 720 }
  const h = hours[range]
  return h ? new Date(Date.now() - h * 3600_000).toISOString() : undefined
}

async function load() {
  loading.value = true
  try {
    const r = await adminApi.jobs({
      status: filter.value.status || undefined,
      source: filter.value.source || undefined,
      recognizer: filter.value.recognizer || undefined,
      clientAppId: filter.value.clientAppId || undefined,
      from: fromDate(filter.value.range),
      needsReview: filter.value.review || undefined,
      page: page.value,
      pageSize,
    })
    items.value = r.items
    total.value = r.total
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    loading.value = false
  }
}

async function open(id: string) {
  try {
    detail.value = await adminApi.job(id)
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function cancel(id: string) {
  try {
    await adminApi.cancelJob(id)
    app.toast('已要求取消')
    await open(id)
    await load()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

onMounted(async () => {
  ;[recognizers.value, clients.value] = await Promise.all([adminApi.recognizers(), adminApi.clients()]).catch(() => [[], []] as [RecognizerSummary[], Client[]])
  await load()
  if (typeof route.query.id === 'string') open(route.query.id)
  timer = window.setInterval(() => {
    if (items.value.some((j) => j.status === 'Queued' || j.status === 'Running')) load()
  }, 5000)
})

watch(
  filter,
  () => {
    page.value = 1
    load()
  },
  { deep: true },
)

watch(detail, (d) => {
  if (!d && route.query.id) router.replace({ query: { ...route.query, id: undefined } })
})

onUnmounted(() => window.clearInterval(timer))
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>辨識紀錄</h1>
        <div class="sub">每次呼叫的狀態、模型、耗時與結果。只記錄檔案名稱與大小，不保存檔案內容。</div>
      </div>
      <div class="actions"><button class="btn" @click="load">重新整理</button></div>
    </div>

    <div class="card filters">
      <select v-model="filter.range">
        <option value="1h">最近 1 小時</option>
        <option value="24h">最近 24 小時</option>
        <option value="7d">最近 7 天</option>
        <option value="30d">最近 30 天</option>
        <option value="">全部</option>
      </select>
      <select v-model="filter.status">
        <option value="">所有狀態</option>
        <option v-for="(label, s) in statusLabels" :key="s" :value="s">{{ label }}</option>
      </select>
      <select v-model="filter.recognizer">
        <option value="">所有辨識設定</option>
        <option v-for="r in recognizers" :key="r.id" :value="r.code">{{ r.code }}</option>
      </select>
      <select v-model="filter.clientAppId">
        <option value="">所有呼叫端</option>
        <option v-for="c in clients" :key="c.id" :value="c.id">{{ c.name }}</option>
      </select>
      <select v-model="filter.review">
        <option value="">全部燈號</option>
        <option value="false">🟢 通過</option>
        <option value="true">🟡 待複核</option>
      </select>
      <select v-model="filter.source">
        <option value="">API + 實驗室</option>
        <option value="Api">只看 API</option>
        <option value="Playground">只看實驗室</option>
      </select>
    </div>

    <div class="card">
      <table class="table">
        <thead>
          <tr>
            <th>時間</th><th>辨識</th><th>呼叫端</th><th>狀態</th><th>模型</th><th>模式</th>
            <th class="center" title="綠燈：通過　黃燈：待複核　紅燈：失敗或結果不符合結構　灰色：處理中">燈號</th><th class="num">檔案</th><th class="num">排隊</th><th class="num">耗時</th><th class="num">Token</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="j in items" :key="j.id" class="clickable" @click="open(j.id)">
            <td class="small nowrap">{{ formatDate(j.createdAt) }}</td>
            <td class="nowrap"><code>{{ j.recognizerCode }}</code><span class="faint small" style="margin-left: 4px">{{ j.version ? `v${j.version}` : '草稿' }}</span></td>
            <td class="small nowrap">{{ j.clientAppName }}</td>
            <td class="nowrap"><StatusBadge :status="j.status" :valid="j.isValid" /></td>
            <td class="small nowrap">{{ j.modelName ?? '—' }}</td>
            <td class="small nowrap">{{ j.source === 'Playground' ? '實驗室' : j.synchronous ? '同步' : '非同步' }}</td>
            <td class="center">
              <ConfidenceLight :status="j.status" :confidence="j.confidence" :needs-review="j.needsReview" :is-valid="j.isValid" />
            </td>
            <td class="num small" :title="formatBytes(j.totalBytes)">{{ j.fileCount }}</td>
            <td class="num small">{{ formatMs(j.queueMs) }}</td>
            <td class="num small">{{ formatMs(j.durationMs) }}</td>
            <td class="num small">{{ j.inputTokens + j.outputTokens || '—' }}</td>
          </tr>
          <tr v-if="!loading && items.length === 0"><td colspan="11" class="empty">沒有符合條件的紀錄。</td></tr>
        </tbody>
      </table>
      <div class="row pager">
        <span class="muted small">共 {{ total }} 筆</span>
        <span class="spacer" />
        <button class="btn sm" :disabled="page <= 1" @click="page--; load()">上一頁</button>
        <span class="small">第 {{ page }} / {{ Math.max(1, Math.ceil(total / pageSize)) }} 頁</span>
        <button class="btn sm" :disabled="page * pageSize >= total" @click="page++; load()">下一頁</button>
      </div>
    </div>

    <Modal v-if="detail" :title="`工作 ${detail.summary.id}`" width="860px" @close="detail = null">
      <div class="grid grid-2" style="margin-bottom: 14px">
        <dl class="kv">
          <dt>狀態</dt>
          <dd><StatusBadge :status="detail.summary.status" :valid="detail.summary.isValid" /></dd>
          <dt>燈號</dt>
          <dd>
            <ConfidenceLight
              :status="detail.summary.status"
              :confidence="detail.summary.confidence"
              :needs-review="detail.summary.needsReview"
              :is-valid="detail.summary.isValid"
              with-label
            />
          </dd>
          <dt>辨識設定</dt>
          <dd><code>{{ detail.summary.recognizerCode }}</code> {{ detail.summary.version ? `v${detail.summary.version}` : '草稿' }}</dd>
          <dt>呼叫端</dt>
          <dd>{{ detail.summary.clientAppName ?? '—' }}</dd>
          <dt>模式</dt>
          <dd>{{ detail.summary.source === 'Playground' ? '實驗室' : detail.summary.synchronous ? '同步' : '非同步' }}</dd>
          <dt>指定模型</dt>
          <dd>{{ detail.requestedModel ?? '—' }}</dd>
          <dt>執行個體</dt>
          <dd>{{ detail.instanceName }}</dd>
        </dl>
        <dl class="kv">
          <dt>建立</dt>
          <dd>{{ formatDate(detail.summary.createdAt) }}</dd>
          <dt>排隊 / 執行</dt>
          <dd>{{ formatMs(detail.summary.queueMs) }} / {{ formatMs(detail.summary.durationMs) }}</dd>
          <dt>Token</dt>
          <dd>輸入 {{ detail.summary.inputTokens }}・輸出 {{ detail.summary.outputTokens }}</dd>
          <dt>估算成本</dt>
          <dd>{{ formatCost(detail.summary.estimatedCost) }}</dd>
          <dt>結果通知</dt>
          <dd class="small">{{ detail.callbackStatus ?? '—' }}</dd>
        </dl>
      </div>

      <div v-if="detail.summary.error" class="notice error" style="margin-bottom: 12px">
        <code>{{ detail.summary.errorCode }}</code>　{{ detail.summary.error }}
      </div>
      <div v-for="w in detail.warnings" :key="w" class="notice warn" style="margin-bottom: 10px">{{ w }}</div>
      <ConfidenceView v-if="detail.confidenceDetail" :report="detail.confidenceDetail" />

      <h3 style="margin: 12px 0 6px">檔案</h3>
      <table class="table">
        <tbody>
          <tr v-for="f in detail.files" :key="f.name">
            <td>{{ f.name }}</td><td class="small">{{ f.mediaType }}</td>
            <td class="small num">{{ formatBytes(f.bytes) }}</td><td class="small">{{ f.pages ? `${f.pages} 頁` : '' }}</td>
          </tr>
        </tbody>
      </table>

      <h3 style="margin: 14px 0 6px">參數</h3>
      <JsonView :value="detail.parameters" max-height="160px" />

      <h3 style="margin: 14px 0 6px">模型嘗試</h3>
      <table class="table">
        <tbody>
          <tr v-for="(a, i) in detail.attempts" :key="i">
            <td>{{ a.model }}</td>
            <td><span class="badge" :class="a.ok && a.valid ? 'ok' : 'error'">{{ a.ok ? (a.valid ? '成功' : '結構不符') : '失敗' }}</span></td>
            <td class="small num">{{ formatMs(a.durationMs) }}</td>
            <td class="small">{{ a.inputTokens }} → {{ a.outputTokens }}</td>
            <td class="small">修正 {{ a.repairs }} 次</td>
            <td class="small muted wrap">{{ a.error }}</td>
          </tr>
          <tr v-if="detail.attempts.length === 0"><td class="empty">—</td></tr>
        </tbody>
      </table>

      <template v-if="detail.validationErrors.length">
        <h3 style="margin: 14px 0 6px">結構驗證錯誤</h3>
        <ul style="margin: 0; padding-left: 18px; color: var(--danger)" class="small">
          <li v-for="e in detail.validationErrors" :key="e">{{ e }}</li>
        </ul>
      </template>

      <h3 style="margin: 14px 0 6px">結果</h3>
      <JsonView v-if="detail.result !== null" :value="detail.result" />
      <div v-else class="faint small">沒有結果</div>

      <template #footer>
        <button
          v-if="detail.summary.status === 'Queued' || detail.summary.status === 'Running'"
          class="btn danger"
          @click="cancel(detail.summary.id)"
        >取消工作</button>
        <span class="spacer" />
        <button class="btn" @click="detail = null">關閉</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.filters {
  /* 篩選條件固定一排，平均分配寬度 */
  display: grid;
  grid-template-columns: repeat(6, minmax(0, 1fr));
  gap: 8px;
  padding: 10px 12px;
  margin-bottom: 12px;
}
.filters select {
  width: 100%;
  min-width: 0;
  text-overflow: ellipsis;
}
@media (max-width: 900px) {
  .filters {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }
}
.center {
  text-align: center;
}
.pager {
  padding: 10px 14px;
  border-top: 1px solid var(--border);
}
</style>
