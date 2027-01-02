using IdentityApi.Entities;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Infrastructure.Persistence;

public class IdentityApiDbContext(DbContextOptions<IdentityApiDbContext> options) : DbContext(options)
{
    public DbSet<Member> Members => this.Set<Member>();

    public DbSet<VerificationToken> VerificationTokens => this.Set<VerificationToken>();

    public DbSet<TwoFactorCredential> TwoFactorCredentials => this.Set<TwoFactorCredential>();

    public DbSet<RecoveryCode> RecoveryCodes => this.Set<RecoveryCode>();

    public DbSet<TrustedDevice> TrustedDevices => this.Set<TrustedDevice>();

    public DbSet<EmailOtpFactor> EmailOtpFactors => this.Set<EmailOtpFactor>();

    public DbSet<EmailOtp> EmailOtps => this.Set<EmailOtp>();

    public DbSet<OutboxMessage> OutboxMessages => this.Set<OutboxMessage>();

    public DbSet<PasswordResetCooldown> PasswordResetCooldowns => this.Set<PasswordResetCooldown>();

    public DbSet<RegistrationToken> RegistrationTokens => this.Set<RegistrationToken>();

    public DbSet<RegistrationCooldown> RegistrationCooldowns => this.Set<RegistrationCooldown>();

    public DbSet<SmsOtp> SmsOtps => this.Set<SmsOtp>();

    public DbSet<Session> Sessions => this.Set<Session>();

    public DbSet<LoginAttempt> LoginAttempts => this.Set<LoginAttempt>();

    public DbSet<SocialSignupTicket> SocialSignupTickets => this.Set<SocialSignupTicket>();

    public DbSet<SocialCallbackTicket> SocialCallbackTickets => this.Set<SocialCallbackTicket>();

    public DbSet<ExternalIdentity> ExternalIdentities => this.Set<ExternalIdentity>();

    public DbSet<LoginThrottle> LoginThrottles => this.Set<LoginThrottle>();

    public DbSet<LoginBackoff> LoginBackoffs => this.Set<LoginBackoff>();

    public DbSet<PasswordHistory> PasswordHistories => this.Set<PasswordHistory>();

    public DbSet<MemberFieldConsent> MemberFieldConsents => this.Set<MemberFieldConsent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Member>(builder =>
        {
            // lower(email) 唯一索引於 Migration 中建立（ix_members_email_lower）；此處不建區分大小寫索引。
            builder.Property(member => member.AuthSource).HasDefaultValue(AuthSources.Database);
            builder.HasIndex(member => member.LdapEntryUuid).IsUnique().HasFilter("ldap_entry_uuid IS NOT NULL");
            // 只有「已驗證」的手機才獨占：註冊時填寫但未驗證的號碼不得擋住真正的擁有者（#86）。
            builder.HasIndex(member => member.PhoneNumber).IsUnique().HasFilter("phone_verified_at IS NOT NULL");
            builder.Property(member => member.Role).HasDefaultValue("member");
            builder.ToTable(table =>
            {
                table.HasCheckConstraint("ck_members_ldap_password", "auth_source <> 'ldap' OR (password_hash IS NULL AND ldap_entry_uuid IS NOT NULL)");
                table.HasCheckConstraint("ck_members_super_admin_database", "role <> 'super_admin' OR auth_source = 'database'");
                table.HasCheckConstraint("ck_members_member_database", "role <> 'member' OR auth_source = 'database'");
                table.HasCheckConstraint("ck_members_employee_ldap", "role <> 'employee' OR auth_source = 'ldap'");
            });
        });

        modelBuilder.Entity<PasswordHistory>(builder =>
        {
            builder.HasIndex(entry => entry.MemberId);
            builder.HasOne<Member>().WithMany().HasForeignKey(entry => entry.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LoginThrottle>().HasKey(throttle => throttle.AccountKey);
        modelBuilder.Entity<LoginBackoff>(builder =>
        {
            builder.HasKey(backoff => new { backoff.AccountKey, backoff.Ip });
            builder.HasIndex(backoff => backoff.LastFailureAt);
        });

        modelBuilder.Entity<ExternalIdentity>(builder =>
        {
            builder.HasIndex(identity => new { identity.Provider, identity.Subject }).IsUnique();
            builder.HasIndex(identity => identity.MemberId);
            // 同一會員同一提供者只能有一個有效綁定（已解除的不算）。
            builder.HasIndex(identity => new { identity.MemberId, identity.Provider }).IsUnique().HasFilter("unlinked_at IS NULL");
            builder.HasQueryFilter(identity => identity.UnlinkedAt == null);
            builder.HasOne<Member>().WithMany().HasForeignKey(identity => identity.MemberId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SocialSignupTicket>(builder =>
        {
            builder.HasIndex(ticket => ticket.ExpiresAt);
        });

        modelBuilder.Entity<SocialCallbackTicket>(builder =>
        {
            builder.HasIndex(ticket => ticket.TokenHash).IsUnique();
            builder.HasIndex(ticket => ticket.ExpiresAt);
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

        modelBuilder.Entity<PasswordResetCooldown>(builder =>
        {
            builder.HasKey(cooldown => cooldown.EmailHash);
            builder.HasIndex(cooldown => cooldown.RequestedAt);
        });

        modelBuilder.Entity<RegistrationCooldown>(builder =>
        {
            builder.HasKey(cooldown => cooldown.EmailHash);
            builder.HasIndex(cooldown => cooldown.RequestedAt);
        });

        modelBuilder.Entity<RegistrationToken>(builder =>
        {
            builder.HasIndex(token => token.TokenHash).IsUnique();
            builder.HasIndex(token => token.ExpiresAt);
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

        modelBuilder.Entity<MemberFieldConsent>(builder =>
        {
            builder.ToTable(table =>
            {
                table.HasCheckConstraint("ck_member_field_consents_field", "field IN ('nickname', 'email', 'birthday', 'education', 'job_title', 'address', 'phone_number')");
                table.HasCheckConstraint("ck_member_field_consents_purpose", "btrim(purpose) <> ''");
            });
            builder.HasIndex(consent => new { consent.AuthorizationId, consent.Field }).IsUnique();
            builder.HasIndex(consent => new { consent.MemberId, consent.ClientId });
            builder.HasOne<Member>().WithMany().HasForeignKey(consent => consent.MemberId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
