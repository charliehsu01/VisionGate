import type { ConnectionKind, JobStatus, WireProtocol } from '@/api/types'

export function formatDate(value: string | null | undefined): string {
  if (!value) return '—'
  const d = new Date(value)
  if (Number.isNaN(d.getTime())) return '—'
  return d.toLocaleString('zh-TW', { hour12: false })
}

export function formatRelative(value: string | null | undefined): string {
  if (!value) return '從未'
  const diff = (Date.now() - new Date(value).getTime()) / 1000
  if (diff < 60) return '剛剛'
  if (diff < 3600) return `${Math.floor(diff / 60)} 分鐘前`
  if (diff < 86400) return `${Math.floor(diff / 3600)} 小時前`
  return `${Math.floor(diff / 86400)} 天前`
}

export function formatMs(ms: number | null | undefined): string {
  if (ms === null || ms === undefined) return '—'
  if (ms < 1000) return `${Math.round(ms)} ms`
  if (ms < 60_000) return `${(ms / 1000).toFixed(1)} s`
  return `${Math.floor(ms / 60_000)} 分 ${Math.round((ms % 60_000) / 1000)} 秒`
}

export function formatBytes(bytes: number | null | undefined): string {
  if (!bytes) return '0 B'
  const units = ['B', 'KB', 'MB', 'GB']
  let i = 0
  let v = bytes
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024
    i++
  }
  return `${v.toFixed(i === 0 ? 0 : 1)} ${units[i]}`
}

export function formatNumber(n: number | null | undefined): string {
  if (n === null || n === undefined) return '—'
  return n.toLocaleString('zh-TW')
}

export function formatCost(n: number | null | undefined): string {
  if (n === null || n === undefined) return '—'
  return n < 0.01 ? n.toFixed(4) : n.toFixed(2)
}

export const statusLabels: Record<JobStatus, string> = {
  Queued: '排隊中',
  Running: '執行中',
  Succeeded: '成功',
  Failed: '失敗',
  Canceled: '已取消',
}

export const kindLabels: Record<ConnectionKind, string> = {
  AzureOpenAi: 'Azure OpenAI',
  Foundry: 'Microsoft Foundry',
  Anthropic: 'Anthropic Claude',
  OpenAiCompatible: 'OpenAI 相容',
}

export const protocolLabels: Record<WireProtocol, string> = {
  OpenAiChatCompletions: 'OpenAI 相容',
  AnthropicMessages: 'Anthropic Messages',
}

export function prettyJson(value: unknown): string {
  if (value === undefined) return ''
  return JSON.stringify(value, null, 2)
}

export async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text)
    return true
  } catch {
    return false
  }
}
