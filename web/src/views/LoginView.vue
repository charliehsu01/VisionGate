<script setup lang="ts">
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { errorMessage } from '@/api/http'
import { useAppStore } from '@/stores/app'

const app = useAppStore()
const router = useRouter()
const route = useRoute()
const username = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)
const logo = new URL('favicon.svg', document.baseURI).toString()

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
    </form>
  </div>
</template>

<style scoped>
.wrap {
  min-height: 100%;
  display: grid;
  place-items: center;
  background: radial-gradient(circle at 30% 20%, #134e4a 0%, #0f172a 55%);
  padding: 20px;
}
.box {
  width: 360px;
  padding: 28px 28px 24px;
}
.head {
  display: flex;
  align-items: center;
  gap: 12px;
  margin-bottom: 22px;
}
.head img {
  width: 40px;
  height: 40px;
}
</style>
