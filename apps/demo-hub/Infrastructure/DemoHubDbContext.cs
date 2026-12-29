using DemoHub.Entities;
using Microsoft.EntityFrameworkCore;

namespace DemoHub.Infrastructure;

public class DemoHubDbContext(DbContextOptions<DemoHubDbContext> options) : DbContext(options)
{
    public const string MigrationsHistoryTable = "__ef_migrations_history_demo_hub";

    public const string SlugIndexName = "ix_demo_sites_slug";

    public DbSet<DemoSite> DemoSites => this.Set<DemoSite>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<DemoSite>(entity =>
        {
            entity.ToTable("demo_sites");
            entity.HasKey(site => site.Id);
            entity.HasIndex(site => site.Slug).IsUnique().HasDatabaseName(SlugIndexName);
            entity.Property(site => site.Slug).IsRequired();
            entity.Property(site => site.Name).IsRequired();
            entity.Property(site => site.Description).IsRequired();
            entity.Property(site => site.AccentColor).IsRequired();
            entity.Property(site => site.ClientId).IsRequired();
            entity.Property(site => site.ProtectedClientSecret).IsRequired();
            entity.Property(site => site.DefaultScopes).IsRequired();
        });
    }
}
