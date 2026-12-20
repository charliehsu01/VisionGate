<script setup lang="ts">
// 信心燈號：綠 = 通過、黃 = 待複核、紅 = 失敗或結構不符、灰 = 尚無結果
import { computed } from 'vue'
import type { JobStatus } from '@/api/types'

const props = defineProps<{
  status: JobStatus
  confidence?: number | null
  needsReview?: boolean | null
  isValid?: boolean | null
  /** 顯示文字說明（詳情頁用） */
  withLabel?: boolean
}>()

const light = computed(() => {
  const pct = props.confidence != null ? `${(props.confidence * 100).toFixed(0)} 分` : ''
  if (props.status === 'Failed' || props.status === 'Canceled' || props.isValid === false || props.confidence === 0)
    return { color: 'red', label: props.status === 'Canceled' ? '已取消' : '失敗或結果不符合結構', pct }
  if (props.status === 'Queued' || props.status === 'Running') return { color: 'gray', label: '處理中', pct }
  if (props.needsReview) return { color: 'yellow', label: '待複核', pct }
  if (props.confidence == null) return { color: 'gray', label: '未計算信心分數', pct }
  return { color: 'green', label: '通過', pct }
})
</script>

<template>
  <span class="light-wrap" :title="light.pct ? `${light.label}（信心 ${light.pct}）` : light.label">
    <span class="light" :class="light.color" />
    <span v-if="withLabel" class="small">{{ light.label }}<span v-if="light.pct" class="faint">・{{ light.pct }}</span></span>
  </span>
</template>

<style scoped>
.light-wrap {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  cursor: default;
}
.light {
  width: 12px;
  height: 12px;
  border-radius: 50%;
  flex: none;
  box-shadow: inset 0 -1px 2px rgb(0 0 0 / 0.18);
}
.light.green {
  background: #22c55e;
  box-shadow: 0 0 0 3px rgb(34 197 94 / 0.18);
}
.light.yellow {
  background: #f59e0b;
  box-shadow: 0 0 0 3px rgb(245 158 11 / 0.2);
}
.light.red {
  background: #ef4444;
  box-shadow: 0 0 0 3px rgb(239 68 68 / 0.18);
}
.light.gray {
  background: #d6d3d1;
}
</style>
