<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { adminApi } from '@/api'
import { errorMessage } from '@/api/http'
import type { DatabaseInfo, DatabaseProvider, QueueSettings, QuickLoginSettings, SystemInfo, User } from '@/api/types'
import Modal from '@/components/Modal.vue'
import { useAppStore } from '@/stores/app'
import { formatBytes, formatDate, formatRelative } from '@/utils/format'

const app = useAppStore()
const tab = ref<'queue' | 'database' | 'users' | 'login' | 'system'>('queue')

// ---------- 佇列 ----------
const queue = ref<QueueSettings | null>(null)
async function saveQueue() {
  if (!queue.value) return
  try {
    queue.value = await adminApi.saveQueueSettings(queue.value)
    app.toast('已儲存，立即生效')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

// ---------- 資料庫 ----------
const db = ref<DatabaseInfo | null>(null)
const dbForm = ref<{ provider: DatabaseProvider; connectionString: string }>({ provider: 'Sqlite', connectionString: '' })
const dbTest = ref<{ ok: boolean; message: string } | null>(null)
const dbBusy = ref(false)
const sourceLabels: Record<string, string> = {
  environment: '環境變數',
  file: 'data/database.json',
  appsettings: 'appsettings.json',
  default: '預設值',
}
const sqlServerExample = 'Server=sql.example.com,1433;Database=VisionGate;User Id=visiongate;Password=…;TrustServerCertificate=True'

async function testDb() {
  dbBusy.value = true
  dbTest.value = null
  try {
    dbTest.value = await adminApi.testDatabase(dbForm.value.provider, dbForm.value.connectionString)
  } catch (e) {
    dbTest.value = { ok: false, message: errorMessage(e) }
  } finally {
    dbBusy.value = false
  }
}

async function saveDb() {
  if (!confirm('儲存後需要重新啟動服務才會改用新的資料庫。新資料庫會是空的（會自動建立資料表與預設管理員），現有資料不會自動搬移。確定？')) return
  dbBusy.value = true
  try {
    db.value = await adminApi.saveDatabase(dbForm.value.provider, dbForm.value.connectionString)
    app.toast('已儲存，重新啟動服務後生效')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  } finally {
    dbBusy.value = false
  }
}

// ---------- 使用者 ----------
const users = ref<User[]>([])
const userEdit = ref<{ id: string | null; username: string; displayName: string; isEnabled: boolean; password: string } | null>(null)

async function loadUsers() {
  users.value = await adminApi.users()
}

async function saveUser() {
  const u = userEdit.value
  if (!u) return
  try {
    if (u.id) await adminApi.updateUser(u.id, { username: u.username, displayName: u.displayName, isEnabled: u.isEnabled, password: u.password || null })
    else await adminApi.createUser({ username: u.username, displayName: u.displayName, isEnabled: u.isEnabled, password: u.password })
    app.toast('已儲存')
    userEdit.value = null
    await loadUsers()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

async function removeUser(u: User) {
  if (!confirm(`刪除使用者「${u.username}」？`)) return
  try {
    await adminApi.deleteUser(u.id)
    await loadUsers()
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

// ---------- 快速登入 ----------
const quick = ref<QuickLoginSettings | null>(null)
const quickForm = ref({ enabled: true, username: '', password: '' })

async function loadQuick() {
  quick.value = await adminApi.quickLoginSettings()
  quickForm.value = { enabled: quick.value.enabled, username: quick.value.username, password: '' }
}

async function saveQuick() {
  try {
    quick.value = await adminApi.saveQuickLoginSettings({
      enabled: quickForm.value.enabled,
      username: quickForm.value.username,
      password: quickForm.value.password || null,
    })
    quickForm.value.password = ''
    app.toast(quick.value.enabled ? '已儲存，登入頁會顯示「帶入 Demo 帳號」' : '已關閉快速登入')
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
}

// ---------- 系統 ----------
const system = ref<SystemInfo | null>(null)

onMounted(async () => {
  try {
    const [q, d, s] = await Promise.all([adminApi.queueSettings(), adminApi.database(), adminApi.system(), loadUsers(), loadQuick()])
    queue.value = q
    db.value = d
    system.value = s
    dbForm.value.provider = d.provider
  } catch (e) {
    app.toast(errorMessage(e), 'error')
  }
})
</script>

<template>
  <div class="page">
    <div class="page-head">
      <div>
        <h1>系統設定</h1>
      </div>
    </div>

    <div class="card">
      <div class="tabs">
        <button :class="{ active: tab === 'queue' }" @click="tab = 'queue'">佇列與流量</button>
        <button :class="{ active: tab === 'database' }" @click="tab = 'database'">資料庫</button>
        <button :class="{ active: tab === 'users' }" @click="tab = 'users'">使用者</button>
        <button :class="{ active: tab === 'login' }" @click="tab = 'login'">
          登入 <span v-if="quick?.enabled" class="badge warn" style="margin-left: 4px">Demo 開啟中</span>
        </button>
        <button :class="{ active: tab === 'system' }" @click="tab = 'system'">系統資訊</button>
      </div>

      <!-- 佇列 -->
      <div v-if="tab === 'queue' && queue" class="card-body">
        <div class="notice" style="margin-bottom: 16px">
          所有辨識都先進佇列，由固定數量的工作者執行。佇列滿了或呼叫端超過自己的上限時，依呼叫端設定「立即拒絕（429）」或「等候空位」。
          檔案只存在記憶體，不寫入磁碟或資料庫；服務重啟時未完成的工作會標記失敗，需要重新送出。
        </div>
        <h3 style="margin-bottom: 10px">處理能力</h3>
        <div class="grid grid-3" style="gap: 0 16px">
          <div class="field">
            <label>工作者數量（同時執行）</label>
            <input v-model.number="queue.workerCount" type="number" min="1" />
            <span class="hint">每台服務；各模型另有自己的併發上限</span>
          </div>
          <div class="field">
            <label>單一工作逾時（秒）</label>
            <input v-model.number="queue.jobTimeoutSeconds" type="number" min="10" />
            <span class="hint">含所有模型嘗試與修正</span>
          </div>
          <div class="field">
            <label>同步呼叫最多等候（秒）</label>
            <input v-model.number="queue.syncWaitSeconds" type="number" min="0" />
            <span class="hint">逾時改回 202 與工作編號</span>
          </div>
        </div>
        <h3 style="margin: 6px 0 10px">佇列上限</h3>
        <div class="grid grid-3" style="gap: 0 16px">
          <div class="field">
            <label>佇列長度上限（工作數）</label>
            <input v-model.number="queue.maxQueueLength" type="number" min="1" />
          </div>
          <div class="field">
            <label>佇列記憶體上限（MB）</label>
            <input v-model.number="queue.maxQueuedMegabytes" type="number" min="16" />
            <span class="hint">排隊中檔案的總大小</span>
          </div>
          <div class="field">
            <label>「等候」模式最多等（秒）</label>
            <input v-model.number="queue.admissionWaitSeconds" type="number" min="0" />
          </div>
        </div>
        <h3 style="margin: 6px 0 10px">檔案與保存</h3>
        <div class="grid grid-3" style="gap: 0 16px">
          <div class="field">
            <label>單一檔案上限（MB）</label>
            <input v-model.number="queue.maxFileSizeMegabytes" type="number" min="1" />
          </div>
          <div class="field">
            <label>單次最多檔案數</label>
            <input v-model.number="queue.maxFilesPerJob" type="number" min="1" />
            <span class="hint">另受各辨識設定的上限約束</span>
          </div>
          <div class="field">
            <label>辨識紀錄保存天數</label>
            <input v-model.number="queue.resultRetentionDays" type="number" min="0" />
            <span class="hint">0 = 永久保存</span>
          </div>
        </div>
        <button class="btn primary" @click="saveQueue">儲存</button>
      </div>

      <!-- 資料庫 -->
      <div v-else-if="tab === 'database' && db" class="card-body">
        <dl class="kv" style="margin-bottom: 16px">
          <dt>目前使用</dt>
          <dd><strong>{{ db.provider === 'Sqlite' ? 'SQLite（本機檔案）' : 'SQL Server' }}</strong></dd>
          <dt>連線字串</dt>
          <dd class="mono small">{{ db.connectionString }}</dd>
          <dt>設定來源</dt>
          <dd>{{ sourceLabels[db.source] ?? db.source }}</dd>
          <dt>資料資料夾</dt>
          <dd class="mono small">{{ db.dataDirectory }}</dd>
        </dl>
        <div v-if="db.pendingRestart" class="notice warn" style="margin-bottom: 16px">
          已儲存新的資料庫設定（{{ db.pendingProvider }}），重新啟動服務後生效。
        </div>
        <div v-if="db.source === 'environment'" class="notice" style="margin-bottom: 16px">
          資料庫由環境變數 VISIONGATE_DB_PROVIDER / VISIONGATE_DB_CONNECTION 指定，請修改環境變數。
        </div>
        <template v-else>
          <h3 style="margin-bottom: 10px">切換資料庫</h3>
          <div class="field">
            <label>資料庫種類</label>
            <select v-model="dbForm.provider" style="max-width: 320px">
              <option value="Sqlite">SQLite（本機檔案，免安裝）</option>
              <option value="SqlServer">SQL Server（遠端 MSSQL）</option>
            </select>
          </div>
          <div class="field">
            <label>連線字串</label>
            <input
              v-model="dbForm.connectionString"
              class="mono"
              :placeholder="dbForm.provider === 'Sqlite' ? 'Data Source=visiongate.db（相對路徑以資料資料夾為準）' : sqlServerExample"
            />
            <span v-if="dbForm.provider === 'SqlServer'" class="hint">
              資料庫不存在時會自動建立（帳號需有權限）。資料表會在啟動時自動建立 / 升級。API 金鑰加密用的金鑰環也存在同一個資料庫。
            </span>
          </div>
          <div v-if="dbTest" class="notice" :class="dbTest.ok ? 'ok' : 'error'" style="margin-bottom: 12px">{{ dbTest.message }}</div>
          <div class="row">
            <button class="btn" :disabled="dbBusy" @click="testDb">測試連線</button>
            <button class="btn primary" :disabled="dbBusy" @click="saveDb">儲存（重啟後生效）</button>
          </div>
        </template>
      </div>

      <!-- 使用者 -->
      <div v-else-if="tab === 'users'">
        <div class="card-head">
          <span class="muted small">管理介面的使用者（皆為管理員）。新使用者第一次登入需修改密碼。</span>
          <div class="actions">
            <button class="btn sm primary" @click="userEdit = { id: null, username: '', displayName: '', isEnabled: true, password: '' }">＋ 新增使用者</button>
          </div>
        </div>
        <table class="table">
          <thead><tr><th>帳號</th><th>名稱</th><th>狀態</th><th>最後登入</th><th></th></tr></thead>
          <tbody>
            <tr v-for="u in users" :key="u.id" class="clickable" @click="userEdit = { id: u.id, username: u.username, displayName: u.displayName, isEnabled: u.isEnabled, password: '' }">
              <td class="mono">{{ u.username }}</td>
              <td>{{ u.displayName }}</td>
              <td>
                <span class="badge" :class="u.isEnabled ? 'ok' : ''">{{ u.isEnabled ? '啟用' : '停用' }}</span>
                <span v-if="u.mustChangePassword" class="badge warn" style="margin-left: 4px">待改密碼</span>
              </td>
              <td class="small muted">{{ formatRelative(u.lastLoginAt) }}</td>
              <td @click.stop><button v-if="u.id !== app.me?.id" class="btn ghost sm danger" @click="removeUser(u)">刪除</button></td>
            </tr>
          </tbody>
        </table>
      </div>

      <!-- 登入 -->
      <div v-else-if="tab === 'login' && quick" class="card-body" style="max-width: 640px">
        <h3 style="margin-bottom: 10px">快速登入（Demo）</h3>
        <div class="notice warn" style="margin-bottom: 16px">
          開啟時，登入頁會顯示「帶入 Demo 帳號」按鈕，<strong>任何能開啟登入頁的人都能取得這組帳號密碼</strong>。只在示範環境使用，正式上線前請關閉。
        </div>
        <label class="check" style="margin-bottom: 14px">
          <input v-model="quickForm.enabled" type="checkbox" /> 在登入頁顯示「帶入 Demo 帳號」
        </label>
        <div class="field">
          <label>帶入的帳號</label>
          <input v-model="quickForm.username" autocomplete="off" style="max-width: 320px" />
        </div>
        <div class="field">
          <label>帶入的密碼</label>
          <input
            v-model="quickForm.password"
            type="password"
            autocomplete="new-password"
            style="max-width: 320px"
            :placeholder="quick.hasPassword ? '已設定，留空表示不變更' : ''"
          />
          <span class="hint">此帳號修改密碼（包含第一次登入強制修改、管理員重設）時會自動同步，不需要回來改。</span>
        </div>
        <button class="btn primary" @click="saveQuick">儲存</button>
      </div>

      <!-- 系統 -->
      <div v-else-if="tab === 'system' && system" class="card-body">
        <dl class="kv">
          <dt>版本</dt><dd>{{ system.version }}</dd>
          <dt>執行個體</dt><dd>{{ system.instanceName }}</dd>
          <dt>環境</dt><dd>{{ system.environment }}</dd>
          <dt>作業系統</dt><dd>{{ system.operatingSystem }}</dd>
          <dt>執行環境</dt><dd>{{ system.runtime }}</dd>
          <dt>資料庫</dt><dd>{{ system.databaseProvider }}</dd>
          <dt>資料資料夾</dt><dd class="mono small">{{ system.dataDirectory }}</dd>
          <dt>啟動時間</dt><dd>{{ formatDate(system.startedAt) }}</dd>
          <dt>佇列</dt>
          <dd>執行中 {{ system.queue.running }} / {{ system.queue.workerLimit }}，排隊 {{ system.queue.queued }}（{{ formatBytes(system.queue.queuedBytes) }}）</dd>
        </dl>
      </div>
    </div>

    <Modal v-if="userEdit" :title="userEdit.id ? '編輯使用者' : '新增使用者'" width="440px" @close="userEdit = null">
      <div class="field">
        <label>帳號</label>
        <input v-model="userEdit.username" :disabled="!!userEdit.id" autocomplete="off" />
      </div>
      <div class="field">
        <label>顯示名稱</label>
        <input v-model="userEdit.displayName" />
      </div>
      <div class="field">
        <label>{{ userEdit.id ? '重設密碼（留空不變更）' : '初始密碼' }}</label>
        <input v-model="userEdit.password" type="password" autocomplete="new-password" />
        <span class="hint">至少 8 個字元；使用者下次登入時需修改</span>
      </div>
      <label class="check"><input v-model="userEdit.isEnabled" type="checkbox" /> 啟用</label>
      <template #footer>
        <button class="btn" @click="userEdit = null">取消</button>
        <button class="btn primary" @click="saveUser">儲存</button>
      </template>
    </Modal>
  </div>
</template>
