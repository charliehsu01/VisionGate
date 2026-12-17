import { http } from './http'
import type {
  Client,
  ClientInput,
  ClientWithSecret,
  Connection,
  ConnectionInput,
  ConnectionTestResult,
  Dashboard,
  DatabaseInfo,
  DatabaseProvider,
  DatabaseTestResult,
  JobDetail,
  JobSummary,
  Me,
  Model,
  ModelInput,
  ModelTestResult,
  Paged,
  PlaygroundRun,
  PublicJob,
  QuickLoginInfo,
  QuickLoginSettings,
  QueueSettings,
  RecognizerDetail,
  RecognizerInfoInput,
  RecognizerSummary,
  SystemInfo,
  User,
  VersionInput,
} from './types'

export const authApi = {
  me: () => http.get<Me>('auth/me'),
  quickLogin: () => http.get<QuickLoginInfo>('auth/quick-login'),
  login: (username: string, password: string) => http.post<Me>('auth/login', { username, password }),
  logout: () => http.post<void>('auth/logout'),
  changePassword: (currentPassword: string, newPassword: string) =>
    http.post<Me>('auth/change-password', { currentPassword, newPassword }),
}

export const adminApi = {
  dashboard: () => http.get<Dashboard>('admin/dashboard'),
  system: () => http.get<SystemInfo>('admin/system'),

  connections: () => http.get<Connection[]>('admin/connections'),
  saveConnection: (id: string | null, input: ConnectionInput) =>
    id ? http.put<Connection>(`admin/connections/${id}`, input) : http.post<Connection>('admin/connections', input),
  deleteConnection: (id: string) => http.del(`admin/connections/${id}`),
  testConnection: (id: string) => http.post<ConnectionTestResult>(`admin/connections/${id}/test`),
  testConnectionInput: (id: string | null, input: ConnectionInput) =>
    http.post<ConnectionTestResult>('admin/connections/test', { id, input }),

  models: () => http.get<Model[]>('admin/models'),
  saveModel: (id: string | null, input: ModelInput) =>
    id ? http.put<Model>(`admin/models/${id}`, input) : http.post<Model>('admin/models', input),
  deleteModel: (id: string) => http.del(`admin/models/${id}`),
  testModel: (id: string) => http.post<ModelTestResult>(`admin/models/${id}/test`),

  recognizers: () => http.get<RecognizerSummary[]>('admin/recognizers'),
  recognizer: (id: string) => http.get<RecognizerDetail>(`admin/recognizers/${id}`),
  createRecognizer: (input: RecognizerInfoInput) => http.post<RecognizerDetail>('admin/recognizers', input),
  updateRecognizer: (id: string, input: RecognizerInfoInput) => http.put<RecognizerDetail>(`admin/recognizers/${id}`, input),
  deleteRecognizer: (id: string) => http.del(`admin/recognizers/${id}`),
  createDraft: (id: string) => http.post<RecognizerDetail>(`admin/recognizers/${id}/draft`),
  saveDraft: (id: string, input: VersionInput) => http.put<RecognizerDetail>(`admin/recognizers/${id}/draft`, input),
  discardDraft: (id: string) => http.del<RecognizerDetail>(`admin/recognizers/${id}/draft`),
  publish: (id: string) => http.post<RecognizerDetail>(`admin/recognizers/${id}/publish`),
  activate: (id: string, version: number) => http.post<RecognizerDetail>(`admin/recognizers/${id}/versions/${version}/activate`),

  clients: () => http.get<Client[]>('admin/clients'),
  createClient: (input: ClientInput) => http.post<ClientWithSecret>('admin/clients', input),
  updateClient: (id: string, input: ClientInput) => http.put<Client>(`admin/clients/${id}`, input),
  deleteClient: (id: string) => http.del(`admin/clients/${id}`),
  regenerateKey: (id: string) => http.post<ClientWithSecret>(`admin/clients/${id}/regenerate-key`),
  regenerateCallbackSecret: (id: string) => http.post<ClientWithSecret>(`admin/clients/${id}/regenerate-callback-secret`),

  jobs: (query: Record<string, string | number | undefined>) => {
    const qs = new URLSearchParams()
    Object.entries(query).forEach(([k, v]) => {
      if (v !== undefined && v !== '') qs.set(k, String(v))
    })
    return http.get<Paged<JobSummary>>(`admin/jobs?${qs.toString()}`)
  },
  job: (id: string) => http.get<JobDetail>(`admin/jobs/${id}`),
  cancelJob: (id: string) => http.post<PublicJob>(`admin/jobs/${id}/cancel`),

  playground: (form: FormData) => http.post<PlaygroundRun[]>('admin/playground', form),

  queueSettings: () => http.get<QueueSettings>('admin/settings/queue'),
  saveQueueSettings: (s: QueueSettings) => http.put<QueueSettings>('admin/settings/queue', s),
  quickLoginSettings: () => http.get<QuickLoginSettings>('admin/settings/quick-login'),
  saveQuickLoginSettings: (input: { enabled: boolean; username: string; password: string | null }) =>
    http.put<QuickLoginSettings>('admin/settings/quick-login', input),
  database: () => http.get<DatabaseInfo>('admin/settings/database'),
  testDatabase: (provider: DatabaseProvider, connectionString: string) =>
    http.post<DatabaseTestResult>('admin/settings/database/test', { provider, connectionString }),
  saveDatabase: (provider: DatabaseProvider, connectionString: string) =>
    http.put<DatabaseInfo>('admin/settings/database', { provider, connectionString }),

  users: () => http.get<User[]>('admin/users'),
  createUser: (input: { username: string; displayName: string; isEnabled: boolean; password: string }) =>
    http.post<User>('admin/users', input),
  updateUser: (id: string, input: { username: string; displayName: string; isEnabled: boolean; password: string | null }) =>
    http.put<User>(`admin/users/${id}`, input),
  deleteUser: (id: string) => http.del(`admin/users/${id}`),
}
