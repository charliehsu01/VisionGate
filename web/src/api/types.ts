// 與後端 DTO 對應（camelCase、enum 為字串）

export type ConnectionKind = 'AzureOpenAi' | 'Foundry' | 'Anthropic' | 'OpenAiCompatible'
export type WireProtocol = 'OpenAiChatCompletions' | 'AnthropicMessages'
export type ConnectionAuthMode = 'ApiKey' | 'EntraId'
export type PdfMode = 'Native' | 'Images'
export type VersionStatus = 'Draft' | 'Published' | 'Archived'
export type ModelStrategy = 'Single' | 'Fallback'
export type OverflowMode = 'Reject' | 'Wait'
export type JobStatus = 'Queued' | 'Running' | 'Succeeded' | 'Failed' | 'Canceled'
export type JobSource = 'Api' | 'Playground'
export type DatabaseProvider = 'Sqlite' | 'SqlServer'

export type Json = unknown

export interface Me {
  id: string
  username: string
  displayName: string
  mustChangePassword: boolean
}

export interface Connection {
  id: string
  name: string
  kind: ConnectionKind
  foundryProtocol: WireProtocol
  protocol: WireProtocol
  endpoint: string
  authMode: ConnectionAuthMode
  hasApiKey: boolean
  apiKeyMasked: string | null
  apiVersion: string | null
  tokenScope: string | null
  effectiveTokenScope: string
  timeoutSeconds: number
  isEnabled: boolean
  notes: string | null
  modelCount: number
  updatedAt: string
}

export interface ConnectionInput {
  name: string
  kind: ConnectionKind
  foundryProtocol: WireProtocol
  endpoint: string
  authMode: ConnectionAuthMode
  apiKey: string | null
  apiVersion: string | null
  tokenScope: string | null
  timeoutSeconds: number
  isEnabled: boolean
  notes: string | null
}

export interface ConnectionTestResult {
  ok: boolean
  message: string
  latencyMs: number
  statusCode: number | null
  models: string[]
}

export interface Model {
  id: string
  name: string
  connectionId: string
  connectionName: string
  connectionKind: ConnectionKind
  protocol: WireProtocol
  modelName: string
  temperature: number | null
  maxOutputTokens: number
  reasoningEffort: string | null
  imageDetail: string
  pdfMode: PdfMode
  pdfDpi: number
  maxPdfPages: number
  maxImageEdge: number
  maxConcurrency: number
  inputCostPerMillion: number | null
  outputCostPerMillion: number | null
  isEnabled: boolean
  notes: string | null
  updatedAt: string
}

export type ModelInput = Omit<Model, 'id' | 'connectionName' | 'connectionKind' | 'protocol' | 'updatedAt'>

export interface ModelTestResult {
  ok: boolean
  latencyMs: number
  output: Json
  error: string | null
  inputTokens: number
  outputTokens: number
}

export interface ParameterDefinition {
  name: string
  label?: string | null
  type: 'string' | 'number' | 'boolean' | 'enum' | 'multi'
  required: boolean
  default?: string | null
  options?: string[] | null
  description?: string | null
  /** 有值時把 promptText 附加到哪裡：none 不附加、system 系統提示詞、user 辨識指示（使用者訊息） */
  promptTarget?: PromptTarget | null
  /** 附加的字串，{{value}} 代表參數值；空白時為「顯示名稱：值」 */
  promptText?: string | null
}

export type PromptTarget = 'none' | 'system' | 'user'

export interface RecognizerSummary {
  id: string
  code: string
  name: string
  description: string | null
  isEnabled: boolean
  publishedVersion: number | null
  hasDraft: boolean
  latestVersion: number
  updatedAt: string
}

export interface RecognizerVersion {
  id: string
  version: number
  status: VersionStatus
  systemPrompt: string
  userPromptTemplate: string
  parameters: ParameterDefinition[]
  outputSchema: Json
  strictSchema: boolean
  modelStrategy: ModelStrategy
  modelIds: string[]
  repairAttempts: number
  maxFiles: number
  confidenceEnabled: boolean
  reviewThreshold: number
  notes: string | null
  createdAt: string
  updatedAt: string
  publishedAt: string | null
}

export interface RecognizerDetail {
  id: string
  code: string
  name: string
  description: string | null
  isEnabled: boolean
  publishedVersion: number | null
  createdAt: string
  updatedAt: string
  versions: RecognizerVersion[]
}

export interface RecognizerInfoInput {
  code: string
  name: string
  description: string | null
  isEnabled: boolean
}

export interface VersionInput {
  systemPrompt: string
  userPromptTemplate: string
  parameters: ParameterDefinition[]
  outputSchema: Json
  strictSchema: boolean
  modelStrategy: ModelStrategy
  modelIds: string[]
  repairAttempts: number
  maxFiles: number
  confidenceEnabled: boolean
  reviewThreshold: number
  notes: string | null
}

export interface Client {
  id: string
  name: string
  description: string | null
  keyPrefix: string
  isEnabled: boolean
  allowedRecognizers: string[]
  allowModelOverride: boolean
  maxPendingJobs: number
  requestsPerMinute: number
  overflowMode: OverflowMode
  callbackUrl: string | null
  hasCallbackSecret: boolean
  createdAt: string
  lastUsedAt: string | null
}

export type ClientInput = Pick<
  Client,
  'name' | 'description' | 'isEnabled' | 'allowedRecognizers' | 'allowModelOverride' | 'maxPendingJobs' | 'requestsPerMinute' | 'overflowMode' | 'callbackUrl'
>

export interface ClientWithSecret {
  client: Client
  apiKey: string | null
  callbackSecret: string | null
}

export interface JobUsage {
  inputTokens: number
  outputTokens: number
  estimatedCost: number | null
}

export interface FieldConfidence {
  path: string
  score: number
  reason: string | null
}

export interface ConfidenceReport {
  overall: number
  modelReported: number | null
  needsReview: boolean
  threshold: number
  fields: FieldConfidence[]
  reasons: string[]
}

export interface PublicJob {
  jobId: string
  status: JobStatus
  recognizer: string
  version: number
  model: string | null
  valid: boolean | null
  result: Json
  validationErrors: string[] | null
  confidence: ConfidenceReport | null
  error: { code: string; message: string } | null
  usage: JobUsage
  warnings: string[]
  createdAt: string
  completedAt: string | null
  queueMs: number | null
  durationMs: number | null
}

export interface Attempt {
  modelId: string
  model: string
  ok: boolean
  valid: boolean | null
  repairs: number
  durationMs: number
  inputTokens: number
  outputTokens: number
  error: string | null
}

export interface PlaygroundRun {
  jobId: string
  label: string
  job: PublicJob
  attempts: Attempt[]
}

export interface JobSummary {
  id: string
  source: JobSource
  clientAppName: string | null
  recognizerCode: string
  version: number
  status: JobStatus
  synchronous: boolean
  modelName: string | null
  isValid: boolean | null
  confidence: number | null
  needsReview: boolean | null
  fileCount: number
  totalBytes: number
  inputTokens: number
  outputTokens: number
  estimatedCost: number | null
  errorCode: string | null
  error: string | null
  createdAt: string
  queueMs: number | null
  durationMs: number | null
}

export interface FileSummary {
  name: string
  mediaType: string
  bytes: number
  pages: number | null
}

export interface JobDetail {
  summary: JobSummary
  parameters: Json
  files: FileSummary[]
  attempts: Attempt[]
  warnings: string[]
  result: Json
  validationErrors: string[]
  confidenceDetail: ConfidenceReport | null
  requestedModel: string | null
  callbackStatus: string | null
  instanceName: string
  startedAt: string | null
  completedAt: string | null
}

export interface Paged<T> {
  items: T[]
  total: number
  page: number
  pageSize: number
}

export interface QueueSnapshot {
  queued: number
  running: number
  workerLimit: number
  queuedBytes: number
  clientsWithPending: number
}

export interface Dashboard {
  last24h: {
    total: number
    succeeded: number
    failed: number
    canceled: number
    inProgress: number
    needsReview: number
    avgConfidence: number | null
    avgDurationMs: number | null
    p95DurationMs: number | null
    inputTokens: number
    outputTokens: number
    estimatedCost: number | null
  }
  hourly: { hour: string; succeeded: number; failed: number }[]
  recognizers: { code: string; total: number; failed: number; avgDurationMs: number | null }[]
  models: { model: string; total: number; failed: number; running: number; waiting: number; limit: number }[]
  queue: QueueSnapshot
  recentFailures: JobSummary[]
}

export interface QueueSettings {
  workerCount: number
  maxQueueLength: number
  maxQueuedMegabytes: number
  admissionWaitSeconds: number
  syncWaitSeconds: number
  jobTimeoutSeconds: number
  maxFileSizeMegabytes: number
  maxFilesPerJob: number
  resultRetentionDays: number
}

export interface DatabaseInfo {
  provider: DatabaseProvider
  connectionString: string
  source: string
  dataDirectory: string
  pendingRestart: boolean
  pendingProvider: DatabaseProvider | null
}

export interface DatabaseTestResult {
  ok: boolean
  message: string
}

export interface User {
  id: string
  username: string
  displayName: string
  isEnabled: boolean
  mustChangePassword: boolean
  createdAt: string
  lastLoginAt: string | null
}

export interface SystemInfo {
  version: string
  instanceName: string
  environment: string
  operatingSystem: string
  runtime: string
  databaseProvider: DatabaseProvider
  dataDirectory: string
  startedAt: string
  queue: QueueSnapshot
}

export interface QuickLoginInfo {
  enabled: boolean
  username: string | null
  password: string | null
}

export interface QuickLoginSettings {
  enabled: boolean
  username: string
  hasPassword: boolean
}
