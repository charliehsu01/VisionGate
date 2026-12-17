<script setup lang="ts">
defineProps<{ title: string; width?: string }>()
const emit = defineEmits<{ close: [] }>()
</script>

<template>
  <div class="overlay" @mousedown.self="emit('close')">
    <div class="modal card" :style="{ width: width ?? '560px' }" role="dialog" :aria-label="title">
      <div class="card-head">
        <h2>{{ title }}</h2>
        <div class="actions">
          <button class="btn ghost sm" aria-label="關閉" @click="emit('close')">✕</button>
        </div>
      </div>
      <div class="modal-body">
        <slot />
      </div>
      <div v-if="$slots.footer" class="modal-foot">
        <slot name="footer" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.overlay {
  position: fixed;
  inset: 0;
  z-index: 50;
  display: flex;
  align-items: flex-start;
  justify-content: center;
  padding: 6vh 16px;
  background: rgb(15 23 42 / 45%);
  overflow-y: auto;
}
.modal {
  max-width: 100%;
}
.modal-body {
  padding: 18px;
  max-height: 72vh;
  overflow-y: auto;
}
.modal-foot {
  display: flex;
  justify-content: flex-end;
  gap: 8px;
  padding: 12px 18px;
  border-top: 1px solid var(--border);
  background: var(--panel-2);
  border-radius: 0 0 var(--radius) var(--radius);
}
</style>
