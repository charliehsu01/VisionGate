import { defineStore } from 'pinia'
import { ref } from 'vue'
import { authApi } from '@/api'
import type { Me } from '@/api/types'

export interface Toast {
  id: number
  kind: 'ok' | 'error' | 'info'
  text: string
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

  return { me, loaded, toasts, loadMe, login, logout, toast }
})
