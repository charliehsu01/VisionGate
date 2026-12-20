// 資料庫連線字串：表單欄位 ⇄ 連線字串
import type { DatabaseProvider } from '@/api/types'

export type SqlAuth = 'sql' | 'windows' | 'entra'

export interface DbFields {
  // SQLite
  file: string
  // SQL Server
  host: string
  port: string
  database: string
  auth: SqlAuth
  username: string
  password: string
  encrypt: boolean
  trustServerCertificate: boolean
  timeout: string
}

export const defaultDbFields = (): DbFields => ({
  file: 'visiongate.db',
  host: '',
  port: '1433',
  database: 'VisionGate',
  auth: 'sql',
  username: '',
  password: '',
  encrypt: true,
  trustServerCertificate: true,
  timeout: '30',
})

/** 值含有 ; = 引號或前後空白時加上引號 */
function quote(value: string): string {
  if (!/[;="']|^\s|\s$/.test(value)) return value
  return `"${value.replace(/"/g, '""')}"`
}

export function buildConnectionString(provider: DatabaseProvider, f: DbFields): string {
  if (provider === 'Sqlite') return `Data Source=${quote(f.file.trim() || 'visiongate.db')}`

  const host = f.host.trim()
  // 有指定執行個體（server\instance）時通常走 SQL Browser，不加連接埠；連接埠為預設 1433 也省略
  const port = f.port.trim()
  const server = host && port && port !== '1433' && !host.includes('\\') ? `${host},${port}` : host
  const parts: string[] = [`Server=${quote(server)}`, `Database=${quote(f.database.trim() || 'VisionGate')}`]
  if (f.auth === 'sql') {
    parts.push(`User Id=${quote(f.username.trim())}`, `Password=${quote(f.password)}`)
  } else if (f.auth === 'windows') {
    parts.push('Integrated Security=True')
  } else {
    parts.push('Authentication=Active Directory Default')
  }
  parts.push(`Encrypt=${f.encrypt ? 'True' : 'False'}`)
  if (f.trustServerCertificate) parts.push('TrustServerCertificate=True')
  const timeout = Number(f.timeout)
  if (Number.isFinite(timeout) && timeout > 0 && timeout !== 15) parts.push(`Connect Timeout=${Math.round(timeout)}`)
  return parts.join(';')
}

/** 顯示用：密碼以 ******** 取代 */
export function maskConnectionString(cs: string): string {
  return cs.replace(/((?:^|;)\s*(?:Password|Pwd)\s*=\s*)("(?:[^"]|"")*"|[^;]*)/gi, '$1********')
}

/** 解析連線字串（鍵不分大小寫，支援引號）。 */
export function parseConnectionString(cs: string): Record<string, string> {
  const result: Record<string, string> = {}
  let i = 0
  while (i < cs.length) {
    const eq = cs.indexOf('=', i)
    if (eq < 0) break
    const key = cs.slice(i, eq).trim().toLowerCase()
    let j = eq + 1
    while (cs[j] === ' ') j++
    let value = ''
    const q = cs[j]
    if (q === '"' || q === "'") {
      j++
      while (j < cs.length) {
        if (cs[j] === q && cs[j + 1] === q) {
          value += q
          j += 2
        } else if (cs[j] === q) {
          j++
          break
        } else value += cs[j++]
      }
      const semi = cs.indexOf(';', j)
      i = semi < 0 ? cs.length : semi + 1
    } else {
      const semi = cs.indexOf(';', j)
      value = cs.slice(j, semi < 0 ? cs.length : semi).trim()
      i = semi < 0 ? cs.length : semi + 1
    }
    if (key) result[key] = value
  }
  return result
}

const truthy = (v: string | undefined) => !!v && ['true', 'yes', 'sspi', 'mandatory', 'strict'].includes(v.toLowerCase())

/** 從現有連線字串帶回表單（密碼被遮蔽時留空）。 */
export function fieldsFromConnectionString(provider: DatabaseProvider, cs: string): DbFields {
  const f = defaultDbFields()
  const kv = parseConnectionString(cs)
  if (provider === 'Sqlite') {
    f.file = kv['data source'] ?? kv['datasource'] ?? kv['filename'] ?? f.file
    return f
  }
  let server = kv['server'] ?? kv['data source'] ?? kv['address'] ?? kv['addr'] ?? ''
  server = server.replace(/^tcp:/i, '')
  const comma = server.lastIndexOf(',')
  if (comma > 0) {
    f.port = server.slice(comma + 1).trim()
    server = server.slice(0, comma)
  }
  f.host = server.trim()
  f.database = kv['database'] ?? kv['initial catalog'] ?? f.database
  if (truthy(kv['integrated security'] ?? kv['trusted_connection'])) f.auth = 'windows'
  else if ((kv['authentication'] ?? '').toLowerCase().startsWith('active directory')) f.auth = 'entra'
  else f.auth = 'sql'
  f.username = kv['user id'] ?? kv['uid'] ?? kv['user'] ?? ''
  const pwd = kv['password'] ?? kv['pwd'] ?? ''
  f.password = /^\*+$/.test(pwd) ? '' : pwd
  if (kv['encrypt'] !== undefined) f.encrypt = truthy(kv['encrypt'])
  if (kv['trustservercertificate'] !== undefined) f.trustServerCertificate = truthy(kv['trustservercertificate'])
  f.timeout = kv['connect timeout'] ?? kv['connection timeout'] ?? kv['timeout'] ?? f.timeout
  return f
}
