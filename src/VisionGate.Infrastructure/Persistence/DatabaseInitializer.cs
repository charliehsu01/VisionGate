using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Admin;
using VisionGate.Application.Processing;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    private static async Task<bool> SqlServerSchemaHasTablesAsync(VisionGateDbContext db, CancellationToken ct)
    {
        var schema = DatabaseConfigLoader.SqlServerSchema;
        var count = await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = {schema}")
            .SingleAsync(ct);
        return count > 0;
    }

    /// <summary>
    /// 啟動時：建立 / 升級資料庫、回收重啟前未完成的工作、建立預設管理員與範例辨識設定。
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, DefaultAdmin admin, ILogger logger, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VisionGateDbContext>();

        // 有 migration 就用 migration 升級；還沒產生 migration（剛建立專案）時直接建表
        var hasMigrations = db.Database.GetMigrations().Any();
        if (hasMigrations)
        {
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            logger.LogWarning("找不到資料庫 migration，改用 EnsureCreated 建立資料表。正式使用前請執行 add-migration.sh / add-migration.ps1 產生 migration。");
            var created = await db.Database.EnsureCreatedAsync(ct);

            // EnsureCreated 只要資料庫裡「有任何資料表」就不會建表。和其他系統共用 SQL Server 資料庫時
            // （例如 dbo.fb_documents），要自己檢查 visiongate schema 是否已有資料表，沒有就建立。
            if (!created && db.Database.IsSqlServer() && !await SqlServerSchemaHasTablesAsync(db, ct))
            {
                logger.LogInformation("在既有資料庫中建立 {Schema} schema 的資料表。", DatabaseConfigLoader.SqlServerSchema);
                await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(ct);
            }

            // EnsureCreated 不會替既有資料表加欄位：程式新增欄位後，舊資料庫會缺欄位。先檢查，給明確的處理方式。
            try
            {
                _ = await db.Jobs.AsNoTracking().Take(1).ToListAsync(ct);
                _ = await db.RecognizerVersions.AsNoTracking().Take(1).ToListAsync(ct);
                _ = await db.Models.AsNoTracking().Take(1).ToListAsync(ct);
                _ = await db.ClientApps.AsNoTracking().Take(1).ToListAsync(ct);
            }
            catch (System.Data.Common.DbException ex)
            {
                throw new InvalidOperationException(
                    "資料庫結構和程式不一致（" + ex.Message + "）。\n" +
                    "目前沒有 migration，資料庫是用 EnsureCreated 建立的，不會自動加入新欄位。處理方式：\n" +
                    "  1. 停止服務，刪除資料庫（SQLite：data/visiongate.db*；資料會清空）\n" +
                    "  2. 執行 bash add-migration.sh InitialCreate（Windows：.\\add-migration.ps1 InitialCreate）\n" +
                    "  3. 重新啟動。之後結構變更就能自動升級。", ex);
            }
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
            Description = "擷取商店、日期、品項與金額。設定模型後即可在實驗室試用並發佈。",
        };
        receipt.Versions.Add(new RecognizerVersion
        {
            Version = 1,
            Status = VersionStatus.Draft,
            SystemPrompt = "你是收據與發票辨識專家。請仔細閱讀圖片或 PDF，擷取交易資訊。金額請輸出數字，不要包含貨幣符號或千分位。日期請轉成 YYYY-MM-DD 格式。",
            UserPromptTemplate = "",
            ParametersJson = """
                [
                  { "name": "language", "label": "文件語言", "type": "enum", "required": false, "default": "zh-TW", "options": ["zh-TW", "en", "ja"], "description": "協助模型判讀", "promptTarget": "system", "promptText": "文件主要語言：{{value}}" }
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
