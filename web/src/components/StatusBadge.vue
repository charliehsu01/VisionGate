<script setup lang="ts">
import type { JobStatus } from '@/api/types'
import { statusLabels } from '@/utils/format'

defineProps<{ status: JobStatus; valid?: boolean | null }>()
const cls: Record<JobStatus, string> = {
  Queued: 'info',
  Running: 'accent',
  Succeeded: 'ok',
  Failed: 'error',
  Canceled: '',
}
</script>

<template>
  <span class="badge" :class="cls[status]">{{ statusLabels[status] }}</span>
  <span v-if="status === 'Failed' && valid === false" class="badge warn" style="margin-left: 4px">結構不符</span>
</template>
