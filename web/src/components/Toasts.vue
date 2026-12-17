<script setup lang="ts">
import { useAppStore } from '@/stores/app'
const app = useAppStore()
</script>

<template>
  <div class="toasts">
    <div v-for="t in app.toasts" :key="t.id" class="toast" :class="t.kind">{{ t.text }}</div>
  </div>
</template>

<style scoped>
.toasts {
  position: fixed;
  right: 20px;
  bottom: 20px;
  z-index: 100;
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.toast {
  min-width: 220px;
  max-width: 420px;
  padding: 10px 14px;
  border-radius: 6px;
  color: #fff;
  background: var(--toast-bg);
  box-shadow: 0 6px 20px rgb(0 0 0 / 22%);
  font-size: 13px;
}
.toast.ok {
  background: var(--accent);
}
.toast.error {
  background: #b91c1c;
}
</style>
