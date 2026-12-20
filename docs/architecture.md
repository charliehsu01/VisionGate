# VisionGate 架構說明

一句話：**辨識設定決定「怎麼問、要什麼格式、問誰」，佇列決定「什麼時候問」，協定 adapter 負責「怎麼跟模型講話」。**

## 1. 核心概念

| 名詞 | 意思 | 例子 |
|---|---|---|
| **連線** | 一組端點 + 認證（API 金鑰或 Entra ID）。決定使用哪一種協定 | `azure-eastus`（Azure OpenAI）、`foundry-claude`（Foundry，Anthropic 協定）、`openai`（OpenAI 相容，`https://api.openai.com/v1`） |
| **模型** | 連線上的部署 / 模型 ID + 預設參數 + 併發上限 + PDF 處理方式 | `gpt-vision` → 部署 `gpt-5-mini`，PDF 轉圖 150 DPI |
| **辨識設定** | 呼叫代碼 + 版本 | `receipt` |
| **版本** | 系統提示詞、辨識指示（使用者訊息範本）、參數定義、輸出 JSON Schema、模型清單與策略、修正次數 | `receipt` v3（草稿）、v2（對外）、v1（封存） |
| **呼叫端** | 一把 API 金鑰 + 可用辨識 + 流量上限 + 超量處理方式 + 結果通知網址 | `ERP` |
| **工作** | 一次辨識。只記錄檔案摘要，不保存檔案 | 狀態、模型嘗試、結果、token、耗時 |

## 2. 一次辨識的流程

```mermaid
sequenceDiagram
    participant C as 呼叫端
    participant API as /api/v1
    participant Q as JobQueue（記憶體）
    participant W as JobDispatcher（工作者）
    participant X as RecognitionExecutor
    participant M as 模型服務
    participant DB as 資料庫

    C->>API: POST /recognize/receipt（檔案 + 參數）
    API->>API: 驗證 API 金鑰、檔頭判斷檔案類型
    API->>API: 解析版本、檢查參數、選模型、每分鐘上限
    API->>Q: 受理（呼叫端進行中上限、佇列長度 / 記憶體上限）
    Note over API,Q: 超過：拒絕 → 429<br/>或等候空位（最多 N 秒）
    API->>DB: 建立工作（Queued，只存檔案摘要）
    API->>Q: 排入佇列
    W->>Q: 取出（同時最多「工作者數量」個）
    W->>DB: Running
    W->>X: 執行
    loop 依模型順序（備援）
        X->>X: 準備內容：圖片縮小、PDF 原生或轉圖
        X->>M: 結構化輸出請求（等待模型併發上限）
        M-->>X: JSON
        X->>X: JSON Schema 驗證，不符則回饋修正
    end
    X-->>W: 結果
    W->>DB: Succeeded / Failed（結果、token、嘗試紀錄）
    W->>Q: 釋放檔案記憶體與名額
    API-->>C: 200（同步等候內完成）或 202 + jobId
    W-->>C: 非同步：POST 結果通知網址（HMAC 簽章）
```

## 3. 模型協定

```mermaid
flowchart LR
    subgraph 連線種類
        AO[Azure OpenAI]
        FO[Foundry：OpenAI 相容]
        FA[Foundry：Claude]
        AN[Anthropic]
        OC[OpenAI 相容：OpenAI、Gemini、Ollama、vLLM…]
    end
    AO --> P1
    FO --> P1
    OC --> P1
    FA --> P2
    AN --> P2
    P1["OpenAiChatClient<br/>/openai/v1/chat/completions<br/>（或 /openai/deployments/…?api-version=、<br/>OpenAI 相容：{基底網址}/chat/completions）<br/>response_format: json_schema"]
    P2["AnthropicMessagesClient<br/>/v1/messages 或 /anthropic/v1/messages<br/>output_config.format: json_schema"]
```

| 項目 | OpenAI 相容 | Anthropic Messages |
|---|---|---|
| 結構化輸出 | `response_format: { type: json_schema, strict }` | `output_config.format`（json_schema）；送出前自動補 additionalProperties=false、移除數值 / 長度限制 |
| 圖片 | `image_url`（data URL，`detail`） | `image`（base64） |
| PDF | `file`（需模型支援）或伺服器轉圖 | `document`（原生）或伺服器轉圖 |
| 認證 | `api-key` 或 Entra ID Bearer | `x-api-key` 或 Entra ID Bearer（Foundry） |
| 重試 | 429 / 5xx 依 Retry-After 退避，最多 3 次 | 同左 |

## 4. 流量控制

| 層級 | 範圍 | 超過時 |
|---|---|---|
| 每分鐘請求上限 | 每個呼叫端 | 立即 429 |
| 進行中工作上限 | 每個呼叫端（排隊 + 執行中） | 依呼叫端設定：拒絕（429）或等候空位 |
| 佇列長度、佇列記憶體 | 整台服務 | 同上 |
| 工作者數量 | 整台服務同時執行的工作 | 排隊 |
| 模型併發上限 | 每個模型 | 等待（不拒絕） |
| 同步等候秒數 | 每個同步請求 | 回 202 + jobId，之後查詢 |

佇列在記憶體中（`System.Threading.Channels`），所以：

- 檔案不落地；服務重啟時未完成的工作標記為 `service_restarted`。
- 多台部署時每台各自計算上限；工作狀態在共用資料庫，任何一台都能查詢。

## 5. 資料存放

| 資料 | 位置 |
|---|---|
| 連線、模型、辨識設定 / 版本、呼叫端、使用者、系統設定、工作紀錄 | 資料庫（SQLite 或 SQL Server） |
| Data Protection 金鑰環（加密 API 金鑰用） | 同一個資料庫的 `DataProtectionKeys` 資料表 |
| 資料庫設定 | `data/database.json`（或環境變數） |
| 呼叫端的檔案 | **不保存**（只在記憶體中） |

工作紀錄依「保存天數」每小時清除。

## 6. 程式結構

```mermaid
flowchart TB
    WEB["web/（Vue 3 + TS + Pinia）"] -->|/api/admin（Cookie）| API
    CLI["呼叫端"] -->|/api/v1（API 金鑰）| API
    subgraph BE["後端（.NET 10）"]
        API["VisionGate.Api<br/>Minimal API、登入、前端託管、例外處理"] --> INF
        API --> APP
        INF["VisionGate.Infrastructure<br/>Persistence · Providers · Documents · Jobs · Security"] --> APP
        MIG["Migrations.Sqlite / Migrations.SqlServer"] --> INF
        APP["VisionGate.Application<br/>Processing（佇列、執行器）· Recognizers · Admin · Settings"] --> DOM
        DOM["VisionGate.Domain<br/>實體（無相依）"]
    end
```

## 7. 設計取捨

| 決定 | 原因 | 代價 |
|---|---|---|
| 檔案只在記憶體 | 不保存客戶文件，降低資安與法遵負擔 | 重啟會遺失未完成的工作；以佇列記憶體上限保護 |
| 記憶體佇列，不用外部 MQ | 部署簡單（單一程式 + 資料庫） | 每台各自計算上限；需要跨機器排程時再換成 Redis / Service Bus |
| 依協定寫 adapter | Foundry 同時提供 OpenAI 與 Anthropic 協定，兩個 adapter 涵蓋所有來源 | 協定專屬功能（例如 Responses API）需要另外擴充 |
| 輸出結構由模型端約束 + 伺服器端驗證 | 模型端約束減少錯誤，伺服器端驗證保證呼叫端拿到的格式 | 自製驗證器只支援常用的 JSON Schema 子集 |
| 版本化辨識設定 | 修改提示詞不影響正在使用的呼叫端，可回到舊版 | 需要「發佈」一步 |
| 資料庫設定存檔案 | 設定本身不能存在要切換的資料庫裡 | 切換後需重新啟動 |
