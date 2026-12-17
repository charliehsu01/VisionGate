import { createRouter, createWebHistory } from 'vue-router'
import { onUnauthorized } from '@/api/http'
import { useAppStore } from '@/stores/app'

// 路由基底 = <base href>（站台可能在子路徑下）
const base = new URL(document.baseURI).pathname

export const router = createRouter({
  history: createWebHistory(base),
  routes: [
    { path: '/login', name: 'login', component: () => import('@/views/LoginView.vue'), meta: { public: true } },
    { path: '/', name: 'dashboard', component: () => import('@/views/DashboardView.vue'), meta: { title: '總覽' } },
    { path: '/recognizers', name: 'recognizers', component: () => import('@/views/RecognizersView.vue'), meta: { title: '辨識設定' } },
    { path: '/recognizers/:id', name: 'recognizer', component: () => import('@/views/RecognizerEditView.vue'), meta: { title: '辨識設定' } },
    { path: '/playground', name: 'playground', component: () => import('@/views/PlaygroundView.vue'), meta: { title: '測試台' } },
    { path: '/models', name: 'models', component: () => import('@/views/ModelsView.vue'), meta: { title: '模型' } },
    { path: '/connections', name: 'connections', component: () => import('@/views/ConnectionsView.vue'), meta: { title: '模型連線' } },
    { path: '/clients', name: 'clients', component: () => import('@/views/ClientsView.vue'), meta: { title: '呼叫端' } },
    { path: '/jobs', name: 'jobs', component: () => import('@/views/JobsView.vue'), meta: { title: '辨識紀錄' } },
    { path: '/docs', name: 'docs', component: () => import('@/views/ApiDocsView.vue'), meta: { title: 'API 說明' } },
    { path: '/settings', name: 'settings', component: () => import('@/views/SettingsView.vue'), meta: { title: '系統設定' } },
    { path: '/:pathMatch(.*)*', redirect: '/' },
  ],
})

router.beforeEach(async (to) => {
  const app = useAppStore()
  if (!app.loaded) await app.loadMe()
  if (!to.meta.public && !app.me) return { name: 'login', query: to.fullPath !== '/' ? { next: to.fullPath } : {} }
  if (to.name === 'login' && app.me) return { name: 'dashboard' }
  return true
})

router.afterEach((to) => {
  document.title = to.meta.title ? `${to.meta.title as string} · VisionGate` : 'VisionGate'
})

onUnauthorized(() => {
  const app = useAppStore()
  app.me = null
  if (router.currentRoute.value.name !== 'login') router.push({ name: 'login' })
})
