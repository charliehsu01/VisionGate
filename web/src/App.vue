<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authApi } from '@/api'
import { errorMessage } from '@/api/http'
import Modal from '@/components/Modal.vue'
import Toasts from '@/components/Toasts.vue'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import { useAppStore } from '@/stores/app'

const app = useAppStore()
const route = useRoute()
const router = useRouter()

const logo = new URL('favicon.svg', document.baseURI).toString()
const showShell = computed(() => !route.meta.public && !!app.me)

// 依設定流程排列：連線 → 模型 → 辨識設定 → 實驗室
const nav = [
  { section: '', items: [{ to: '/', label: '總覽', icon: '◧' }] },
  { section: '模型', items: [
    { to: '/connections', label: '① 連線', icon: '⇄' },
    { to: '/models', label: '② 模型', icon: '◆' },
  ] },
  { section: '辨識', items: [
    { to: '/recognizers', label: '③ 辨識設定', icon: '◎' },
    { to: '/playground', label: '實驗室', icon: '▶' },
    { to: '/jobs', label: '辨識紀錄', icon: '☰' },
  ] },
  { section: '整合', items: [
    { to: '/clients', label: '呼叫端', icon: '⚿' },
    { to: '/docs', label: 'API 說明', icon: '❏' },
  ] },
  { section: '系統', items: [{ to: '/settings', label: '系統設定', icon: '⚙' }] },
]

function isActive(to: string) {
  return to === '/' ? route.path === '/' : route.path.startsWith(to)
}

// 第一次登入強制修改密碼
const pw = ref({ current: '', next: '', confirm: '', error: '', busy: false })
const mustChange = computed(() => !!app.me?.mustChangePassword)
const showPw = ref(false)
watch(mustChange, (v) => (showPw.value = v), { immediate: true })

async function changePassword() {
  pw.value.error = ''
  if (pw.value.next !== pw.value.confirm) {
    pw.value.error = '兩次輸入的新密碼不一致。'
    return
  }
  pw.value.busy = true
  try {
    app.me = await authApi.changePassword(pw.value.current, pw.value.next)
    pw.value = { current: '', next: '', confirm: '', error: '', busy: false }
    showPw.value = false
    app.toast('密碼已更新')
  } catch (e) {
    pw.value.error = errorMessage(e)
  } finally {
    pw.value.busy = false
  }
}

async function logout() {
  await app.logout()
  router.push({ name: 'login' })
}
</script>

<template>
  <div v-if="showShell" class="shell">
    <aside class="side">
      <div class="brand">
        <img :src="logo" alt="" />
        <div>
          <div class="name">VisionGate</div>
          <div class="tag">VLM 辨識平台</div>
        </div>
      </div>
      <nav>
        <div v-for="g in nav" :key="g.section" class="group">
          <div v-if="g.section" class="section">{{ g.section }}</div>
          <RouterLink v-for="i in g.items" :key="i.to" :to="i.to" class="item" :class="{ active: isActive(i.to) }">
            <span class="ic">{{ i.icon }}</span>{{ i.label }}
          </RouterLink>
        </div>
      </nav>
      <div class="user">
        <div class="who">
          <div>{{ app.me?.displayName }}</div>
          <div class="faint small">{{ app.me?.username }}</div>
        </div>
        <button class="btn ghost sm" title="修改密碼" @click="showPw = true">🔑</button>
        <button class="btn ghost sm" title="登出" @click="logout">登出</button>
      </div>
    </aside>
    <main class="main">
      <RouterView v-if="!mustChange" />
    </main>
  </div>
  <RouterView v-else />

  <Modal v-if="showPw" :title="mustChange ? '第一次登入，請先修改密碼' : '修改密碼'" width="420px" @close="!mustChange && (showPw = false)">
    <form @submit.prevent="changePassword">
      <div class="field">
        <label>目前密碼</label>
        <input v-model="pw.current" type="password" autocomplete="current-password" required />
      </div>
      <div class="field">
        <label>新密碼</label>
        <input v-model="pw.next" type="password" autocomplete="new-password" minlength="8" required />
        <span class="hint">至少 8 個字元</span>
      </div>
      <div class="field">
        <label>確認新密碼</label>
        <input v-model="pw.confirm" type="password" autocomplete="new-password" required />
      </div>
      <div v-if="pw.error" class="notice error" style="margin-bottom: 12px">{{ pw.error }}</div>
      <div class="row">
        <button v-if="mustChange" type="button" class="btn ghost" @click="logout">登出</button>
        <span class="spacer" />
        <button class="btn primary" :disabled="pw.busy">更新密碼</button>
      </div>
    </form>
  </Modal>
  <Toasts />
  <ConfirmDialog />
</template>

<style scoped>
.shell {
  display: grid;
  grid-template-columns: 220px 1fr;
  height: 100%;
}
.side {
  display: flex;
  flex-direction: column;
  background: var(--side-bg);
  border-right: 1px solid var(--side-border);
  color: var(--side-text);
  overflow-y: auto;
}
.brand {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 18px 16px 14px;
}
.brand img {
  width: 30px;
  height: 30px;
}
.brand .name {
  color: var(--side-heading);
  font-weight: 700;
  font-size: 15px;
  letter-spacing: 0.02em;
}
.brand .tag {
  font-size: 11px;
  color: var(--side-muted);
}
nav {
  flex: 1;
  padding: 4px 8px;
}
.section {
  padding: 14px 10px 6px;
  font-size: 11px;
  font-weight: 600;
  letter-spacing: 0.08em;
  color: var(--side-muted);
}
.item {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 7px 10px;
  border-radius: 6px;
  color: var(--side-text);
  font-size: 13.5px;
}
.item:hover {
  background: var(--side-hover);
  text-decoration: none;
}
.item.active {
  background: var(--side-active-bg);
  color: var(--side-active-text);
  font-weight: 600;
  box-shadow: inset 3px 0 0 var(--side-active-bar);
}
.ic {
  width: 16px;
  text-align: center;
  color: var(--side-icon);
}
.user {
  display: flex;
  align-items: center;
  gap: 4px;
  padding: 12px 12px 14px;
  border-top: 1px solid var(--side-border);
}
.user .who {
  flex: 1;
  min-width: 0;
  color: var(--side-heading);
  font-size: 13px;
}
.user .btn {
  color: var(--side-text);
}
.user .btn:hover {
  background: var(--side-hover);
}
.main {
  overflow-y: auto;
}
</style>
