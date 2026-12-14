using MemberApi.Entities;
using Microsoft.EntityFrameworkCore;

namespace MemberApi.Infrastructure.Persistence;

public class MemberApiDbContext(DbContextOptions<MemberApiDbContext> options) : DbContext(options)
{
    public DbSet<Member> Members => this.Set<Member>();

    public DbSet<VerificationToken> VerificationTokens => this.Set<VerificationToken>();

    public DbSet<TwoFactorCredential> TwoFactorCredentials => this.Set<TwoFactorCredential>();

    public DbSet<RecoveryCode> RecoveryCodes => this.Set<RecoveryCode>();

    public DbSet<TrustedDevice> TrustedDevices => this.Set<TrustedDevice>();

    public DbSet<EmailOtpFactor> EmailOtpFactors => this.Set<EmailOtpFactor>();

    public DbSet<EmailOtp> EmailOtps => this.Set<EmailOtp>();

    public DbSet<OutboxMessage> OutboxMessages => this.Set<OutboxMessage>();

    public DbSet<ConnectedApp> ConnectedApps => this.Set<ConnectedApp>();

    public DbSet<MemberGrant> MemberGrants => this.Set<MemberGrant>();

    public DbSet<SmsOtp> SmsOtps => this.Set<SmsOtp>();

    public DbSet<Session> Sessions => this.Set<Session>();

    public DbSet<LoginAttempt> LoginAttempts => this.Set<LoginAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Member>(builder =>
        {
            builder.HasIndex(member => member.Email).IsUnique();
            // 只有「已驗證」的手機才獨占：註冊時填寫但未驗證的號碼不得擋住真正的擁有者（#86）。
            builder.HasIndex(member => member.PhoneNumber).IsUnique().HasFilter("phone_verified_at IS NOT NULL");
            builder.Property(member => member.Role).HasDefaultValue("member");
        });

        modelBuilder.Entity<Session>(builder =>
        {
            builder.HasIndex(session => session.MemberId);
        });

        modelBuilder.Entity<LoginAttempt>(builder =>
        {
            builder.HasIndex(attempt => new { attempt.MemberId, attempt.OccurredAt });
            builder.HasIndex(attempt => attempt.OccurredAt);
            // 帳號刪除時一併清除登入紀錄；SessionId 不設外鍵，Session 清除不影響紀錄。
            builder.HasOne<Member>().WithMany().HasForeignKey(attempt => attempt.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TwoFactorCredential>(builder =>
        {
            builder.HasKey(credential => credential.MemberId);
            builder.HasOne<Member>().WithOne().HasForeignKey<TwoFactorCredential>(credential => credential.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TrustedDevice>(builder =>
        {
            builder.HasIndex(device => device.TokenHash).IsUnique();
            builder.HasIndex(device => device.MemberId);
            builder.HasOne<Member>().WithMany().HasForeignKey(device => device.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailOtpFactor>(builder =>
        {
            builder.HasKey(factor => factor.MemberId);
            builder.HasOne<Member>().WithOne().HasForeignKey<EmailOtpFactor>(factor => factor.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailOtp>(builder =>
        {
            builder.HasKey(otp => otp.MemberId);
            builder.HasOne<Member>().WithOne().HasForeignKey<EmailOtp>(otp => otp.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RecoveryCode>(builder =>
        {
            builder.HasIndex(code => code.MemberId);
            builder.HasOne<Member>().WithMany().HasForeignKey(code => code.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SmsOtp>(builder =>
        {
            builder.HasIndex(otp => new { otp.PhoneNumber, otp.Purpose });
            builder.HasIndex(otp => new { otp.PhoneNumber, otp.CreatedAt });
            builder.HasIndex(otp => new { otp.RequestIp, otp.CreatedAt });
            builder.HasIndex(otp => new { otp.RequestMemberId, otp.CreatedAt });
            builder.HasIndex(otp => otp.CreatedAt);
            builder.Property(otp => otp.RequestIp).HasMaxLength(45);
        });

        modelBuilder.Entity<VerificationToken>(builder =>
        {
            builder.HasIndex(token => token.TokenHash).IsUnique();
            builder.HasOne(token => token.Member)
                .WithMany()
                .HasForeignKey(token => token.MemberId);
        });

        modelBuilder.Entity<ConnectedApp>(builder =>
        {
            builder.HasIndex(app => app.Identifier).IsUnique();
        });

        modelBuilder.Entity<MemberGrant>(builder =>
        {
            builder.HasOne(grant => grant.Member)
                .WithMany()
                .HasForeignKey(grant => grant.MemberId);
            builder.HasOne(grant => grant.ConnectedApp)
                .WithMany()
                .HasForeignKey(grant => grant.ConnectedAppId);
        });
    }
}
