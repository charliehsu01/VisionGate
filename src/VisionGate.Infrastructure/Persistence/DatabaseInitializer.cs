using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Admin;
using VisionGate.Application.Processing;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    /// <summary>
    /// 啟動時：建立 / 升級資料庫、回收重啟前未完成的工作、建立預設管理員與範例辨識設定。
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, DefaultAdmin admin, ILogger logger, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionGateDbContext>();

        // 有 migration 就用 migration 升級；還沒產生 migration（剛建立專案）時直接建表
        if (db.Database.GetMigrations().Any())
        {
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            logger.LogWarning("找不到資料庫 migration，改用 EnsureCreated 建立資料表。正式使用前請執行 scripts/add-migration 產生 migration。");
            await db.Database.EnsureCreatedAsync(ct);
        }

        // 檔案只存在記憶體，重啟前未完成的工作無法繼續
        var instance = scope.ServiceProvider.GetRequiredService<JobInstance>().Name;
        var orphans = await db.Jobs
            .Where(j => j.InstanceName == instance && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running))
            .ToListAsync(ct);
        foreach (var j in orphans)
        {
            j.Status = JobStatus.Failed;
            j.ErrorCode = "service_restarted";
            j.Error = "服務重新啟動，工作未完成。系統不保存檔案，請重新送出。";
            j.CompletedAt = DateTimeOffset.UtcNow;
        }
        if (orphans.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogWarning("已將 {Count} 個重啟前未完成的工作標記為失敗。", orphans.Count);
        }

        if (await scope.ServiceProvider.GetRequiredService<UserService>().EnsureDefaultAdminAsync(admin, ct))
            logger.LogWarning("已建立預設管理員帳號「{User}」，第一次登入需修改密碼。", admin.Username);

        if (!await db.Recognizers.AnyAsync(ct))
        {
            SeedSamples(db);
            await db.SaveChangesAsync(ct);
        }
    }

    private static void SeedSamples(VisionGateDbContext db)
    {
        var receipt = new Recognizer
        {
            Code = "receipt",
            Name = "收據 / 發票辨識（範例）",
            Description = "擷取商店、日期、品項與金額。設定模型後即可在測試台試用並發佈。",
        };
        receipt.Versions.Add(new RecognizerVersion
        {
            Version = 1,
            Status = VersionStatus.Draft,
            SystemPrompt = "你是收據與發票辨識專家。請仔細閱讀圖片或 PDF，擷取交易資訊。金額請輸出數字，不要包含貨幣符號或千分位。",
            UserPromptTemplate = "請辨識這張收據。文件語言：{{language}}。\n日期請轉成 YYYY-MM-DD 格式。",
            ParametersJson = """
                [
                  { "name": "language", "label": "文件語言", "type": "enum", "required": false, "default": "zh-TW", "options": ["zh-TW", "en", "ja"], "description": "協助模型判讀" }
                ]
                """,
            OutputSchemaJson = """
                {
                  "type": "object",
                  "properties": {
                    "merchant": { "type": ["string", "null"], "description": "商店名稱" },
                    "date": { "type": ["string", "null"], "description": "交易日期 YYYY-MM-DD" },
                    "invoiceNumber": { "type": ["string", "null"], "description": "發票號碼" },
                    "currency": { "type": ["string", "null"], "description": "幣別，例如 TWD" },
                    "items": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "properties": {
                          "name": { "type": "string" },
                          "quantity": { "type": ["number", "null"] },
                          "amount": { "type": ["number", "null"] }
                        },
                        "required": ["name", "quantity", "amount"]
                      }
                    },
                    "total": { "type": ["number", "null"], "description": "總金額" }
                  },
                  "required": ["merchant", "date", "invoiceNumber", "currency", "items", "total"]
                }
                """,
            ModelStrategy = ModelStrategy.Fallback,
            RepairAttempts = 1,
            MaxFiles = 5,
        });
        db.Recognizers.Add(receipt);
    }
}
