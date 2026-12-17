# VisionGate — 給 Claude Code 的專案說明

VLM 辨識平台：管理者設定「辨識設定」（提示詞、參數、輸出 JSON Schema、模型清單），呼叫端以代碼呼叫；支援 Azure OpenAI、Microsoft Foundry、Anthropic Claude，圖片與 PDF。架構見 docs/architecture.md，使用方式見 README.md。

## 架構原則（修改時務必維持）

1. **分層相依**：`Api → Infrastructure → Application → Domain`。Application 只依賴 `Application/Abstractions` 的介面（`IAppDbContext`、`IVisionModelClient`、`IDocumentConverter`…），不可直接引用 HttpClient 實作、PDFium、SkiaSharp 或特定資料庫提供者。
2. **不保存檔案**：呼叫端的檔案只存在記憶體（`QueuedJob.Files`），工作結束由 `JobQueue.Finish` 釋放。資料庫只記檔案摘要（名稱、類型、大小、頁數）。不要新增任何把檔案寫入磁碟、資料庫或日誌的程式。
3. **所有 API 辨識都經過佇列**：`JobService.SubmitAsync` → 速率限制 → `JobQueue.AdmitAsync`（受理檢查）→ `JobDispatcher` 依工作者數量執行。測試台（`PlaygroundService`）不經佇列，但仍受模型併發上限約束。
4. **協定而不是廠商**：模型 client 依 `WireProtocol` 區分（`OpenAiChatCompletions`、`AnthropicMessages`）。Foundry 的 Claude 走 Anthropic 協定（`/anthropic/v1/messages`）、其他走 OpenAI v1（`/openai/v1`）。不要接已淘汰的 Foundry `/models` 推論 API。
5. **輸出一律驗證**：模型回傳後必經 `SchemaValidator.Validate`；不符合時依 `RepairAttempts` 回饋修正，仍不符合則換下一個模型（備援）或回 `invalid_output`。
6. **兩種資料庫**：同一個 `VisionGateDbContext` 支援 SQLite 與 SQL Server。會建索引的字串必須 `HasMaxLength`；SQLite 的 DateTimeOffset / decimal 由 `ConfigureConventions` 轉換。改實體後用 `scripts/add-migration.sh <名稱>` **同時**產生兩份 migration。
7. **機密**：API 金鑰、回呼密鑰以 `ISecretProtector`（Data Protection，金鑰環存在同一個資料庫）加密；回應只顯示遮罩。呼叫端 API 金鑰只存 SHA-256。
8. **權限**：`/api/admin/*` 需登入（Cookie，`Policies.Admin`）；`/api/v1/*` 用 API 金鑰（`PublicEndpoints.ApiKeyFilter`）。回呼網址只能由管理員設定（避免 SSRF），呼叫端不能在請求中指定。
9. **跨平台**：Windows / Linux / macOS 都要能跑。路徑一律 `Path.Combine`、不依賴大小寫不敏感的檔案系統；腳本同時提供 `.sh` 與 `.ps1`。

## 擴充點

- 新模型協定：實作 `IVisionModelClient`（`Infrastructure/Providers`），在 `VisionClientFactory` 加分支，`Domain/Connections/WireProtocol` 加值，前端 `ConnectionsView.vue` 加選項。
- 新檔案類型：`FileInspector.Detect`（檔頭判斷）、`RecognitionExecutor.BuildContent`、前端 `FileDrop.vue` 的 accept。
- 新設定項：`QueueSettings`（含 `Normalize` 範圍）、前端 `SettingsView.vue`、`api/types.ts`。
- DTO 變動要同步：`Application/**/*.cs` 的 record、`web/src/api/types.ts`、README（若影響呼叫端 API）、`ApiDocsView.vue`。

## 指令

```bash
./dev.sh                                   # API :5090 + 前端 :5173（Windows：.\dev.ps1）
dotnet build VisionGate.slnx && dotnet test VisionGate.slnx
cd web && npm run typecheck && npm run build
scripts/add-migration.sh <名稱>             # SQLite + SQL Server migration
```

## 慣例

- C#：file-scoped namespace、primary constructor、nullable 開啟、`AppJson.Options`（camelCase、enum 字串、中文不跳脫）。
- 錯誤：拋 `AppValidationException`（400，可帶 `Code` 與欄位錯誤）、`NotFoundException`、`ConflictException`、`ForbiddenException`、`AdmissionRejectedException`（429）；`ApiExceptionHandler` 轉成 ProblemDetails（含 `code`）。
- 前端：Vue 3 `<script setup lang="ts">`、Pinia（`stores/app.ts`）、不使用 UI 套件，樣式變數在 `styles/global.css`。API 網址一律用 `siteUrl()`（支援子路徑部署）。
- 介面文字、錯誤訊息、註解一律繁體中文。
