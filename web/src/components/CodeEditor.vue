<script setup lang="ts">
// VS Code 風格的編輯器（Monaco）。第一次使用時才下載，載入前先顯示純文字框。
import { nextTick, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import type * as Monaco from 'monaco-esm/editor/editor.api.js'

const props = withDefaults(
  defineProps<{
    language: 'prompt' | 'json'
    height?: string
    placeholder?: string
    title?: string
    /** 系統提示詞的參數清單，給 {{ 自動完成 */
    variables?: { name: string; label?: string | null }[]
  }>(),
  { height: '360px', placeholder: '', title: '', variables: () => [] },
)
const value = defineModel<string>({ required: true })
const emit = defineEmits<{ blur: []; save: [] }>()
// 快捷鍵說明：滑鼠移到標題時顯示
const tips =
  (props.language === 'prompt' ? '輸入 {{ 會列出參數' : 'Ctrl+Space 提示可用屬性、Shift+Alt+F 格式化') + '、⌘/Ctrl+S 存草稿、⌘/Ctrl+F 搜尋'

const host = ref<HTMLDivElement | null>(null)
const ready = ref(false)
const failed = ref(false)
const fullscreen = ref(false)
const editor = shallowRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
let api: typeof Monaco | null = null
let setVars: ((v: { name: string; label?: string | null }[]) => void) | null = null
let seq = 0

onMounted(async () => {
  try {
    const mod = await import('@/editor/monaco')
    api = mod.monaco
    setVars = mod.setPromptVariables
    if (!host.value) return
    const json = props.language === 'json'
    const model = api.editor.createModel(
      value.value ?? '',
      json ? 'json' : mod.PROMPT_LANGUAGE,
      json ? api.Uri.parse(`${mod.SCHEMA_MODEL_PREFIX}${Date.now()}-${++seq}.json`) : undefined,
    )
    const ed = api.editor.create(host.value, {
      model,
      theme: 'visiongate',
      automaticLayout: true,
      minimap: { enabled: false },
      wordWrap: json ? 'off' : 'on',
      fontSize: 13,
      lineHeight: 20,
      fontFamily: "ui-monospace, SFMono-Regular, Menlo, Consolas, 'Noto Sans Mono CJK TC', 'PingFang TC', monospace",
      tabSize: 2,
      scrollBeyondLastLine: false,
      renderLineHighlight: 'line',
      folding: true,
      stickyScroll: { enabled: false },
      placeholder: props.placeholder,
      quickSuggestions: json ? { strings: true, other: true, comments: false } : false,
      suggestOnTriggerCharacters: true,
      unicodeHighlight: { ambiguousCharacters: false, invisibleCharacters: false },
      padding: { top: 8, bottom: 8 },
    })
    ed.onDidChangeModelContent(() => {
      const v = ed.getValue()
      if (v !== value.value) value.value = v
    })
    ed.onDidBlurEditorText(() => emit('blur'))
    ed.onDidFocusEditorText(() => setVars?.(props.variables))
    ed.addCommand(api.KeyMod.CtrlCmd | api.KeyCode.KeyS, () => emit('save'))
    ed.addCommand(api.KeyCode.Escape, () => (fullscreen.value = false), '!suggestWidgetVisible && !findWidgetVisible')
    editor.value = ed
    setVars(props.variables)
    ready.value = true
  } catch (e) {
    console.error('編輯器載入失敗，改用純文字框', e)
    failed.value = true
  }
})

// 外部修改（帶入範例、格式化）→ 以編輯動作寫入，保留復原紀錄
watch(value, (v) => {
  const ed = editor.value
  if (!ed || v === ed.getValue()) return
  const model = ed.getModel()
  if (!model) return
  ed.pushUndoStop()
  ed.executeEdits('external', [{ range: model.getFullModelRange(), text: v ?? '' }])
  ed.pushUndoStop()
})
watch(
  () => props.variables,
  (v) => setVars?.(v),
  { deep: true },
)
watch(fullscreen, async () => {
  await nextTick()
  editor.value?.layout()
  editor.value?.focus()
})

onBeforeUnmount(() => {
  const model = editor.value?.getModel()
  editor.value?.dispose()
  model?.dispose()
})

/** 在游標位置插入文字（沒有游標時接在最後） */
function insert(text: string) {
  const ed = editor.value
  if (!ed || !api) {
    value.value = (value.value ?? '') + text
    return
  }
  const sel = ed.getSelection() ?? new api.Selection(1, 1, 1, 1)
  ed.pushUndoStop()
  ed.executeEdits('insert', [{ range: sel, text, forceMoveMarkers: true }])
  ed.pushUndoStop()
  ed.focus()
}
function focus() {
  editor.value?.focus()
}
function openFind() {
  editor.value?.focus()
  editor.value?.trigger('toolbar', 'actions.find', null)
}
defineExpose({ insert, focus })
</script>

<template>
  <div class="code-editor" :class="{ fullscreen }">
    <div class="ce-bar">
      <span class="ce-title" :title="tips">{{ title }}</span>
      <span class="spacer" />
      <slot name="actions" />
      <button v-if="ready" class="btn sm ghost" type="button" title="搜尋 / 取代（⌘/Ctrl+F）" @click="openFind">搜尋</button>
      <button class="btn sm ghost" type="button" :title="fullscreen ? '離開全螢幕（Esc）' : '全螢幕編輯'" @click="fullscreen = !fullscreen">
        {{ fullscreen ? '✕ 離開全螢幕' : '⛶ 全螢幕' }}
      </button>
    </div>
    <div class="ce-body" :style="fullscreen ? undefined : { height }">
      <textarea
        v-if="!ready"
        v-model="value"
        class="ce-fallback"
        :class="{ code: language === 'json' }"
        :placeholder="failed ? placeholder : '載入編輯器…'"
        spellcheck="false"
        @blur="emit('blur')"
      ></textarea>
      <div v-show="ready" ref="host" class="ce-host"></div>
    </div>
  </div>
</template>

<style scoped>
.code-editor {
  border: 1px solid var(--border-strong);
  border-radius: 6px;
  background: var(--panel);
  overflow: hidden;
  display: flex;
  flex-direction: column;
}
.code-editor:focus-within {
  border-color: var(--accent);
  box-shadow: 0 0 0 3px var(--focus);
}
.code-editor.fullscreen {
  position: fixed;
  inset: 16px;
  z-index: 1000;
  box-shadow: 0 0 0 100vmax var(--overlay);
}
.ce-bar {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 4px 6px 4px 12px;
  border-bottom: 1px solid var(--border);
  background: var(--panel-2);
  min-height: 34px;
}
.ce-title {
  white-space: nowrap;
  font-size: 13px;
  font-weight: 600;
  color: var(--text-2);
}
.ce-body {
  position: relative;
  flex: 1 1 auto;
  min-height: 120px;
}
.ce-host,
.ce-fallback {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
}
.ce-fallback {
  border: none;
  border-radius: 0;
  resize: none;
  padding: 8px 12px;
  box-shadow: none !important;
}
</style>
