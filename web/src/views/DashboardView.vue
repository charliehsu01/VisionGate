<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { adminApi } from '@/api'
import { errorMessage } from '@/api/http'
import type { Dashboard } from '@/api/types'
import StatusBadge from '@/components/StatusBadge.vue'
import { formatBytes, formatCost, formatDate, formatMs, formatNumber } from '@/utils/format'

const data = ref<Dashboard | null>(null)
const error = ref('')
let timer: number | undefined

async function load() {
  try {
    data.value = await adminApi.dashboard()
    error.value = ''
  } catch (e) {
    error.value = errorMessage(e)
  }
}

onMounted(() => {
  load()
  timer = window.setInterval(load, 10_000)
})
onUnmounted(() => window.clearInterval(timer))

const successRate = computed(() => {
  const t = data.value?.last24h
  if (!t) return '—'
  const done = t.succeeded + t.failed
  return done === 0 ? '—' : `${((t.succeeded / done) * 100).toFixed(1)}%`
})

const maxHour = computed(() => Math.max(1, ...(data.value?.hourly.map((h) => h.succeeded + h.failed) ?? [1])))
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>總覽</h1>
        <div class="sub">最近 24 小時（每 10 秒更新）</div>
      </div>
    </div>
    <div v-if="error" class="notice error" style="margin-bottom: 16px">{{ error }}</div>

    <template v-if="data">
      <div class="grid grid-4" style="margin-bottom: 16px">
        <div class="card stat">
          <div class="label">辨識次數</div>
          <div class="value">{{ formatNumber(data.last24h.total) }}</div>
          <div class="faint small">進行中 {{ data.last24h.inProgress }}・取消 {{ data.last24h.canceled }}</div>
        </div>
        <div class="card stat">
          <div class="label">成功率</div>
          <div class="value">{{ successRate }}</div>
          <div class="faint small">
            成功 {{ data.last24h.succeeded }}・失敗 {{ data.last24h.failed }}・
            <RouterLink to="/jobs?review=1">待複核 {{ data.last24h.needsReview }}</RouterLink>
            <template v-if="data.last24h.avgConfidence != null">・平均信心 {{ (data.last24h.avgConfidence * 100).toFixed(0) }}</template>
          </div>
        </div>
        <div class="card stat">
          <div class="label">平均耗時</div>
          <div class="value">{{ formatMs(data.last24h.avgDurationMs) }}</div>
          <div class="faint small">P95 {{ formatMs(data.last24h.p95DurationMs) }}</div>
        </div>
        <div class="card stat">
          <div class="label">Token / 估算成本</div>
          <div class="value">{{ formatNumber(data.last24h.inputTokens + data.last24h.outputTokens) }}</div>
          <div class="faint small">輸入 {{ formatNumber(data.last24h.inputTokens) }}・輸出 {{ formatNumber(data.last24h.outputTokens) }}・成本 {{ formatCost(data.last24h.estimatedCost) }}</div>
        </div>
      </div>

      <div class="grid grid-3" style="margin-bottom: 16px; grid-template-columns: 2fr 1fr">
        <div class="card">
          <div class="card-head"><h2>每小時辨識量</h2><span class="faint small legend"><i class="sw ok"></i>成功 <i class="sw fail"></i>失敗</span></div>
          <div class="card-body">
            <div class="bars">
              <div v-for="h in data.hourly" :key="h.hour" class="bar" :title="`${formatDate(h.hour)}：成功 ${h.succeeded}、失敗 ${h.failed}`">
                <div class="fail" :style="{ height: `${(h.failed / maxHour) * 100}%` }"></div>
                <div class="ok" :style="{ height: `${(h.succeeded / maxHour) * 100}%` }"></div>
              </div>
            </div>
            <div class="row faint small" style="margin-top: 6px">
              <span>24 小時前</span><span class="spacer" /><span>現在</span>
            </div>
          </div>
        </div>
        <div class="card">
          <div class="card-head"><h2>佇列</h2></div>
          <div class="card-body">
            <dl class="kv">
              <dt>執行中</dt>
              <dd><strong>{{ data.queue.running }}</strong> / {{ data.queue.workerLimit }} 個工作者</dd>
              <dt>排隊中</dt>
              <dd><strong>{{ data.queue.queued }}</strong> 個工作</dd>
              <dt>佇列記憶體</dt>
              <dd>{{ formatBytes(data.queue.queuedBytes) }}</dd>
              <dt>有工作的呼叫端</dt>
              <dd>{{ data.queue.clientsWithPending }}</dd>
            </dl>
            <div class="faint small" style="margin-top: 10px">只顯示這台服務的佇列。上限可在「系統設定」調整。</div>
          </div>
        </div>
      </div>

      <div class="grid grid-2" style="margin-bottom: 16px">
        <div class="card">
          <div class="card-head"><h2>辨識設定</h2></div>
          <table class="table">
            <thead><tr><th>代碼</th><th class="num">次數</th><th class="num">失敗</th><th class="num">平均耗時</th></tr></thead>
            <tbody>
              <tr v-for="r in data.recognizers" :key="r.code">
                <td><code>{{ r.code }}</code></td>
                <td class="num">{{ r.total }}</td>
                <td class="num">{{ r.failed }}</td>
                <td class="num">{{ formatMs(r.avgDurationMs) }}</td>
              </tr>
              <tr v-if="data.recognizers.length === 0"><td colspan="4" class="empty">最近 24 小時沒有辨識。</td></tr>
            </tbody>
          </table>
        </div>
        <div class="card">
          <div class="card-head"><h2>模型</h2></div>
          <table class="table">
            <thead><tr><th>模型</th><th class="num">次數</th><th class="num">失敗</th><th class="num">併發（執行 / 等候 / 上限）</th></tr></thead>
            <tbody>
              <tr v-for="m in data.models" :key="m.model">
                <td>{{ m.model }}</td>
                <td class="num">{{ m.total }}</td>
                <td class="num">{{ m.failed }}</td>
                <td class="num">{{ m.running }} / {{ m.waiting }} / {{ m.limit || '不限' }}</td>
              </tr>
              <tr v-if="data.models.length === 0"><td colspan="4" class="empty">還沒有模型。</td></tr>
            </tbody>
          </table>
        </div>
      </div>

      <div class="card">
        <div class="card-head"><h2>最近的失敗</h2><div class="actions"><RouterLink class="btn sm" to="/jobs?status=Failed">全部</RouterLink></div></div>
        <table class="table">
          <thead><tr><th>時間</th><th>辨識</th><th>呼叫端</th><th>狀態</th><th>原因</th></tr></thead>
          <tbody>
            <tr v-for="j in data.recentFailures" :key="j.id" class="clickable" @click="$router.push(`/jobs?id=${j.id}`)">
              <td class="small">{{ formatDate(j.createdAt) }}</td>
              <td><code>{{ j.recognizerCode }}</code></td>
              <td>{{ j.clientAppName }}</td>
              <td><StatusBadge :status="j.status" :valid="j.isValid" /></td>
              <td class="small muted wrap">{{ j.error }}</td>
            </tr>
            <tr v-if="data.recentFailures.length === 0"><td colspan="5" class="empty">沒有失敗紀錄 🎉</td></tr>
          </tbody>
        </table>
      </div>
    </template>
  </div>
</template>

<style scoped>
.stat {
  padding: 14px 18px;
}
.stat .label {
  font-size: 12.5px;
  color: var(--text-2);
}
.stat .value {
  font-size: 26px;
  font-weight: 700;
  margin: 2px 0;
  font-variant-numeric: tabular-nums;
}
.bars {
  display: flex;
  align-items: flex-end;
  gap: 4px;
  height: 140px;
}
.bar {
  flex: 1;
  height: 100%;
  display: flex;
  flex-direction: column-reverse;
  background: var(--chart-track);
  border-radius: 3px;
  overflow: hidden;
}
.legend .sw {
  display: inline-block;
  width: 10px;
  height: 10px;
  border-radius: 2px;
  margin: 0 4px 0 8px;
  vertical-align: -1px;
}
.legend .sw.ok {
  background: var(--chart-ok);
}
.legend .sw.fail {
  background: var(--chart-fail);
}
.bar .ok {
  background: var(--chart-ok);
}
.bar .fail {
  background: var(--chart-fail);
}
</style>
