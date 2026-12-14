using IdentityApi.Entities;
using IdentityApi.Repositories;
using Microsoft.AspNetCore.Identity;

namespace IdentityApi.Infrastructure.Persistence;

public static class DemoAdminSeeder
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        if (configuration.GetValue("Auth:RequireHttps", true))
        {
            return;
        }

        var email = configuration["Auth:SeedAdminEmail"]?.Trim().ToLowerInvariant();
        var password = configuration["Auth:SeedAdminPassword"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        var members = services.GetRequiredService<IMemberRepository>();
        if (await members.FindByEmailAsync(email, cancellationToken) is not null)
        {
            return;
        }

        var hasher = services.GetRequiredService<IPasswordHasher<Member>>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var admin = new Member
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = "Demo 管理員",
            PasswordHash = string.Empty,
            Status = MemberStatus.Active,
            EmailVerifiedAt = now,
            Role = "admin",
            SecurityStamp = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
        };
        admin.PasswordHash = hasher.HashPassword(admin, password);

        members.AddMember(admin);
        await members.SaveChangesAsync(cancellationToken);
    }
}
