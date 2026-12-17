using System.Text;
using System.Text.RegularExpressions;

namespace VisionGate.Api.Infrastructure;

/// <summary>讀取 .env（KEY=VALUE），已存在的環境變數優先。</summary>
public static class DotEnv
{
    public static void Load(params string[] candidates)
    {
        foreach (var path in candidates)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var eq = line.IndexOf('=', StringComparison.Ordinal);
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim().Trim('"');
                if (Environment.GetEnvironmentVariable(key) is null) Environment.SetEnvironmentVariable(key, value);
            }
            return;
        }
    }
}

/// <summary>
/// 提供前端（wwwroot）。站台可以放在根目錄或子路徑（IIS 虛擬目錄、反向代理 PathBase），
/// index.html 的 &lt;base href&gt; 會換成實際路徑，前端以 document.baseURI 組 API 網址與路由。
/// </summary>
public static partial class SpaHost
{
    [GeneratedRegex("<base href=\"[^\"]*\"\\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BaseTag();

    public static void MapSpaFallback(this WebApplication app)
    {
        app.MapFallback(async context =>
        {
            var path = context.Request.Path.Value ?? "";
            if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/openapi", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var file = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
            if (!file.Exists)
            {
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync(
                    "VisionGate API 已啟動，但找不到前端檔案（wwwroot/index.html）。\n" +
                    "開發時請執行 dev.sh / dev.ps1（前端在 http://localhost:5173），或先在 web/ 執行 npm run build。");
                return;
            }

            string html;
            using (var reader = new StreamReader(file.CreateReadStream(), Encoding.UTF8))
                html = await reader.ReadToEndAsync();
            var baseHref = $"{context.Request.PathBase.Value?.TrimEnd('/')}/";
            html = BaseTag().Replace(html, $"<base href=\"{baseHref}\">");

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.WriteAsync(html);
        });
    }
}

public static class Policies
{
    public const string Admin = "Admin";
    public const string MustChangePasswordClaim = "vg:mcp";
    public const string SecurityStampClaim = "vg:stamp";
}
