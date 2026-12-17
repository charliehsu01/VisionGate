using Microsoft.Extensions.DependencyInjection;
using VisionGate.Application.Admin;
using VisionGate.Application.Processing;
using VisionGate.Application.Settings;

namespace VisionGate.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddVisionGateApplication(this IServiceCollection services, string instanceName)
    {
        services.AddMemoryCache();
        services.AddSingleton(new JobInstance(instanceName));

        // 佇列與流量控制（整台服務共用）
        services.AddSingleton<JobQueue>();
        services.AddSingleton<ModelLimiter>();
        services.AddSingleton<ClientRateLimiter>();
        services.AddSingleton<RecognitionExecutor>();
        services.AddSingleton<JobRunner>();

        // 每個請求一份（使用 DbContext）
        services.AddScoped<SettingsService>();
        services.AddScoped<QuickLoginService>();
        services.AddScoped<PlanBuilder>();
        services.AddScoped<JobService>();
        services.AddScoped<PlaygroundService>();
        services.AddScoped<ConnectionService>();
        services.AddScoped<ModelService>();
        services.AddScoped<RecognizerService>();
        services.AddScoped<ClientAppService>();
        services.AddScoped<JobQueryService>();
        services.AddScoped<UserService>();
        services.AddScoped<DashboardService>();
        return services;
    }
}
