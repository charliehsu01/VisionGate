using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VisionGate.Infrastructure.Persistence;

namespace VisionGate.Migrations.SqlServer;

/// <summary>dotnet ef 產生 SQL Server migration 時使用（不會連到真正的資料庫）。</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<VisionGateDbContext>
{
    public VisionGateDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<VisionGateDbContext>();
        DatabaseConfigLoader.Configure(options, new DatabaseConfig(DatabaseProvider.SqlServer, "Server=.;Database=VisionGate;Trusted_Connection=True;TrustServerCertificate=True", "design"));
        return new VisionGateDbContext(options.Options);
    }
}
