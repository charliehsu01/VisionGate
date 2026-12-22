using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using VisionGate.Application.Common;

namespace VisionGate.Infrastructure.Persistence;

public enum DatabaseProvider
{
    Sqlite,
    SqlServer,
}

/// <param name="Source">設定來自哪裡：environment、file（data/database.json）、appsettings、default。</param>
public sealed record DatabaseConfig(DatabaseProvider Provider, string ConnectionString, string Source);

public sealed record DatabaseTestResult(bool Ok, string Message);

/// <summary>
/// 資料庫設定不能存在資料庫裡，所以放在資料夾的 database.json。
/// 優先順序：環境變數 VISIONGATE_DB_PROVIDER / VISIONGATE_DB_CONNECTION → data/database.json → appsettings 的 Database 區段 → 預設 SQLite（data/visiongate.db）。
/// </summary>
public static class DatabaseConfigLoader
{
    public const string FileName = "database.json";
    public const string SqliteMigrationsAssembly = "VisionGate.Migrations.Sqlite";
    public const string SqlServerMigrationsAssembly = "VisionGate.Migrations.SqlServer";

    /// <summary>
    /// SQL Server 上 VisionGate 的資料表（含 __EFMigrationsHistory）都放在這個 schema，
    /// 和同一個資料庫裡其他系統的 dbo 資料表分開，不會撞名。SQLite 沒有 schema，不受影響。
    /// </summary>
    public const string SqlServerSchema = "visiongate";

    private sealed record FileModel(DatabaseProvider Provider, string? ConnectionString);

    public static DatabaseConfig Load(IConfiguration configuration, string dataDirectory)
    {
        var envProvider = Environment.GetEnvironmentVariable("VISIONGATE_DB_PROVIDER");
        var envConnection = Environment.GetEnvironmentVariable("VISIONGATE_DB_CONNECTION");
        if (!string.IsNullOrWhiteSpace(envProvider) && Enum.TryParse<DatabaseProvider>(envProvider, true, out var p))
            return Normalize(new DatabaseConfig(p, envConnection ?? "", "environment"), dataDirectory);

        var file = Path.Combine(dataDirectory, FileName);
        if (File.Exists(file))
        {
            var model = AppJson.Deserialize<FileModel>(File.ReadAllText(file));
            if (model is not null)
                return Normalize(new DatabaseConfig(model.Provider, model.ConnectionString ?? "", "file"), dataDirectory);
        }

        var section = configuration.GetSection("Database");
        if (Enum.TryParse<DatabaseProvider>(section["Provider"], true, out var cp))
            return Normalize(new DatabaseConfig(cp, section["ConnectionString"] ?? "", "appsettings"), dataDirectory);

        return Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, "", "default"), dataDirectory);
    }

    public static void Save(string dataDirectory, DatabaseProvider provider, string connectionString)
    {
        Directory.CreateDirectory(dataDirectory);
        var json = JsonSerializer.Serialize(new FileModel(provider, connectionString), new JsonSerializerOptions(AppJson.Options) { WriteIndented = true });
        File.WriteAllText(Path.Combine(dataDirectory, FileName), json);
    }

    /// <summary>SQLite 的相對路徑一律以資料夾為基準，避免 Windows 服務 / IIS 的工作目錄不同而找不到檔案。</summary>
    public static DatabaseConfig Normalize(DatabaseConfig config, string dataDirectory)
    {
        if (config.Provider != DatabaseProvider.Sqlite) return config;
        var csb = new SqliteConnectionStringBuilder(string.IsNullOrWhiteSpace(config.ConnectionString) ? "" : config.ConnectionString);
        if (string.IsNullOrWhiteSpace(csb.DataSource)) csb.DataSource = "visiongate.db";
        if (csb.DataSource != ":memory:" && !Path.IsPathRooted(csb.DataSource))
            csb.DataSource = Path.GetFullPath(Path.Combine(dataDirectory, csb.DataSource));
        return config with { ConnectionString = csb.ToString() };
    }

    public static void Configure(DbContextOptionsBuilder options, DatabaseConfig config)
    {
        switch (config.Provider)
        {
            case DatabaseProvider.SqlServer:
                options.UseSqlServer(config.ConnectionString, sql =>
                {
                    sql.MigrationsAssembly(SqlServerMigrationsAssembly);
                    sql.MigrationsHistoryTable("__EFMigrationsHistory", SqlServerSchema);
                    sql.EnableRetryOnFailure(5);
                });
                break;
            default:
                options.UseSqlite(config.ConnectionString, sqlite => sqlite.MigrationsAssembly(SqliteMigrationsAssembly));
                break;
        }
    }

    /// <summary>遮罩連線字串中的密碼。</summary>
    public static string Mask(DatabaseConfig config)
    {
        try
        {
            DbConnectionStringBuilder csb = config.Provider == DatabaseProvider.SqlServer
                ? new SqlConnectionStringBuilder(config.ConnectionString)
                : new SqliteConnectionStringBuilder(config.ConnectionString);
            foreach (var key in new[] { "Password", "Pwd" })
                if (csb.ContainsKey(key) && !string.IsNullOrEmpty(csb[key]?.ToString())) csb[key] = "********";
            return csb.ToString();
        }
        catch (ArgumentException)
        {
            return "（連線字串格式錯誤）";
        }
    }

    public static async Task<DatabaseTestResult> TestAsync(DatabaseProvider provider, string connectionString, string dataDirectory, CancellationToken ct)
    {
        var config = Normalize(new DatabaseConfig(provider, connectionString, "test"), dataDirectory);
        try
        {
            if (provider == DatabaseProvider.Sqlite)
            {
                var csb = new SqliteConnectionStringBuilder(config.ConnectionString);
                var dir = Path.GetDirectoryName(csb.DataSource);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    return new(false, $"資料夾不存在：{dir}");
                return new(true, File.Exists(csb.DataSource) ? $"找到資料庫檔案：{csb.DataSource}" : $"將在啟動時建立：{csb.DataSource}");
            }

            var builder = new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = 10 };
            try
            {
                await using var conn = new SqlConnection(builder.ConnectionString);
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT @@VERSION";
                var version = (await cmd.ExecuteScalarAsync(ct))?.ToString()?.Split('\n').FirstOrDefault()?.Trim();
                return new(true, $"連線成功：{version}");
            }
            catch (SqlException ex) when (ex.Number == 4060 && !string.IsNullOrEmpty(builder.InitialCatalog))
            {
                // 資料庫不存在：確認能連到伺服器
                var master = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master" };
                await using var conn = new SqlConnection(master.ConnectionString);
                await conn.OpenAsync(ct);
                return new(true, $"可以連到伺服器，但資料庫「{builder.InitialCatalog}」不存在；啟動時會自動建立（帳號需有建立資料庫的權限）。");
            }
        }
        catch (Exception ex) when (ex is SqlException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return new(false, $"連線失敗：{ex.Message}");
        }
    }
}
