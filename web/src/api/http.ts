// 以 document.baseURI 組網址：站台放在子路徑（IIS 虛擬目錄）也能正常運作

export class ApiError extends Error {
  status: number
  code: string
  errors: Record<string, string[]>

  constructor(status: number, message: string, code = '', errors: Record<string, string[]> = {}) {
    super(message)
    this.status = status
    this.code = code
    this.errors = errors
  }

  /** 第一個欄位錯誤，或整體訊息。 */
  get detail(): string {
    const first = Object.values(this.errors)[0]?.[0]
    return first && first !== this.message ? `${this.message}（${first}）` : this.message
  }
}

export function siteUrl(path: string): string {
  return new URL(path.replace(/^\//, ''), document.baseURI).toString()
}

type Listener = (error: ApiError) => void
const unauthorizedListeners: Listener[] = []
export function onUnauthorized(listener: Listener) {
  unauthorizedListeners.push(listener)
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const init: RequestInit = { method, credentials: 'same-origin', headers: { Accept: 'application/json' } }
  if (body instanceof FormData) {
    init.body = body
  } else if (body !== undefined) {
    init.body = JSON.stringify(body)
    ;(init.headers as Record<string, string>)['Content-Type'] = 'application/json'
  }

  let response: Response
  try {
    response = await fetch(siteUrl(`api/${path.replace(/^\//, '')}`), init)
  } catch {
    throw new ApiError(0, '無法連線到伺服器。')
  }

  if (response.status === 204) return undefined as T
  const text = await response.text()
  let data: unknown = undefined
  if (text) {
    try {
      data = JSON.parse(text)
    } catch {
      data = text
    }
  }

  if (!response.ok) {
    const problem = (typeof data === 'object' && data !== null ? data : {}) as {
      title?: string
      code?: string
      errors?: Record<string, string[]>
    }
    const message =
      problem.title ??
      (response.status === 401 ? '請先登入。' : response.status === 403 ? '沒有權限。' : `請求失敗（HTTP ${response.status}）。`)
    const error = new ApiError(response.status, message, problem.code ?? '', problem.errors ?? {})
    if (response.status === 401 && !path.startsWith('auth/')) unauthorizedListeners.forEach((l) => l(error))
    throw error
  }
  return data as T
}

export const http = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body ?? {}),
  put: <T>(path: string, body?: unknown) => request<T>('PUT', path, body ?? {}),
  del: <T = void>(path: string) => request<T>('DELETE', path),
}

export function errorMessage(e: unknown): string {
  if (e instanceof ApiError) return e.detail
  if (e instanceof Error) return e.message
  return String(e)
}
