# VisionGate — VLM 辨識平台

把 VLM（視覺語言模型）辨識包裝成「設定好就能呼叫」的服務：

- **辨識設定**：每個辨識有一個呼叫代碼（例如 `receipt`），包含提示詞、參數、**輸出結構（JSON Schema）**、要用哪些模型。有草稿 / 發佈 / 版本，可切回舊版。
- **多模型**：Azure OpenAI、Microsoft Foundry（OpenAI 系列、開源模型、Claude）、Anthropic Claude，以及任何 OpenAI 相容服務（OpenAI 官方、Google Gemini、OpenRouter、Ollama、LM Studio、vLLM…）。可設備援順序：第一個模型失敗就換下一個。
- **圖片與 PDF**：PNG / JPEG / GIF / WebP / PDF。PDF 依模型設定直接送出（Claude）或在伺服器轉成圖片（GPT 等）。
- **結構化輸出**：OpenAI 走 `response_format: json_schema`、Claude 走 `output_config.format: json_schema`；回來後再驗證一次，不符合就把錯誤回饋給模型修正。
- **信心分數與人工複核**：模型同時回報整體信心與沒把握的欄位，放在回應的 `confidence`（與 `result` 分開，不影響輸出結構）；低於門檻標記 `needsReview`，可在紀錄中篩選待複核。
- **同步 / 非同步 + 流量控制**：所有辨識都先進佇列；每個呼叫端可設「進行中上限」「每分鐘上限」與超量時「立即拒絕（429）」或「等候空位」。完成後可主動通知結果（Webhook，HMAC 簽章）。
- **不保存檔案**：檔案只存在記憶體，處理完即釋放；紀錄只留檔名、大小、頁數。
- **管理介面**：連線、模型、辨識設定、實驗室（多模型並排比較）、呼叫端金鑰、辨識紀錄、總覽、系統設定。
- **資料庫**：預設 SQLite（免安裝），可在介面上切換到遠端 SQL Server。
- **跨平台**：Windows（IIS / Windows 服務）、Linux（systemd / Docker）、macOS。

| 層 | 技術 |
| --- | --- |
| 後端 | .NET 10、ASP.NET Core Minimal API、EF Core 10（SQLite / SQL Server）、Data Protection、PDFium + SkiaSharp |
| 前端 | Vue 3（`<script setup>`）+ TypeScript、Pinia、Vue Router、Vite，不使用 UI 套件 |

架構說明見 [docs/architecture.md](docs/architecture.md)。

---

## 快速開始

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download) 與 Node.js 20.19+。所有指令都在專案根目錄：

| 動作 | macOS / Linux | Windows |
| --- | --- | --- |
| 啟動（前後端一起） | `bash dev.sh` | 雙擊 `dev.bat`（或 `.\dev.ps1`） |
| 停止 | `bash stop.sh` | 雙擊 `stop.bat` |
| 重新啟動 | `bash restart.sh` | 雙擊 `restart.bat` |
| 打包 | `bash publish.sh [linux-x64 \| osx-arm64 \| win-x64]` | `.\publish.ps1 [-Runtime win-x64]` |
| 打包 IIS 部署檔 | `bash publish-iis.sh` | 雙擊 `publish-iis.bat`（或 `.\publish-iis.ps1 [-Deploy D:\VisionGate]`） |
| 產生資料庫 migration | `bash add-migration.sh <名稱>` | `.\add-migration.ps1 <名稱>` |

`dev` 會先檢查 .NET / Node.js 版本與 port（5090、5173）是否被佔用；被佔用時改用 `restart`。Ctrl+C 會一起停止前後端。

- 管理介面：http://localhost:5173（開發模式，API 自動轉到 :5090）
- 預設帳號：`admin` / `VisionGate@admin`，第一次登入會要求修改密碼（可用 `.env` 的 `VISIONGATE_ADMIN_USERNAME` / `VISIONGATE_ADMIN_PASSWORD` 改預設值）
- 資料存在專案根目錄的 `data/`（SQLite 檔案 `visiongate.db`）

### 第一次使用

1. **① 連線**：新增 Azure OpenAI / Foundry / Claude / OpenAI 相容連線，填端點與金鑰（或 Entra ID），按「測試連線」確認。Claude 與 OpenAI 相容連線可在建立時一併建立模型，直接跳到第 3 步。
   OpenAI 相容服務填基底網址（例如 `https://api.openai.com/v1`、`http://localhost:11434/v1`），本機服務可不填金鑰；服務不支援強制 JSON 結構時，平台會自動改用 JSON 模式或提示詞模式，結果一樣由平台驗證。
2. **② 模型**：在連線上新增模型（Azure 填部署名稱，Claude 填模型 ID），按「測試」確認可用。
3. **辨識設定**：系統內建一個範例 `receipt`。到「模型」分頁加入模型 → 「在實驗室試用」→ 沒問題就「發佈」。
4. **呼叫端**：新增呼叫端取得 API 金鑰（只顯示一次）。
5. 呼叫：

```bash
curl -X POST http://localhost:5090/api/v1/recognize/receipt \
  -H 'X-Api-Key: vg_xxxxxxxx' \
  -F 'files=@receipt.jpg' \
  -F 'params={"language":"zh-TW"}'
```

管理介面的「API 說明」頁有完整的呼叫方式、回應格式、錯誤碼與結果通知（Webhook）驗證範例；OpenAPI 規格在 `/openapi/v1.json`。

---

## 呼叫端 API

| 方法 | 路徑 | 說明 |
| --- | --- | --- |
| POST | `/api/v1/recognize/{代碼}` | 同步：等候結果（最多「同步等候秒數」，可用 `?wait=` 縮短），逾時回 202 |
| POST | `/api/v1/jobs/{代碼}` | 非同步：立即回 202 與 `jobId` |
| GET | `/api/v1/jobs/{id}` | 查詢狀態與結果 |
| DELETE | `/api/v1/jobs/{id}` | 取消 |
| GET | `/api/v1/recognizers` | 此金鑰可用的辨識設定（含參數定義與輸出結構） |
| GET | `/api/v1/recognizers/{代碼}` | 單一辨識設定 |

- 認證：`X-Api-Key: vg_…` 或 `Authorization: Bearer vg_…`
- 內容：`multipart/form-data`（檔案欄位可多個、`params` JSON、`model`），或 `application/json`（`files: [{ name, data: base64 }]`）
- 版本：`/recognize/receipt@2` 指定版本，未指定使用對外版本
- 錯誤：ProblemDetails，含 `code`（例如 `queue_full`、`rate_limited`、`invalid_params`）；429 一律帶 `Retry-After`

## 流量控制

```
呼叫 ──► 每分鐘上限（呼叫端）──► 受理檢查 ──────────────► 佇列 ──► 工作者（整台服務）──► 模型併發上限（每個模型）──► 模型服務
         超過：429             · 呼叫端進行中上限          記憶體     同時 N 個                 依服務端配額
                               · 佇列長度 / 記憶體上限
                               超過：拒絕（429）或等候空位
```

| 設定 | 位置 | 說明 |
| --- | --- | --- |
| 工作者數量、佇列長度、佇列記憶體、等候秒數、同步等候秒數、工作逾時、檔案上限、紀錄保存天數 | 系統設定 → 佇列與流量 | 立即生效 |
| 進行中上限、每分鐘上限、超量時拒絕 / 等候 | 呼叫端 | 每個呼叫端各自設定 |
| 同時請求上限 | 模型 | 對應 Azure / Anthropic 的配額 |

檔案只在記憶體中，服務重啟時未完成的工作會標記為 `service_restarted`，呼叫端需要重新送出。

---

## 資料庫

預設 SQLite（`data/visiongate.db`）。切換到 SQL Server 有三種方式（優先順序由高到低）：

1. 環境變數：`VISIONGATE_DB_PROVIDER=SqlServer`、`VISIONGATE_DB_CONNECTION=Server=…;Database=VisionGate;…`
2. 管理介面「系統設定 → 資料庫」：測試連線後儲存，寫入 `data/database.json`，**重新啟動後生效**
3. `appsettings.json` 的 `Database` 區段

資料表在啟動時自動建立 / 升級（資料庫不存在時會嘗試建立）。API 金鑰加密用的 Data Protection 金鑰環也存在同一個資料庫，所以多台部署或換主機都能解密。切換資料庫不會自動搬移資料。

**SQL Server 的 schema**：VisionGate 的資料表（含 `__EFMigrationsHistory`）都建在 `visiongate` schema 底下（`visiongate.Users`、`visiongate.Jobs`…），不放在 `dbo`。建議每個系統用自己的資料庫；若要和其他系統共用同一個資料庫也不會撞名。連線帳號需要能建立 schema 與資料表（例如 `db_owner`，或 `db_ddladmin` 加上 `CREATE SCHEMA` 權限）。

### Migration

兩種資料庫各有自己的 migration 專案（`src/VisionGate.Migrations.Sqlite`、`src/VisionGate.Migrations.SqlServer`）。修改實體後同時產生兩份：

```bash
bash add-migration.sh <名稱>      # macOS / Linux
.\add-migration.ps1 <名稱>        # Windows
```

> 專案剛建立時還沒有 migration，啟動時會改用 `EnsureCreated` 直接建表。正式使用前請先執行一次 `bash add-migration.sh InitialCreate` 並提交產生的檔案，之後的結構變更才能自動升級。

---

## 部署

```bash
bash publish.sh                 # 與平台無關（需安裝 .NET 10 Runtime）→ publish/VisionGate
bash publish.sh linux-x64       # 自含版本（免安裝 Runtime）
bash publish-iis.sh             # IIS 部署包 → publish/VisionGate-iis.zip（可在 Mac 上打包）
.\publish.ps1 -Runtime win-x64  # Windows 自含版本
.\publish-iis.ps1 -Deploy D:\VisionGate   # 在 IIS 主機上直接部署（保留 App_Data 與 .env）
publish-iis.bat D:\VisionGate             # 同上（命令提示字元；以系統管理員身分執行）
```

| 方式 | 說明 |
| --- | --- |
| **IIS** | 安裝 ASP.NET Core Hosting Bundle（.NET 10），用 `publish-iis` 產生的部署包，解壓到站台或虛擬目錄。`web.config` 已設定資料放在 `App_Data`、上傳上限 200 MB。應用程式集區設為「沒有受控碼」。 |
| **Windows 服務** | `.\publish.ps1 -Runtime win-x64`，在輸出資料夾以系統管理員執行 `install-windows-service.ps1`。 |
| **Linux systemd** | 複製到 `/opt/visiongate`，使用 `deploy/visiongate.service`（資料在 `/var/lib/visiongate`）。 |
| **Docker** | `docker compose up -d --build`，資料存在 volume `visiongate-data`。 |

- 站台可放在子路徑（IIS 虛擬目錄自動處理；反向代理請設定 `PathBase`）。
- 在反向代理後面請設定 `ForwardedHeaders:Enabled=true`。
- 多台部署：共用同一個 SQL Server；每台設定不同的 `VISIONGATE_INSTANCE`。佇列與流量上限是每台各自計算。
- 上傳上限：`Limits:MaxRequestBodyMegabytes`（IIS 另需同步修改 `web.config` 的 `maxAllowedContentLength`）。

### 設定與環境變數

| 變數 | 說明 |
| --- | --- |
| `VISIONGATE_DATA_DIR` | 資料資料夾（預設程式目錄下的 `data`） |
| `VISIONGATE_DB_PROVIDER` / `VISIONGATE_DB_CONNECTION` | 資料庫（覆蓋介面設定） |
| `VISIONGATE_ADMIN_USERNAME` / `VISIONGATE_ADMIN_PASSWORD` | 第一次啟動建立的管理員 |
| `VISIONGATE_INSTANCE` | 執行個體名稱（預設主機名稱） |
| `AZURE_TENANT_ID` / `AZURE_CLIENT_ID` / `AZURE_CLIENT_SECRET` | 使用 Entra ID 連 Azure 時（也可用受控識別或 `az login`） |

敏感設定可放 `.env`（參考 `.env.example`，不進版控）。

---

## 專案結構

```
VisionGate/
├── VisionGate.slnx
├── src/
│   ├── VisionGate.Domain/                 實體：連線、模型、辨識設定 / 版本、呼叫端、工作、使用者
│   ├── VisionGate.Application/            商業邏輯（只依賴 Abstractions 介面）
│   │   ├── Abstractions/                  IAppDbContext、IVisionModelClient、IDocumentConverter…
│   │   ├── Processing/                    佇列與受理控制、執行器（備援 / 修正）、工作、實驗室
│   │   ├── Recognizers/                   參數綁定、提示詞範本、JSON Schema 驗證
│   │   ├── Admin/                         連線、模型、辨識設定、呼叫端、紀錄、使用者、總覽
│   │   └── Settings/                      佇列設定
│   ├── VisionGate.Infrastructure/
│   │   ├── Persistence/                   DbContext（SQLite / SQL Server）、資料庫設定、初始化
│   │   ├── Providers/                     OpenAI Chat Completions、Anthropic Messages、Entra ID
│   │   ├── Documents/                     PDF 轉圖（PDFium）、圖片縮放（SkiaSharp）
│   │   ├── Jobs/                          工作分派、結果通知、紀錄清除
│   │   └── Security/                      金鑰加密
│   ├── VisionGate.Migrations.Sqlite/      SQLite migration
│   ├── VisionGate.Migrations.SqlServer/   SQL Server migration
│   └── VisionGate.Api/                    Minimal API、登入、前端託管
├── web/                                   Vue 3 管理介面（build 輸出到 Api/wwwroot）
├── tests/VisionGate.UnitTests/
├── deploy/                                systemd、Windows 服務
├── dev / stop / restart (.sh .ps1 .bat)   啟動、停止、重新啟動
├── publish (.sh .ps1) / publish-iis (.sh .ps1 .bat)   打包
└── add-migration (.sh .ps1)               產生資料庫 migration
```

## 開發指令

```bash
dotnet build VisionGate.slnx && dotnet test VisionGate.slnx
cd web && npm run typecheck && npm run build
```
