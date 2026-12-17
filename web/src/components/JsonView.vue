<script setup lang="ts">
import { computed } from 'vue'
import { copyText, prettyJson } from '@/utils/format'
import { useAppStore } from '@/stores/app'

const props = defineProps<{ value: unknown; maxHeight?: string }>()
const app = useAppStore()

const text = computed(() => (props.value === null || props.value === undefined ? 'null' : prettyJson(props.value)))

// 簡易語法著色：先跳脫 HTML，再標記 key / 字串 / 數字 / 布林
const html = computed(() =>
  text.value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(
      /("(?:\\u[a-fA-F0-9]{4}|\\[^u]|[^\\"])*"(\s*:)?|\b(?:true|false|null)\b|-?\d+(?:\.\d*)?(?:[eE][+-]?\d+)?)/g,
      (m) => {
        let cls = 'n'
        if (m.startsWith('"')) cls = m.trimEnd().endsWith(':') ? 'k' : 's'
        else if (m === 'true' || m === 'false') cls = 'b'
        else if (m === 'null') cls = 'z'
        return `<span class="${cls}">${m}</span>`
      },
    ),
)

async function copy() {
  app.toast((await copyText(text.value)) ? '已複製' : '無法複製', 'info')
}
</script>

<template>
  <div class="json">
    <button class="btn sm copy" @click="copy">複製</button>
    <pre class="block" :style="{ maxHeight: maxHeight ?? '480px' }" v-html="html"></pre>
  </div>
</template>

<style scoped>
.json {
  position: relative;
}
.copy {
  position: absolute;
  top: 8px;
  right: 8px;
  opacity: 0.85;
}
.json :deep(.k) {
  color: #7dd3fc;
}
.json :deep(.s) {
  color: #a7f3d0;
}
.json :deep(.n) {
  color: #fcd34d;
}
.json :deep(.b) {
  color: #f9a8d4;
}
.json :deep(.z) {
  color: #94a3b8;
}
</style>
