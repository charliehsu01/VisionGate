<script setup lang="ts">
import type { ConfidenceReport } from '@/api/types'

defineProps<{ report: ConfidenceReport }>()

function level(score: number, threshold: number) {
  if (score >= Math.max(threshold, 0.9)) return 'ok'
  if (score >= threshold) return 'warn'
  return 'error'
}
</script>

<template>
  <div class="conf">
    <div class="row head">
      <span class="label">信心分數</span>
      <span class="score" :class="level(report.overall, report.threshold)">{{ (report.overall * 100).toFixed(0) }}</span>
      <div class="meter"><div :class="level(report.overall, report.threshold)" :style="{ width: `${report.overall * 100}%` }"></div><i :style="{ left: `${report.threshold * 100}%` }" :title="`複核門檻 ${report.threshold}`"></i></div>
      <span v-if="report.needsReview" class="badge warn">待複核</span>
      <span v-else class="badge ok">可直接使用</span>
    </div>
    <ul v-if="report.reasons.length" class="reasons">
      <li v-for="r in report.reasons" :key="r">{{ r }}</li>
    </ul>
    <table v-if="report.fields.length" class="table fields">
      <thead><tr><th>沒把握的欄位</th><th class="num">分數</th><th>原因</th></tr></thead>
      <tbody>
        <tr v-for="f in report.fields" :key="f.path">
          <td><code>{{ f.path }}</code></td>
          <td class="num"><span class="badge" :class="level(f.score, report.threshold)">{{ (f.score * 100).toFixed(0) }}</span></td>
          <td class="small muted wrap">{{ f.reason ?? '—' }}</td>
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.conf {
  border: 1px solid var(--border);
  border-radius: 6px;
  padding: 10px 12px;
  margin-bottom: 12px;
  background: var(--panel-2);
}
.head {
  gap: 10px;
}
.label {
  font-size: 12.5px;
  color: var(--text-2);
  font-weight: 600;
}
.score {
  font-size: 18px;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  min-width: 30px;
}
.score.ok {
  color: var(--ok);
}
.score.warn {
  color: var(--warn);
}
.score.error {
  color: var(--danger);
}
.meter {
  position: relative;
  flex: 1;
  height: 8px;
  border-radius: 999px;
  background: var(--chart-track);
}
.meter > div {
  height: 100%;
  border-radius: 999px;
}
.meter > div.ok {
  background: var(--ok);
}
.meter > div.warn {
  background: var(--warn);
}
.meter > div.error {
  background: var(--danger);
}
.meter > i {
  position: absolute;
  top: -3px;
  width: 2px;
  height: 14px;
  background: var(--text-2);
}
.reasons {
  margin: 8px 0 0;
  padding-left: 18px;
  font-size: 12.5px;
  color: var(--warn);
}
.fields {
  margin-top: 8px;
}
.fields th,
.fields td {
  padding: 6px 8px;
}
</style>
