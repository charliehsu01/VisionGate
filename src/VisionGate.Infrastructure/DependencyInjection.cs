using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VisionGate.Application.Abstractions;
using VisionGate.Infrastructure.Documents;
using VisionGate.Infrastructure.Jobs;
using VisionGate.Infrastructure.Persistence;
using VisionGate.Infrastructure.Providers;
using VisionGate.Infrastructure.Security;

namespace VisionGate.Infrastructure;

/// <summary>資料資料夾（database.json、SQLite 檔案）。</summary>
public sealed record StoragePaths(string DataDirectory);

public static class DependencyInjection
{
    /// <summary>
    /// 資料資料夾：環境變數 VISIONGATE_DATA_DIR → 設定 Storage:DataDirectory → 預設 data（相對於程式根目錄）。
    /// </summary>
    public static string ResolveDataDirectory(IConfiguration configuration, IHostEnvironment env)
    {
        var configured = Environment.GetEnvironmentVariable("VISIONGATE_DATA_DIR");
        if (string.IsNullOrWhiteSpace(configured)) configured = configuration["Storage:DataDirectory"];
        if (string.IsNullOrWhiteSpace(configured)) configured = "data";
        var full = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(env.ContentRootPath, configured));
        Directory.CreateDirectory(full);
        return full;
    }

    public static IServiceCollection AddVisionGateInfrastructure(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment env, out DatabaseConfig database)
    {
        var dataDirectory = ResolveDataDirectory(configuration, env);
        services.AddSingleton(new StoragePaths(dataDirectory));

        // 資料庫：SQLite（預設）或 SQL Server
        var db = DatabaseConfigLoader.Load(configuration, dataDirectory);
        database = db;
        services.AddSingleton(db);
        services.AddDbContext<VisionGateDbContext>(o => DatabaseConfigLoader.Configure(o, db));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<VisionGateDbContext>());

        // 機密：Data Protection 金鑰環存在同一個資料庫（換主機、多台部署都能解密）
        services.AddDataProtection()
            .SetApplicationName("VisionGate")
            .PersistKeysToDbContext<VisionGateDbContext>();
        services.AddSingleton<ISecretProtector, SecretProtector>();

        // 模型服務
        services.AddHttpClient(VisionClientFactory.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan); // 逾時由連線設定控制
        services.AddHttpClient(CallbackDispatcher.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<AzureTokenProvider>();
        services.AddSingleton<IVisionClientFactory, VisionClientFactory>();
        services.AddSingleton<IConnectionTester, ConnectionTester>();
        services.AddSingleton<IDocumentConverter, SkiaDocumentConverter>();

        // 背景工作
        services.AddSingleton<CallbackDispatcher>();
        services.AddSingleton<ICallbackQueue>(sp => sp.GetRequiredService<CallbackDispatcher>());
        services.AddHostedService(sp => sp.GetRequiredService<CallbackDispatcher>());
        services.AddHostedService<JobDispatcher>();
        services.AddHostedService<RetentionService>();

        return services;
    }
}
