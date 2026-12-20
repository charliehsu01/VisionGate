import { defineStore } from 'pinia'
import { ref } from 'vue'
import { authApi } from '@/api'
import type { Me } from '@/api/types'

export interface Toast {
  id: number
  kind: 'ok' | 'error' | 'info'
  text: string
}

export interface ConfirmOptions {
  title: string
  message: string
  /** 確認按鈕文字，預設「確定」 */
  confirmText?: string
  /** 刪除等不可復原的動作：確認按鈕顯示為紅色 */
  danger?: boolean
  /** 無法執行（例如還在使用中）：只顯示說明與「知道了」 */
  blocked?: boolean
}

export const useAppStore = defineStore('app', () => {
  const me = ref<Me | null>(null)
  const loaded = ref(false)
  const toasts = ref<Toast[]>([])
  let seq = 0

  async function loadMe() {
    try {
      me.value = await authApi.me()
    } catch {
      me.value = null
    } finally {
      loaded.value = true
    }
  }

  async function login(username: string, password: string) {
    me.value = await authApi.login(username, password)
  }

  async function logout() {
    await authApi.logout().catch(() => undefined)
    me.value = null
  }

  function toast(text: string, kind: Toast['kind'] = 'ok') {
    const id = ++seq
    toasts.value.push({ id, kind, text })
    setTimeout(() => (toasts.value = toasts.value.filter((t) => t.id !== id)), kind === 'error' ? 6000 : 3000)
  }

  // 站內確認對話框（取代瀏覽器的 confirm()）
  const confirmState = ref<(ConfirmOptions & { resolve: (ok: boolean) => void }) | null>(null)
  function ask(options: ConfirmOptions): Promise<boolean> {
    confirmState.value?.resolve(false)
    return new Promise((resolve) => {
      confirmState.value = { ...options, resolve }
    })
  }
  function answer(ok: boolean) {
    const state = confirmState.value
    confirmState.value = null
    state?.resolve(ok && !state.blocked)
  }

  return { me, loaded, toasts, loadMe, login, logout, toast, confirmState, ask, answer }
})
