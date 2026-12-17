<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authApi } from '@/api'
import { errorMessage } from '@/api/http'
import type { QuickLoginInfo } from '@/api/types'
import { useAppStore } from '@/stores/app'

const app = useAppStore()
const router = useRouter()
const route = useRoute()
const username = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)
const logo = new URL('favicon.svg', document.baseURI).toString()
const quick = ref<QuickLoginInfo | null>(null)

onMounted(async () => {
  try {
    quick.value = await authApi.quickLogin()
  } catch {
    quick.value = null
  }
})

function fillDemo() {
  if (!quick.value?.enabled) return
  username.value = quick.value.username ?? ''
  password.value = quick.value.password ?? ''
  error.value = ''
}

async function submit() {
  error.value = ''
  busy.value = true
  try {
    await app.login(username.value, password.value)
    const next = typeof route.query.next === 'string' && route.query.next.startsWith('/') ? route.query.next : '/'
    router.replace(next)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="wrap">
    <form class="card box" @submit.prevent="submit">
      <div class="head">
        <img :src="logo" alt="" />
        <div>
          <h1>VisionGate</h1>
          <div class="muted small">VLM 辨識平台 · 管理介面</div>
        </div>
      </div>
      <div class="field">
        <label>帳號</label>
        <input v-model="username" autocomplete="username" autofocus required />
      </div>
      <div class="field">
        <label>密碼</label>
        <input v-model="password" type="password" autocomplete="current-password" required />
      </div>
      <div v-if="error" class="notice error" style="margin-bottom: 14px">{{ error }}</div>
      <button class="btn primary" style="width: 100%; height: 38px" :disabled="busy">登入</button>
      <template v-if="quick?.enabled">
        <button type="button" class="btn demo" @click="fillDemo">帶入 Demo 帳號</button>
        <div class="faint small" style="text-align: center; margin-top: 8px">示範用，正式上線請到「系統設定 → 登入」關閉</div>
      </template>
    </form>
  </div>
</template>

<style scoped>
.wrap {
  min-height: 100%;
  display: grid;
  place-items: center;
  background: var(--login-bg);
  padding: 20px;
}
.box {
  width: 360px;
  border-color: var(--border);
  box-shadow: 0 16px 48px rgb(0 0 0 / 18%);
  padding: 28px 28px 24px;
}
.head {
  display: flex;
  align-items: center;
  gap: 12px;
  margin-bottom: 22px;
}
.demo {
  width: 100%;
  height: 36px;
  margin-top: 10px;
  border-style: dashed;
  color: var(--accent-text);
}
.head img {
  width: 40px;
  height: 40px;
}
</style>
