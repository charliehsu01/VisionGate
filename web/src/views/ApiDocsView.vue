<script setup lang="ts">
import { siteUrl } from '@/api/http'

const base = siteUrl('api/v1').replace(/\/$/, '')
const openapi = siteUrl('openapi/v1.json')

const syncExample = `curl -X POST '${base}/recognize/receipt' \\
  -H 'X-Api-Key: vg_xxxxxxxx' \\
  -F 'files=@receipt.jpg' \\
  -F 'params={"language":"zh-TW"}'`

const jsonExample = `curl -X POST '${base}/recognize/receipt?wait=30' \\
  -H 'X-Api-Key: vg_xxxxxxxx' \\
  -H 'Content-Type: application/json' \\
  -d '{
    "files": [{ "name": "receipt.jpg", "data": "<base64 或 data:image/jpeg;base64,...>" }],
    "params": { "language": "zh-TW" },
    "model": "claude-sonnet"
  }'`

const asyncExample = `# 1. 建立工作（立即回 202）
curl -X POST '${base}/jobs/receipt' -H 'X-Api-Key: vg_xxx' -F 'files=@a.pdf'
# → { "jobId": "3f2c…", "status": "Queued", … }

# 2. 輪詢結果（回應帶 Retry-After 建議秒數）
curl '${base}/jobs/3f2c…' -H 'X-Api-Key: vg_xxx'

# 3. 取消
curl -X DELETE '${base}/jobs/3f2c…' -H 'X-Api-Key: vg_xxx'`

const response = `{
  "jobId": "3f2c9d1e-…",
  "status": "Succeeded",          // Queued / Running / Succeeded / Failed / Canceled
  "recognizer": "receipt",
  "version": 3,
  "model": "gpt-vision",          // 實際產生結果的模型
  "valid": true,                  // 是否符合輸出結構
  "result": { "merchant": "…", "total": 120 },   // 你定義的輸出結構，原封不動
  "validationErrors": null,
  "confidence": {                 // 信心分數（辨識設定可關閉，關閉時為 null）
    "overall": 0.86,              // 整體信心 0–1
    "modelReported": 0.9,         // 模型自評（調整前）
    "needsReview": true,          // 是否建議人工複核
    "threshold": 0.8,             // 此版本的複核門檻
    "fields": [                   // 模型沒把握的欄位
      { "path": "items[1].amount", "score": 0.55, "reason": "數字模糊" }
    ],
    "reasons": ["1 個欄位信心低於門檻：items[1].amount"]
  },
  "error": null,                  // { "code": "…", "message": "…" }
  "usage": { "inputTokens": 1520, "outputTokens": 210, "estimatedCost": 0.0042 },
  "warnings": [],
  "createdAt": "…", "completedAt": "…", "queueMs": 12, "durationMs": 3400
}`

const verifyCSharp = `// X-VisionGate-Signature: t=1734412345,v1=<hex>
var parts = header.Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
var payload = $"{parts["t"]}.{rawBody}";
var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));
var ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts["v1"]));`

const verifyNode = `import crypto from 'node:crypto'
const { t, v1 } = Object.fromEntries(header.split(',').map(p => p.split('=')))
const expected = crypto.createHmac('sha256', secret).update(\`\${t}.\${rawBody}\`).digest('hex')
const ok = crypto.timingSafeEqual(Buffer.from(expected), Buffer.from(v1))`

const errors = [
  ['400', 'invalid_request / invalid_params / no_files / too_many_files / file_too_large / unsupported_file_type / invalid_pdf / invalid_model', '輸入有誤，修正後再送'],
  ['401', 'unauthorized', '缺少或錯誤的 API 金鑰'],
  ['403', 'forbidden', '呼叫端沒有權限使用此辨識設定，或不允許指定模型'],
  ['404', 'not_found', '辨識設定不存在、已停用、尚未發佈或版本不存在'],
  ['429', 'rate_limited / client_busy / queue_full / queue_memory_full', '流量控制，依 Retry-After 秒數後重試'],
]

const jobErrors = [
  ['provider_error', '模型服務錯誤（逾時、配額、驗證失敗）。設定備援模型時會自動換下一個'],
  ['invalid_output', '模型輸出不符合結構（已要求修正仍不符）。result 仍會回傳供參考'],
  ['input_error', '檔案無法處理（例如 PDF 損毀）'],
  ['timeout', '超過單一工作逾時'],
  ['canceled', '工作被取消'],
  ['service_restarted / service_stopping', '服務重啟，檔案未保存，需重新送出'],
]
</script>

<template>
  <div class="page docs">
    <div class="page-head">
      <div>
        <h1>API 說明</h1>
        <div class="sub">呼叫端如何使用 VisionGate。完整規格：<a :href="openapi" target="_blank">OpenAPI（{{ openapi }}）</a></div>
      </div>
    </div>

    <div class="grid" style="grid-template-columns: minmax(0, 1fr) minmax(0, 1fr)">
      <div class="card">
        <div class="card-head"><h2>認證</h2></div>
        <div class="card-body">
          <p>在「呼叫端」建立呼叫端取得 API 金鑰，放在 <code>X-Api-Key</code> 標頭（或 <code>Authorization: Bearer vg_…</code>）。</p>
          <p class="muted small">金鑰只在建立時顯示一次，系統只保存雜湊值。</p>
        </div>
      </div>
      <div class="card">
        <div class="card-head"><h2>檔案</h2></div>
        <div class="card-body">
          <p>支援 PNG、JPEG、GIF、WebP、PDF（依檔頭判斷），可一次多個。檔案只在記憶體中處理，<strong>不會保存</strong>。</p>
          <p class="muted small">PDF 依模型設定直接送出（Claude）或在伺服器轉成圖片（GPT 等）。</p>
        </div>
      </div>
    </div>

    <div class="card" style="margin-top: 16px">
      <div class="card-head"><h2>同步辨識</h2><code class="small">POST /api/v1/recognize/{代碼}</code></div>
      <div class="card-body">
        <p>在同一個請求等候結果。完成回 <strong>200</strong>；超過等候秒數（系統設定，或查詢參數 <code>wait</code>）回 <strong>202</strong> 與工作編號，之後再查詢。</p>
        <pre class="block">{{ syncExample }}</pre>
        <p style="margin-top: 14px">也可以送 JSON（檔案為 Base64）：</p>
        <pre class="block">{{ jsonExample }}</pre>
        <ul class="small muted" style="line-height: 1.8">
          <li><code>params</code>：辨識設定定義的參數（JSON）；multipart 也可以直接用欄位名稱，例如 <code>-F language=en</code></li>
          <li><code>model</code>：指定模型名稱（呼叫端需開啟「允許指定模型」，且模型在該辨識設定的清單中）</li>
          <li>指定版本：<code>/recognize/receipt@2</code>；未指定使用對外版本</li>
        </ul>
      </div>
    </div>

    <div class="card" style="margin-top: 16px">
      <div class="card-head"><h2>非同步辨識（大量處理建議）</h2><code class="small">POST /api/v1/jobs/{代碼}</code></div>
      <div class="card-body">
        <pre class="block">{{ asyncExample }}</pre>
        <p style="margin-top: 14px">
          若呼叫端設定了結果通知網址，工作完成後會 POST <code>{ "event": "job.completed", "job": {…} }</code>，失敗重試 3 次。
          以 <code>X-VisionGate-Signature</code> 驗證來源：
        </p>
        <div class="grid grid-2">
          <pre class="block">{{ verifyCSharp }}</pre>
          <pre class="block">{{ verifyNode }}</pre>
        </div>
      </div>
    </div>

    <div class="card" style="margin-top: 16px">
      <div class="card-head"><h2>回應格式</h2></div>
      <div class="card-body"><pre class="block">{{ response }}</pre></div>
    </div>

    <div class="card" style="margin-top: 16px">
      <div class="card-head"><h2>信心分數與人工複核</h2></div>
      <div class="card-body">
        <p>
          啟用時，模型在輸出結果的同時回報整體信心與沒把握的欄位。分數放在 <code>confidence</code>，和 <code>result</code> 分開，
          不影響你定義的輸出結構，原本解析 <code>result</code> 的程式不用改。
        </p>
        <p>
          系統會再依實際狀況調整：輸出經過修正就扣分、結構不符直接為 0。整體信心或任一欄位低於門檻時，<code>needsReview</code> 為 true，
          建議送人工確認。門檻在各辨識設定的「模型」分頁調整（預設 0.8）。
        </p>
        <p class="muted small">模型自評不是精確的機率，適合用來區分「有把握 / 沒把握」。建議先用一批已知答案的文件觀察分數分布，再決定門檻。</p>
      </div>
    </div>

    <div class="card" style="margin-top: 16px">
      <div class="card-head"><h2>流量控制</h2></div>
      <div class="card-body">
        <ol style="line-height: 1.9; margin: 0; padding-left: 20px">
          <li><strong>每分鐘請求上限</strong>（每個呼叫端）：超過直接回 429。</li>
          <li><strong>進行中工作上限</strong>（每個呼叫端）與 <strong>佇列長度 / 記憶體上限</strong>（整台服務）：超過時依呼叫端設定——
            <em>拒絕</em>：立即 429；<em>等候</em>：請求停住等空位，逾時才 429。</li>
          <li><strong>工作者數量</strong>：整台服務同時執行的工作數，其餘排隊。</li>
          <li><strong>模型併發上限</strong>：每個模型同時送出的請求數，對應 Azure / Anthropic 的配額。</li>
        </ol>
        <p class="muted small">429 回應都有 <code>Retry-After</code> 標頭。批次程式建議用非同步 API，並控制同時送出的數量。</p>
      </div>
    </div>

    <div class="grid grid-2" style="margin-top: 16px">
      <div class="card">
        <div class="card-head"><h2>HTTP 錯誤</h2></div>
        <table class="table wrap-all">
          <thead><tr><th>狀態</th><th>code</th><th>說明</th></tr></thead>
          <tbody>
            <tr v-for="e in errors" :key="e[0]"><td>{{ e[0] }}</td><td class="mono small">{{ e[1] }}</td><td class="small">{{ e[2] }}</td></tr>
          </tbody>
        </table>
        <div class="card-body faint small">錯誤格式為 ProblemDetails：<code>{ "title": "訊息", "status": 400, "code": "…", "errors": { 欄位: [訊息] } }</code></div>
      </div>
      <div class="card">
        <div class="card-head"><h2>工作失敗原因（error.code）</h2></div>
        <table class="table wrap-all">
          <tbody>
            <tr v-for="e in jobErrors" :key="e[0]"><td class="mono small">{{ e[0] }}</td><td class="small">{{ e[1] }}</td></tr>
          </tbody>
        </table>
      </div>
    </div>

    <div class="card" style="margin-top: 16px">
      <div class="card-head"><h2>查詢可用的辨識設定</h2></div>
      <div class="card-body">
        <p><code>GET /api/v1/recognizers</code>：此金鑰可用的辨識設定，含參數定義與輸出結構（JSON Schema），可用來產生呼叫端的資料型別。</p>
        <p><code>GET /api/v1/recognizers/{代碼}</code>：單一辨識設定。</p>
      </div>
    </div>
  </div>
</template>

<style scoped>
.docs p {
  margin: 0 0 8px;
}
.docs pre.block {
  white-space: pre-wrap;
  font-size: 12px;
}
</style>
