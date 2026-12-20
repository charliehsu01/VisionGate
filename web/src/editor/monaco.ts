// Monaco（VS Code 的編輯器）設定：只在辨識設定頁以動態 import 載入。
// 全部從 node_modules 打包，不使用 CDN，內網也能用。
import * as monaco from 'monaco-esm/editor/editor.api.js'
import './monacoFeatures'
import { jsonDefaults } from 'monaco-esm/languages/features/json/register.js'
import EditorWorker from 'monaco-esm/editor/editor.worker.js?worker'
import JsonWorker from 'monaco-esm/languages/features/json/json.worker.js?worker'

;(self as unknown as { MonacoEnvironment: monaco.Environment }).MonacoEnvironment = {
  getWorker(_id: string, label: string) {
    return label === 'json' ? new JsonWorker() : new EditorWorker()
  },
}

// ---------- 系統提示詞語言：{{參數}} 上色、標題、清單編號 ----------
export const PROMPT_LANGUAGE = 'vg-prompt'
monaco.languages.register({ id: PROMPT_LANGUAGE })
monaco.languages.setMonarchTokensProvider(PROMPT_LANGUAGE, {
  tokenizer: {
    root: [
      [/\{\{\s*[A-Za-z_][A-Za-z0-9_]*\s*\}\}/, 'variable'],
      [/\{\{[^}]*\}\}/, 'invalid'],
      [/^\s*#{1,6}\s.*$/, 'keyword'],
      [/^\s*(\d+[.)、]|[-*•])\s/, 'number'],
      [/「[^」]*」/, 'string'],
      [/./, ''],
    ],
  },
})
monaco.languages.setLanguageConfiguration(PROMPT_LANGUAGE, {
  brackets: [['{{', '}}']],
  autoClosingPairs: [
    { open: '{{', close: '}}' },
    { open: '「', close: '」' },
  ],
})

// 目前頁面上的參數名稱，給自動完成用（一次只會有一個提示詞編輯器）
let promptVariables: { name: string; label?: string | null }[] = []
export function setPromptVariables(vars: { name: string; label?: string | null }[]) {
  promptVariables = vars.filter((v) => v.name)
}
monaco.languages.registerCompletionItemProvider(PROMPT_LANGUAGE, {
  triggerCharacters: ['{'],
  provideCompletionItems(model, position) {
    const before = model.getValueInRange({
      startLineNumber: position.lineNumber,
      startColumn: 1,
      endLineNumber: position.lineNumber,
      endColumn: position.column,
    })
    const m = /\{\{\s*([A-Za-z0-9_]*)$/.exec(before)
    if (!m) return { suggestions: [] }
    const after = model.getLineContent(position.lineNumber).slice(position.column - 1)
    const closing = /^\s*\}\}/.test(after) ? '' : '}}'
    const range = new monaco.Range(position.lineNumber, position.column - m[1]!.length, position.lineNumber, position.column)
    return {
      suggestions: promptVariables.map((v) => ({
        label: v.name,
        detail: v.label || '參數',
        documentation: `呼叫端傳入的「${v.label || v.name}」`,
        kind: monaco.languages.CompletionItemKind.Variable,
        insertText: v.name + closing,
        range,
      })),
    }
  },
})

// ---------- 輸出結構：用簡化的 JSON Schema 規格提供自動完成與檢查 ----------
export const SCHEMA_MODEL_PREFIX = 'inmemory://visiongate/output-schema-'
const typeNames = ['string', 'number', 'integer', 'boolean', 'object', 'array', 'null']
const node = {
  type: 'object',
  properties: {
    type: {
      description: '欄位型別。允許空值請用陣列，例如 ["string", "null"]',
      anyOf: [
        { enum: typeNames },
        { type: 'array', items: { enum: typeNames }, uniqueItems: true },
      ],
    },
    description: { type: 'string', description: '欄位說明，會傳給模型，寫清楚格式要求效果最好' },
    properties: { type: 'object', description: '物件的欄位', additionalProperties: { $ref: '#/definitions/node' } },
    required: { type: 'array', items: { type: 'string' }, description: '必填欄位名稱' },
    items: { $ref: '#/definitions/node', description: '陣列元素的結構' },
    enum: { type: 'array', description: '只允許這些值' },
    additionalProperties: { type: 'boolean', description: '是否允許未定義的欄位（strict 模式需為 false）' },
    pattern: { type: 'string', description: '正規表示式（Claude 會改寫進說明）' },
    format: { type: 'string', enum: ['date', 'date-time', 'time', 'email', 'uri', 'uuid'] },
    minimum: { type: 'number' },
    maximum: { type: 'number' },
    minLength: { type: 'integer' },
    maxLength: { type: 'integer' },
    minItems: { type: 'integer' },
    maxItems: { type: 'integer' },
    anyOf: { type: 'array', items: { $ref: '#/definitions/node' } },
    $defs: { type: 'object', additionalProperties: { $ref: '#/definitions/node' } },
    definitions: { type: 'object', additionalProperties: { $ref: '#/definitions/node' } },
    $ref: { type: 'string' },
    title: { type: 'string' },
  },
}
jsonDefaults.setDiagnosticsOptions({
  validate: true,
  allowComments: false,
  trailingCommas: 'error',
  enableSchemaRequest: false,
  schemas: [
    {
      uri: 'inmemory://visiongate/output-schema.meta.json',
      fileMatch: ['*output-schema-*'],
      schema: {
        definitions: { node },
        allOf: [
          { $ref: '#/definitions/node' },
          {
            properties: { type: { const: 'object', description: '根節點必須是 object' } },
            required: ['type', 'properties'],
          },
        ],
      },
    },
  ],
})

// ---------- 配色：石墨＋琥珀 ----------
monaco.editor.defineTheme('visiongate', {
  base: 'vs',
  inherit: true,
  rules: [
    { token: 'variable', foreground: 'B45309', fontStyle: 'bold' },
    { token: 'invalid', foreground: 'DC2626', fontStyle: 'underline' },
    { token: 'keyword', foreground: '1F2937', fontStyle: 'bold' },
    { token: 'number', foreground: 'B45309' },
    { token: 'string', foreground: '0F766E' },
    { token: 'string.key.json', foreground: '9A3412' },
    { token: 'string.value.json', foreground: '0F766E' },
    { token: 'number.json', foreground: '1D4ED8' },
    { token: 'keyword.json', foreground: '7C3AED' },
  ],
  colors: {
    'editor.background': '#FFFFFF',
    'editor.lineHighlightBackground': '#FFFBEB',
    'editorLineNumber.foreground': '#A8A29E',
    'editorLineNumber.activeForeground': '#B45309',
    'editorCursor.foreground': '#B45309',
    'editor.selectionBackground': '#FDE68A',
    'editor.inactiveSelectionBackground': '#FEF3C7',
    'editorIndentGuide.background1': '#E7E5E4',
    'editorBracketMatch.border': '#D97706',
  },
})

export { monaco }
