<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import { formatBytes } from '@/utils/format'

const props = defineProps<{ /** 一次只放一個檔案（再放會取代） */ single?: boolean }>()
const files = defineModel<File[]>({ required: true })
const dragging = ref(false)
const input = ref<HTMLInputElement | null>(null)
const accept = '.png,.jpg,.jpeg,.gif,.webp,.pdf,image/*,application/pdf'

function add(list: FileList | null | undefined) {
  if (!list || list.length === 0) return
  files.value = props.single ? [list[0]!] : [...files.value, ...Array.from(list)]
  if (input.value) input.value.value = '' // 讓同一個檔案可以再選一次
}

function onDrop(e: DragEvent) {
  dragging.value = false
  add(e.dataTransfer?.files)
}

function remove(i: number) {
  files.value = files.value.filter((_, idx) => idx !== i)
}

// 預覽網址只建立一次，檔案移除或元件卸載時釋放
const urls = new Map<File, string>()
const previews = computed(() =>
  files.value.map((f) => {
    if (!f.type.startsWith('image/')) return ''
    if (!urls.has(f)) urls.set(f, URL.createObjectURL(f))
    return urls.get(f)!
  }),
)
watch(files, (list) => {
  for (const [f, url] of urls) {
    if (!list.includes(f)) {
      URL.revokeObjectURL(url)
      urls.delete(f)
    }
  }
})
onUnmounted(() => urls.forEach((u) => URL.revokeObjectURL(u)))
</script>

<template>
  <div>
    <div
      class="drop"
      :class="{ dragging }"
      @click="input?.click()"
      @dragover.prevent="dragging = true"
      @dragleave="dragging = false"
      @drop.prevent="onDrop"
    >
      <div class="icon">⇪</div>
      <div v-if="single">拖放一個圖片或 PDF 到這裡，或<span class="link">點選上傳</span>{{ files.length ? '（會取代目前的檔案）' : '' }}</div>
      <div v-else>拖放圖片或 PDF 到這裡，或<span class="link">點選上傳</span></div>
      <div class="faint small">PNG、JPEG、GIF、WebP、PDF；檔案只用於本次辨識，不會保存</div>
      <input ref="input" type="file" :multiple="!single" :accept="accept" hidden @change="add(($event.target as HTMLInputElement).files)" />
    </div>
    <ul v-if="files.length" class="list">
      <li v-for="(f, i) in files" :key="i + f.name">
        <img v-if="previews[i]" :src="previews[i]" alt="" />
        <span v-else class="pdf">PDF</span>
        <span class="name">{{ f.name }}</span>
        <span class="faint small">{{ formatBytes(f.size) }}</span>
        <button class="btn ghost sm" @click="remove(i)">移除</button>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.drop {
  border: 1.5px dashed var(--border-strong);
  border-radius: var(--radius);
  padding: 22px;
  text-align: center;
  cursor: pointer;
  background: var(--panel-2);
  transition: border-color 0.12s, background 0.12s;
}
.drop:hover,
.drop.dragging {
  border-color: var(--accent);
  background: var(--accent-soft);
}
.icon {
  font-size: 22px;
  color: var(--accent-text);
}
.link {
  color: var(--accent-text);
  font-weight: 600;
  margin-left: 2px;
}
.list {
  list-style: none;
  margin: 10px 0 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.list li {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 6px 8px;
  border: 1px solid var(--border);
  border-radius: 6px;
  background: var(--panel-2);
}
.list img,
.pdf {
  width: 36px;
  height: 36px;
  object-fit: cover;
  border-radius: 4px;
  flex: none;
}
.pdf {
  display: grid;
  place-items: center;
  background: var(--danger-soft);
  color: var(--danger);
  font-size: 10px;
  font-weight: 700;
}
.name {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
