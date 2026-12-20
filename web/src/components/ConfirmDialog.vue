<script setup lang="ts">
// 全站共用的確認對話框：app.ask({...}) 開啟，回傳使用者是否確認
import { nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useAppStore } from '@/stores/app'

const app = useAppStore()
const cancelBtn = ref<HTMLButtonElement | null>(null)
const okBtn = ref<HTMLButtonElement | null>(null)

// 開啟時聚焦：刪除類預設停在「取消」，避免誤按 Enter
watch(
  () => app.confirmState,
  async (s) => {
    if (!s) return
    await nextTick()
    ;(s.danger || s.blocked ? cancelBtn.value : okBtn.value)?.focus()
  },
)

function onKey(e: KeyboardEvent) {
  if (app.confirmState && e.key === 'Escape') app.answer(false)
}
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <div v-if="app.confirmState" class="overlay" @mousedown.self="app.answer(false)">
    <div class="dialog card" role="alertdialog" :aria-label="app.confirmState.title">
      <div class="head">
        <span class="icon" :class="{ danger: app.confirmState.danger, blocked: app.confirmState.blocked }">
          {{ app.confirmState.blocked ? 'ℹ' : app.confirmState.danger ? '!' : '?' }}
        </span>
        <h2>{{ app.confirmState.title }}</h2>
      </div>
      <p class="message">{{ app.confirmState.message }}</p>
      <div class="foot">
        <template v-if="app.confirmState.blocked">
          <button ref="cancelBtn" class="btn primary" @click="app.answer(false)">知道了</button>
        </template>
        <template v-else>
          <button ref="cancelBtn" class="btn" @click="app.answer(false)">取消</button>
          <button
            ref="okBtn"
            class="btn"
            :class="app.confirmState.danger ? 'danger-solid' : 'primary'"
            @click="app.answer(true)"
          >
            {{ app.confirmState.confirmText ?? '確定' }}
          </button>
        </template>
      </div>
    </div>
  </div>
</template>

<style scoped>
.overlay {
  position: fixed;
  inset: 0;
  z-index: 2000;
  display: flex;
  align-items: flex-start;
  justify-content: center;
  padding: 18vh 16px 16px;
  background: var(--overlay);
}
.dialog {
  width: 420px;
  max-width: 100%;
  padding: 20px 22px 16px;
}
.head {
  display: flex;
  align-items: center;
  gap: 10px;
}
.head h2 {
  margin: 0;
  font-size: 16px;
}
.icon {
  width: 28px;
  height: 28px;
  border-radius: 50%;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  font-weight: 700;
  background: var(--accent-soft);
  color: var(--accent-text);
  flex: none;
}
.icon.danger {
  background: var(--danger-soft);
  color: var(--danger);
}
.icon.blocked {
  background: var(--info-soft);
  color: var(--info);
}
.message {
  margin: 12px 0 18px 38px;
  color: var(--text-2);
  line-height: 1.7;
  white-space: pre-line;
}
.foot {
  display: flex;
  justify-content: flex-end;
  gap: 8px;
}
.danger-solid {
  background: var(--danger);
  border-color: var(--danger);
  color: #fff;
}
.danger-solid:hover {
  filter: brightness(0.92);
}
</style>
