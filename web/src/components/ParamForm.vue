<script setup lang="ts">
import type { ParameterDefinition } from '@/api/types'

defineProps<{ definitions: ParameterDefinition[] }>()
const values = defineModel<Record<string, string>>({ required: true })

// 多選：以逗號串接後送出（後端也接受陣列）
const picked = (name: string) => (values.value[name] ?? '').split(',').filter(Boolean)
function toggle(name: string, option: string, on: boolean) {
  const list = picked(name).filter((x) => x !== option)
  if (on) list.push(option)
  values.value[name] = list.join(',')
}
</script>

<template>
  <div v-if="definitions.length === 0" class="faint small">此辨識設定沒有參數。</div>
  <div v-for="d in definitions" :key="d.name" class="field">
    <label>
      {{ d.label || d.name }} <code class="faint">{{ d.name }}</code>
      <span v-if="d.required" style="color: var(--danger)">*</span>
    </label>
    <select v-if="d.type === 'enum'" v-model="values[d.name]">
      <option value="">（預設{{ d.default ? `：${d.default}` : '' }}）</option>
      <option v-for="o in d.options ?? []" :key="o" :value="o">{{ o }}</option>
    </select>
    <div v-else-if="d.type === 'multi'" class="multi">
      <label v-for="o in d.options ?? []" :key="o" class="check">
        <input type="checkbox" :checked="picked(d.name).includes(o)" @change="toggle(d.name, o, ($event.target as HTMLInputElement).checked)" />
        {{ o }}
      </label>
      <span v-if="!picked(d.name).length && d.default" class="faint small">（沒勾選時用預設：{{ d.default }}）</span>
    </div>
    <select v-else-if="d.type === 'boolean'" v-model="values[d.name]">
      <option value="">（預設{{ d.default ? `：${d.default}` : '' }}）</option>
      <option value="true">true</option>
      <option value="false">false</option>
    </select>
    <input v-else v-model="values[d.name]" :type="d.type === 'number' ? 'number' : 'text'" :placeholder="d.default ?? ''" />
    <span v-if="d.description" class="hint">{{ d.description }}</span>
  </div>
</template>

<style scoped>
.multi {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 14px;
  align-items: center;
}
</style>
