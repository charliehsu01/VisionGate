using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using VisionGate.Application.Abstractions;
using VisionGate.Domain.Clients;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Models;
using VisionGate.Domain.Recognizers;
using VisionGate.Domain.Users;

namespace VisionGate.Infrastructure.Persistence;

/// <summary>
/// 同一份模型同時支援 SQLite 與 SQL Server。
/// 會被建立索引的字串一律設定長度（SQL Server 的 nvarchar(max) 不能建索引）。
/// </summary>
public sealed class VisionGateDbContext(DbContextOptions<VisionGateDbContext> options)
    : DbContext(options), IAppDbContext, IDataProtectionKeyContext
{
    public DbSet<ModelConnection> Connections => Set<ModelConnection>();

    public DbSet<AiModel> Models => Set<AiModel>();

    public DbSet<Recognizer> Recognizers => Set<Recognizer>();

    public DbSet<RecognizerVersion> RecognizerVersions => Set<RecognizerVersion>();

    public DbSet<ClientApp> ClientApps => Set<ClientApp>();

    public DbSet<RecognitionJob> Jobs => Set<RecognitionJob>();

    public DbSet<AppUser> Users => Set<AppUser>();

    public DbSet<SystemSetting> Settings => Set<SystemSetting>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // SQLite 不支援 DateTimeOffset / decimal 的排序與比較，改存成 long / double
        if (Database.IsSqlite())
        {
            builder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
            builder.Properties<decimal>().HaveConversion<double>();
        }
        else
        {
            builder.Properties<decimal>().HavePrecision(18, 6);
        }
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        // SQL Server：所有資料表放在 visiongate schema（visiongate.Users…），可和其他系統共用同一個資料庫
        if (Database.IsSqlServer()) b.HasDefaultSchema(DatabaseConfigLoader.SqlServerSchema);

        b.Entity<ModelConnection>(e =>
        {
            e.ToTable("ModelConnections");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.FoundryProtocol).HasConversion<string>().HasMaxLength(40);
            e.Property(x => x.AuthMode).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Endpoint).HasMaxLength(500).IsRequired();
            e.Property(x => x.ApiVersion).HasMaxLength(40);
            e.Property(x => x.TokenScope).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Ignore(x => x.Protocol);
            e.Ignore(x => x.EffectiveTokenScope);
        });

        b.Entity<AiModel>(e =>
        {
            e.ToTable("Models");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.ModelName).HasMaxLength(200).IsRequired();
            e.Property(x => x.ReasoningEffort).HasMaxLength(20);
            e.Property(x => x.ImageDetail).HasMaxLength(10);
            e.Property(x => x.PdfMode).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.HasOne(x => x.Connection).WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Recognizer>(e =>
        {
            e.ToTable("Recognizers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasMany(x => x.Versions).WithOne(x => x.Recognizer).HasForeignKey(x => x.RecognizerId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RecognizerVersion>(e =>
        {
            e.ToTable("RecognizerVersions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.RecognizerId, x.Version }).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ModelStrategy).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Notes).HasMaxLength(2000);
        });

        b.Entity<ClientApp>(e =>
        {
            e.ToTable("ClientApps");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.KeyPrefix).HasMaxLength(20);
            e.Property(x => x.KeyHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.Property(x => x.OverflowMode).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.CallbackUrl).HasMaxLength(1000);
        });

        b.Entity<RecognitionJob>(e =>
        {
            e.ToTable("Jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ClientAppName).HasMaxLength(200);
            e.Property(x => x.RecognizerCode).HasMaxLength(64);
            e.Property(x => x.RequestedModel).HasMaxLength(100);
            e.Property(x => x.ModelName).HasMaxLength(100);
            e.Property(x => x.ErrorCode).HasMaxLength(50);
            e.Property(x => x.InstanceName).HasMaxLength(100);
            e.Property(x => x.CallbackStatus).HasMaxLength(500);
            e.Ignore(x => x.IsFinished);
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.RecognizerCode, x.CreatedAt });
            e.HasIndex(x => new { x.ClientAppId, x.CreatedAt });
            e.HasIndex(x => new { x.InstanceName, x.Status });
            e.HasIndex(x => new { x.NeedsReview, x.CreatedAt });
        });

        b.Entity<AppUser>(e =>
        {
            e.ToTable("Users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Username).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.PasswordHash).HasMaxLength(200);
            e.Property(x => x.SecurityStamp).HasMaxLength(64);
        });

        b.Entity<SystemSetting>(e =>
        {
            e.ToTable("Settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
        });
    }
}
