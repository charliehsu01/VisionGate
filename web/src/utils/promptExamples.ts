import type { ParameterDefinition, PromptTarget } from '@/api/types'

/** 辨識設定的範例：提示詞、參數、輸出結構。帶入後可再自行修改。 */
export interface PromptExample {
  key: string
  name: string
  description: string
  systemPrompt: string
  userPromptTemplate: string
  parameters: ParameterDefinition[]
  outputSchema: Record<string, unknown>
}

const nullable = (type: string, description: string) => ({ type: [type, 'null'], description })

export const promptExamples: PromptExample[] = [
  {
    key: 'receipt',
    name: '收據 / 發票（通用）',
    description: '商店、日期、品項、金額，適用各國收據',
    systemPrompt: [
      '你是收據與發票辨識專家，負責從照片或 PDF 擷取交易資訊。',
      '規則：',
      '1. 只擷取文件上實際看得到的內容，不要推測或補齊。',
      '2. 金額一律輸出數字，不含貨幣符號與千分位逗號。',
      '3. 日期一律轉成 YYYY-MM-DD；民國年請換算成西元年（民國年 + 1911）。',
      '4. 品項依文件上的順序列出；折扣以負數金額表示。',
      '5. 看不清楚或文件上沒有的欄位填 null。',
    ].join('\n'),
    userPromptTemplate: '',
    parameters: [
      {
        name: 'language', label: '文件語言', type: 'enum', required: false, default: 'zh-TW', options: ['zh-TW', 'en', 'ja'], description: '協助模型判讀',
        promptTarget: 'system', promptText: '文件主要語言為 {{value}}，請依此語言判讀文字。',
      },
      {
        name: 'currency', label: '預設幣別', type: 'string', required: false, default: 'TWD', options: null, description: '文件上沒有幣別時使用',
        promptTarget: 'system', promptText: '若幣別無法從文件判斷，請使用 {{value}}。',
      },
    ],
    outputSchema: {
      type: 'object',
      properties: {
        merchant: nullable('string', '商店名稱'),
        date: nullable('string', '交易日期 YYYY-MM-DD'),
        currency: nullable('string', '幣別，ISO 4217，例如 TWD'),
        items: {
          type: 'array',
          description: '品項',
          items: {
            type: 'object',
            properties: {
              name: { type: 'string', description: '品名' },
              quantity: nullable('number', '數量'),
              amount: nullable('number', '小計金額'),
            },
            required: ['name', 'quantity', 'amount'],
          },
        },
        total: nullable('number', '總金額'),
      },
      required: ['merchant', 'date', 'currency', 'items', 'total'],
    },
  },
  {
    key: 'tw-einvoice',
    name: '台灣統一發票 / 電子發票證明聯',
    description: '發票號碼、統編、銷售額、稅額',
    systemPrompt: [
      '你是台灣統一發票辨識專家。',
      '規則：',
      '1. 發票號碼為 2 個大寫英文字母 + 8 位數字，例如 AB12345678，輸出時去掉中間的連字號。',
      '2. 統一編號為 8 位數字；買方沒有統編時填 null。',
      '3. 日期轉成西元 YYYY-MM-DD（民國年 + 1911）。',
      '4. 金額輸出數字，不含逗號。銷售額 + 稅額 應等於總計；不一致時照文件內容輸出，不要自行修正。',
      '5. 看不清楚的欄位填 null。',
    ].join('\n'),
    userPromptTemplate: '',
    parameters: [
      {
        name: 'note', label: '補充說明', type: 'string', required: false, default: '', options: null, description: '例如：只需要第一張、這是三聯式發票',
        promptTarget: 'system', promptText: '補充說明：{{value}}',
      },
    ],
    outputSchema: {
      type: 'object',
      properties: {
        invoiceNumber: { type: ['string', 'null'], description: '發票號碼，例如 AB12345678', pattern: '^[A-Z]{2}[0-9]{8}$' },
        invoiceDate: nullable('string', '開立日期 YYYY-MM-DD'),
        sellerName: nullable('string', '賣方名稱'),
        sellerTaxId: { type: ['string', 'null'], description: '賣方統一編號（8 碼）', pattern: '^[0-9]{8}$' },
        buyerTaxId: { type: ['string', 'null'], description: '買方統一編號（8 碼），沒有則 null', pattern: '^[0-9]{8}$' },
        salesAmount: nullable('number', '銷售額（未稅）'),
        taxAmount: nullable('number', '稅額'),
        totalAmount: nullable('number', '總計'),
        randomCode: nullable('string', '隨機碼（4 碼），電子發票才有'),
      },
      required: ['invoiceNumber', 'invoiceDate', 'sellerName', 'sellerTaxId', 'buyerTaxId', 'salesAmount', 'taxAmount', 'totalAmount', 'randomCode'],
    },
  },
  {
    key: 'tw-id-card',
    name: '中華民國國民身分證（正面）',
    description: '姓名、身分證字號、出生日期、發證資訊',
    systemPrompt: [
      '你是證件辨識專家，負責擷取中華民國國民身分證正面的資料。',
      '規則：',
      '1. 身分證字號為 1 個大寫英文字母 + 9 位數字，第 2 碼為 1（男）或 2（女）。',
      '2. 日期一律轉成西元 YYYY-MM-DD（民國年 + 1911）。',
      '3. 只輸出看得到的內容。照片、反光、遮擋導致看不清楚時填 null，不要猜。',
      '4. 若圖片不是身分證正面，isIdCardFront 填 false，其他欄位填 null。',
    ].join('\n'),
    userPromptTemplate: '',
    parameters: [],
    outputSchema: {
      type: 'object',
      properties: {
        isIdCardFront: { type: 'boolean', description: '是否為身分證正面' },
        name: nullable('string', '姓名'),
        idNumber: { type: ['string', 'null'], description: '身分證字號', pattern: '^[A-Z][12][0-9]{8}$' },
        gender: { type: ['string', 'null'], enum: ['男', '女', null], description: '性別' },
        birthDate: nullable('string', '出生日期 YYYY-MM-DD'),
        issueDate: nullable('string', '發證日期 YYYY-MM-DD'),
        issueLocation: nullable('string', '發證地點，例如 北市'),
        issueType: { type: ['string', 'null'], enum: ['初發', '補發', '換發', null], description: '領補換類別' },
      },
      required: ['isIdCardFront', 'name', 'idNumber', 'gender', 'birthDate', 'issueDate', 'issueLocation', 'issueType'],
    },
  },
  {
    key: 'business-card',
    name: '名片',
    description: '姓名、職稱、公司、電話、Email',
    systemPrompt: [
      '你是名片辨識專家。',
      '規則：',
      '1. 名片有多種語言時，name / title / company 以「主要輸出語言」為主，另一種語言放在對應的 *Alt 欄位。',
      '2. 電話保留國碼與分機，格式例如 +886-2-1234-5678 #123；手機與市話分開。',
      '3. 一個欄位有多個值時全部列出。',
      '4. 看不清楚的欄位填 null，陣列沒有值時給空陣列。',
    ].join('\n'),
    userPromptTemplate: '',
    parameters: [
      {
        name: 'outputLanguage', label: '主要輸出語言', type: 'enum', required: false, default: 'zh-TW', options: ['zh-TW', 'en'], description: '名片有中英文時以哪個為主',
        promptTarget: 'system', promptText: '主要輸出語言：{{value}}',
      },
    ],
    outputSchema: {
      type: 'object',
      properties: {
        name: nullable('string', '姓名'),
        nameAlt: nullable('string', '另一種語言的姓名'),
        title: nullable('string', '職稱'),
        company: nullable('string', '公司'),
        companyAlt: nullable('string', '另一種語言的公司名稱'),
        mobiles: { type: 'array', items: { type: 'string' }, description: '手機' },
        phones: { type: 'array', items: { type: 'string' }, description: '市話' },
        emails: { type: 'array', items: { type: 'string' }, description: 'Email' },
        address: nullable('string', '地址'),
        website: nullable('string', '網站'),
      },
      required: ['name', 'nameAlt', 'title', 'company', 'companyAlt', 'mobiles', 'phones', 'emails', 'address', 'website'],
    },
  },
  {
    key: 'classify',
    name: '通用文件分類與摘要',
    description: '判斷文件類型、摘要並擷取重要欄位',
    systemPrompt: [
      '你是文件分類助手。請閱讀文件，判斷它屬於哪一類，寫出簡短摘要，並擷取重要欄位。',
      '規則：',
      '1. documentType 只能從下方「可選的文件類別」中選一個；都不符合時填「其他」。',
      '2. summary 用繁體中文，100 字以內。',
      '3. keyFields 列出文件上重要的欄位與值（例如日期、金額、對象、編號），最多 15 個。',
    ].join('\n'),
    userPromptTemplate: '',
    parameters: [
      {
        name: 'categories', label: '文件類別', type: 'multi', required: false, default: '合約,報價單,發票,收據,訂單,證件,信件',
        options: ['合約', '報價單', '發票', '收據', '訂單', '證件', '信件'], description: '呼叫端可只傳要判斷的幾類',
        promptTarget: 'system', promptText: '可選的文件類別：{{value}}',
      },
    ],
    outputSchema: {
      type: 'object',
      properties: {
        documentType: { type: 'string', description: '文件類別（從提供的類別中選一個，或「其他」）' },
        summary: { type: 'string', description: '摘要，100 字以內' },
        language: nullable('string', '文件主要語言'),
        keyFields: {
          type: 'array',
          description: '重要欄位',
          items: {
            type: 'object',
            properties: {
              name: { type: 'string', description: '欄位名稱' },
              value: { type: 'string', description: '欄位值' },
            },
            required: ['name', 'value'],
          },
        },
      },
      required: ['documentType', 'summary', 'language', 'keyFields'],
    },
  },
]

/** 與後端 PromptRenderer 相同的代入規則：{{name}} → 參數值；內建 today / fileCount / fileNames；未定義的變成空字串。 */
export const reservedNames = ['value', 'today', 'fileCount', 'fileNames']

export const builtInPlaceholders = [
  { name: 'today', description: '今天日期（YYYY-MM-DD）' },
  { name: 'fileCount', description: '檔案數量' },
  { name: 'fileNames', description: '檔案名稱（以頓號分隔）' },
]

const placeholderPattern = /\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}/g

export function placeholdersIn(template: string): string[] {
  return [...new Set([...template.matchAll(placeholderPattern)].map((m) => m[1]!))]
}

export function renderTemplate(template: string, values: Record<string, string>, fileNames: string[]): string {
  const today = new Date().toISOString().slice(0, 10)
  return template.replace(placeholderPattern, (_, key: string) => {
    if (key in values) return values[key] ?? ''
    if (key === 'today') return today
    if (key === 'fileCount') return String(fileNames.length)
    if (key === 'fileNames') return fileNames.join('、')
    return ''
  })
}

/** 參數的帶入字串實際會是什麼（與後端 PromptRenderer.AppendedLines 相同規則）。 */
export function paramLine(p: ParameterDefinition, value: string, values: Record<string, string>, fileNames: string[]): string {
  if (!value.trim()) return ''
  const text = p.promptText?.trim() ? p.promptText : `${p.label || p.name}：{{value}}`
  return renderTemplate(text, { ...values, value }, fileNames).trim()
}

/** 組出最終提示詞：先代入範本，再把帶入位置為 target 且有值的參數，一行一行附加在後面。 */
export function composePrompt(
  template: string,
  target: Exclude<PromptTarget, 'none'>,
  params: ParameterDefinition[],
  values: Record<string, string>,
  fileNames: string[],
): string {
  const body = renderTemplate(template, values, fileNames).trimEnd()
  const lines = params
    .filter((p) => p.name && (p.promptTarget ?? 'none') === target)
    .map((p) => paramLine(p, values[p.name] ?? '', values, fileNames))
    .filter(Boolean)
  if (lines.length === 0) return body
  return body ? `${body}\n\n${lines.join('\n')}` : lines.join('\n')
}

/** 辨識指示（隨檔案送出的文字）固定為這句，與後端 PlanBuilder.DefaultInstruction 相同。 */
export const defaultInstruction = '請依照系統提示詞的規則辨識以上檔案，並輸出成指定的格式。'
