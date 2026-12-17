<script setup lang="ts">
import type { ParameterDefinition } from '@/api/types'

defineProps<{ definitions: ParameterDefinition[] }>()
const values = defineModel<Record<string, string>>({ required: true })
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
    <select v-else-if="d.type === 'boolean'" v-model="values[d.name]">
      <option value="">（預設{{ d.default ? `：${d.default}` : '' }}）</option>
      <option value="true">true</option>
      <option value="false">false</option>
    </select>
    <input v-else v-model="values[d.name]" :type="d.type === 'number' ? 'number' : 'text'" :placeholder="d.default ?? ''" />
    <span v-if="d.description" class="hint">{{ d.description }}</span>
  </div>
</template>
