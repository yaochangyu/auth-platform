using DeveloperApi.Entities;
using Microsoft.EntityFrameworkCore;

namespace DeveloperApi.Infrastructure;

public class DeveloperApiDbContext(DbContextOptions<DeveloperApiDbContext> options) : DbContext(options)
{
    // 與 identity-api（含原 auth-server，ADR 0013）共用資料庫，migration 記錄表必須獨立。
    public const string MigrationsHistoryTable = "__ef_migrations_history_developer_api";

    public DbSet<DeveloperApplication> Applications => this.Set<DeveloperApplication>();

    public DbSet<DeveloperApplicationFieldConsent> ApplicationFieldConsents => this.Set<DeveloperApplicationFieldConsent>();

    public DbSet<ApiKey> ApiKeys => this.Set<ApiKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeveloperApplication>(builder =>
        {
            builder.ToTable("developer_applications");
            builder.HasIndex(application => application.ClientId).IsUnique();
            builder.HasIndex(application => application.OwnerMemberId);
        });

        modelBuilder.Entity<DeveloperApplicationFieldConsent>(builder =>
        {
            builder.ToTable("developer_application_field_consents", table =>
            {
                table.HasCheckConstraint("ck_developer_application_field_consents_stage", "stage IN ('approved', 'pending')");
                table.HasCheckConstraint("ck_developer_application_field_consents_field", "field IN ('nickname', 'email', 'birthday', 'education', 'job_title', 'address', 'phone_number')");
                table.HasCheckConstraint("ck_developer_application_field_consents_purpose", "btrim(purpose) <> ''");
            });
            builder.HasIndex(consent => new { consent.ApplicationId, consent.Stage, consent.Field }).IsUnique();
            builder.HasOne<DeveloperApplication>().WithMany().HasForeignKey(consent => consent.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApiKey>(builder =>
        {
            builder.ToTable("developer_api_keys");
            builder.HasIndex(key => key.KeyHash).IsUnique();
            builder.HasIndex(key => key.ApplicationId);
            builder.HasOne<DeveloperApplication>().WithMany().HasForeignKey(key => key.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
